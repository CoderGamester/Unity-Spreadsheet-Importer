using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using GameLovers.GameData;
using Newtonsoft.Json;
using UnityEngine;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>Reads and writes CSV text and converts cell values into typed fields.</summary>
	public static class CsvParser
	{
		public const string IGNORE_COLUMN_CHAR = "$";
		public const string IGNORE_FIELD_CHAR = "#";
		public const string SUB_LIST_SUFFIX = "[]";
		public const char NESTED_FIELD_CHAR = '.';
		public const char COLLECTION_KEY_CHAR = ':';

		public static readonly char[] PairSplitChars = { ':', '<', '>', '=', '|' };
		public static readonly char[] ArraySplitChars = { ',', '(', ')', '[', ']', '{', '}' };

		private static readonly char[] _quotedCellChars = { ',', '"', '\r', '\n' };

		/// <summary>
		/// Parses the entire <paramref name="csv"/> text into one header-keyed dictionary per data row.
		/// </summary>
		public static List<Dictionary<string, string>> ConvertCsv(string csv)
		{
			return ConvertCsv(csv, null);
		}

		/// <summary>
		/// Parses <paramref name="csv"/> text and adds the 1-based file line of every returned row to
		/// <paramref name="rowLines"/>. Blank rows and comment rows starting with <c>$</c> are skipped.
		/// </summary>
		public static List<Dictionary<string, string>> ConvertCsv(string csv, List<int> rowLines)
		{
			var recordLines = new List<int>();
			var lines = SplitRecords(csv, recordLines);
			var list = new List<Dictionary<string, string>>(Math.Max(lines.Length - 1, 0));

			if (lines.Length == 0)
			{
				return list;
			}

			var headlines = lines[0];
			var firstActiveColumn = -1;

			for (var j = 0; j < headlines.Length; j++)
			{
				headlines[j] = headlines[j].Trim();

				if (firstActiveColumn < 0 && headlines[j].Length > 0 && !headlines[j].StartsWith(IGNORE_COLUMN_CHAR))
				{
					firstActiveColumn = j;
				}
			}

			for (var i = 1; i < lines.Length; i++)
			{
				var values = lines[i];

				if (firstActiveColumn >= 0 && firstActiveColumn < values.Length &&
					values[firstActiveColumn].Trim().StartsWith(IGNORE_COLUMN_CHAR))
				{
					continue;
				}

				var dictionary = new Dictionary<string, string>(headlines.Length);

				for (var j = 0; j < headlines.Length; j++)
				{
					if (headlines[j].Length == 0 || headlines[j].StartsWith(IGNORE_COLUMN_CHAR))
					{
						continue;
					}

					if (dictionary.ContainsKey(headlines[j]))
					{
						throw new FormatException($"Duplicate column '{headlines[j]}'");
					}

					dictionary.Add(headlines[j], j >= values.Length ? "" : values[j].Trim());
				}

				list.Add(dictionary);
				rowLines?.Add(recordLines[i]);
			}

			return list;
		}

		/// <summary>
		/// Writes <paramref name="rows"/> as CSV text with LF line endings, quoting cells only when needed.
		/// </summary>
		public static string ToCsv(IEnumerable<IReadOnlyList<string>> rows)
		{
			var builder = new StringBuilder();

			foreach (var row in rows)
			{
				for (var i = 0; i < row.Count; i++)
				{
					var cell = row[i] ?? string.Empty;

					if (i > 0)
					{
						builder.Append(',');
					}

					if (cell.IndexOfAny(_quotedCellChars) >= 0 || cell.Trim().Length != cell.Length)
					{
						builder.Append('"').Append(cell.Replace("\"", "\"\"")).Append('"');
					}
					else
					{
						builder.Append(cell);
					}
				}

				builder.Append('\n');
			}

			return builder.ToString();
		}

		/// <summary>
		/// Compares <paramref name="columns"/> against the public fields of <paramref name="type"/>, including nested
		/// dot paths and colon-keyed multi-column collections, and returns all unknown or missing columns.
		/// </summary>
		public static List<string> ValidateColumns(Type type, IEnumerable<string> columns)
		{
			var problems = new List<string>();
			var present = new List<string>(columns);
			var coveredPaths = new HashSet<string>(StringComparer.Ordinal);
			var coveredContainers = new HashSet<string>(StringComparer.Ordinal);

			foreach (var column in present)
			{
				if (TryBindColumn(type, column, out var binding))
				{
					coveredPaths.Add(binding.CanonicalPath);

					if (binding.ContainerPath != null && binding.Kind != ColumnKind.VerticalList)
					{
						coveredContainers.Add(binding.ContainerPath);
					}
				}
			}

			CollectMissingColumns(type, string.Empty, coveredPaths, coveredContainers, problems);

			foreach (var column in present)
			{
				if (!TryBindColumn(type, column, out _))
				{
					problems.Add($"Unknown column '{column}': {type.Name} has no public field with that name " +
								 $"(prefix the header with '{IGNORE_COLUMN_CHAR}' to ignore the column)");
				}
			}

			return problems;
		}

		/// <summary>
		/// Evaluates every <see cref="ValidationAttribute"/> and <see cref="ForeignKeyAttribute"/> on the public
		/// fields of <paramref name="instance"/>, recursing into nested structs, classes, lists, and dictionaries.
		/// </summary>
		public static List<string> ValidateValues(object instance, ImportContext context = null)
		{
			var problems = new List<string>();

			if (instance != null)
			{
				ValidateObject(instance, string.Empty, context, problems);
			}

			return problems;
		}

		/// <summary>
		/// Builds a template CSV matching the strict column schema of <paramref name="type"/>, expanding nested
		/// structs and composite list fields into dot-separated headers.
		/// </summary>
		public static string GenerateTemplateCsv(Type type, bool includeTypeHints = true)
		{
			var headers = new List<string>();
			var hints = new List<string>();

			CollectTemplateColumns(type, string.Empty, headers, hints);

			if (headers.Count == 0)
			{
				return string.Empty;
			}

			var rows = new List<IReadOnlyList<string>> { headers };

			if (includeTypeHints)
			{
				hints[0] = IGNORE_COLUMN_CHAR + hints[0];
				rows.Add(hints);
			}

			return ToCsv(rows);
		}

		/// <inheritdoc cref="DeserializeTo"/>
		public static T DeserializeTo<T>(Dictionary<string, string> data,
										 params Func<string, Type, object>[] deserializers)
		{
			return (T)DeserializeTo(typeof(T), data, deserializers);
		}

		/// <summary>
		/// Deserializes the given CSV <paramref name="data"/> row to an instance of <paramref name="type"/>,
		/// supporting flat columns, nested dot paths, colon-indexed/keyed columns, and multi-row list columns.
		/// </summary>
		public static object DeserializeTo(Type type, Dictionary<string, string> data,
										   params Func<string, Type, object>[] deserializers)
		{
			var instance = Activator.CreateInstance(type);
			var indexedLists = new Dictionary<string, ListColumnGroup>(StringComparer.Ordinal);
			var keyedDicts = new Dictionary<string, DictColumnGroup>(StringComparer.Ordinal);
			var verticalLists = new Dictionary<string, VerticalListGroup>(StringComparer.Ordinal);

			foreach (var (column, rawValue) in data)
			{
				if (!TryBindColumn(type, column, out var binding) || binding.IsIgnored)
				{
					continue;
				}

				switch (binding.Kind)
				{
					case ColumnKind.Direct:
						SetNestedValue(ref instance, binding.FieldChain, column, rawValue, deserializers);
						break;

					case ColumnKind.IndexedList:
						if (!indexedLists.TryGetValue(binding.ContainerPath, out var listGroup))
						{
							listGroup = new ListColumnGroup(binding.FieldChain, binding.ElementType);
							indexedLists.Add(binding.ContainerPath, listGroup);
						}

						listGroup.AddCell(binding.ListIndex, binding.SubFieldChain, column, rawValue);
						break;

					case ColumnKind.KeyedDictionary:
						if (!keyedDicts.TryGetValue(binding.ContainerPath, out var dictGroup))
						{
							dictGroup = new DictColumnGroup(binding.FieldChain, binding.KeyType, binding.ElementType, binding.DictionaryType);
							keyedDicts.Add(binding.ContainerPath, dictGroup);
						}

						dictGroup.AddCell(binding.DictionaryKey, binding.SubFieldChain, column, rawValue);
						break;

					case ColumnKind.VerticalList:
						if (!verticalLists.TryGetValue(binding.ContainerPath, out var verticalGroup))
						{
							verticalGroup = new VerticalListGroup(binding.FieldChain, binding.ElementType);
							verticalLists.Add(binding.ContainerPath, verticalGroup);
						}

						verticalGroup.AddCell(binding.SubFieldChain, column, rawValue);
						break;
				}
			}

			foreach (var group in indexedLists.Values)
			{
				ApplyIndexedList(ref instance, group, deserializers);
			}

			foreach (var group in keyedDicts.Values)
			{
				ApplyKeyedDictionary(ref instance, group, deserializers);
			}

			foreach (var group in verticalLists.Values)
			{
				ApplyVerticalListElement(ref instance, group, deserializers, false);
			}

			return instance;
		}

		/// <summary>
		/// Deserializes <paramref name="data"/> to <paramref name="type"/> for reflection assignment, dispatching
		/// arrays, lists, serialized dictionaries, plain dictionaries, and scalar values in order.
		/// </summary>
		public static object DeserializeObject(string data, Type type,
											   params Func<string, Type, object>[] deserializers)
		{
			if (type.IsArray)
			{
				var elementType = type.GetElementType();
				var list = (IList)ArrayParse(data, elementType, deserializers);
				var array = Array.CreateInstance(elementType, list.Count);

				list.CopyTo(array, 0);

				return array;
			}

			if (typeof(IList).IsAssignableFrom(type) && type.IsGenericType)
			{
				return ArrayParse(data, type.GenericTypeArguments[0], deserializers);
			}

			if (TryGetDictionaryTypes(type, out var keyType, out var valueType, out var concreteType))
			{
				return DictionaryParse(data, keyType, valueType, concreteType, deserializers);
			}

			return Parse(data, type, deserializers);
		}

		/// <summary>
		/// Deserializes a list or array of complex types from <c>#</c>-keyed rows following <paramref name="startIndex"/>.
		/// </summary>
		public static object DeserializeSubList(List<Dictionary<string, string>> data, int startIndex, Type type,
												string fieldName,
												params Func<string, Type, object>[] deserializers)
		{
			var issues = new List<ImportIssue>();
			var result = DeserializeSubList(data, startIndex, type, deserializers, issues);

			if (issues.Count > 0)
			{
				throw new SpreadsheetImportException(issues);
			}

			return result;
		}

		/// <summary>
		/// Parses <paramref name="text"/> into a list of <typeparamref name="T"/> using <see cref="ArraySplitChars"/>.
		/// </summary>
		public static List<T> ArrayParse<T>(string text, params Func<string, Type, object>[] deserializers)
		{
			return ArrayParse(text, typeof(T), deserializers) as List<T>;
		}

		/// <inheritdoc cref="ArrayParse{T}" />
		public static object ArrayParse(string data, Type type, params Func<string, Type, object>[] deserializers)
		{
			var split = data.Split(ArraySplitChars, StringSplitOptions.RemoveEmptyEntries);
			var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type));

			foreach (var value in split)
			{
				list.Add(Parse(value, type, deserializers));
			}

			return list;
		}

		/// <summary>
		/// Parses <paramref name="text"/> into a dictionary using paired (<c>k:v</c>) or flat even-count entries,
		/// returning an empty dictionary when <paramref name="text"/> has no entries.
		/// </summary>
		public static Dictionary<TKey, TValue> DictionaryParse<TKey, TValue>(
			string text, params Func<string, Type, object>[] deserializers)
		{
			var keyType = typeof(TKey);
			var valueType = typeof(TValue);

			return DictionaryParse(text, keyType, valueType, typeof(Dictionary<,>).MakeGenericType(keyType, valueType),
				deserializers) as Dictionary<TKey, TValue>;
		}

		/// <summary>Parses <paramref name="text"/> into <typeparamref name="T"/> using invariant culture.</summary>
		public static T Parse<T>(string text, params Func<string, Type, object>[] deserializers)
		{
			return (T)Parse(text, typeof(T), deserializers);
		}

		/// <inheritdoc cref="Parse{T}" />
		public static object Parse(string text, Type type, params Func<string, Type, object>[] deserializers)
		{
			text = text.Trim();
			deserializers ??= Array.Empty<Func<string, Type, object>>();

			foreach (var func in deserializers)
			{
				var res = func(text, type);

				if (res != null)
				{
					return res;
				}
			}

			if (type == typeof(string))
			{
				return text;
			}

			var underlying = Nullable.GetUnderlyingType(type);

			if (underlying != null)
			{
				return text.Length == 0 ? null : Parse(text, underlying, deserializers);
			}

			if (type.IsEnum)
			{
				return Enum.Parse(type, text);
			}

			if (TryGetKeyValuePair(text, type, out var key, out var value, deserializers))
			{
				return Activator.CreateInstance(type, key, value);
			}

			if (type == typeof(DateTime))
			{
				return DateTime.Parse(text, CultureInfo.InvariantCulture);
			}

			if (type == typeof(TimeSpan))
			{
				return TimeSpan.Parse(text, CultureInfo.InvariantCulture);
			}

			if (TryParseUnityType(text, type, out var unityValue))
			{
				return unityValue;
			}

			if (type.IsValueType)
			{
				return Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
			}

			return JsonConvert.DeserializeObject($"\"{text}\"", type);
		}

		/// <summary>
		/// Deserializes a sub-list into a list or array while recording each failing sub-row against its CSV row index.
		/// </summary>
		internal static object DeserializeSubList(List<Dictionary<string, string>> data, int startIndex, Type type,
												  Func<string, Type, object>[] deserializers, List<ImportIssue> issues)
		{
			var subType = GetSequenceElementType(type);

			if (subType == null)
			{
				throw new InvalidOperationException($"Sub-list field type '{type.Name}' must be a List<T> or T[]");
			}

			var subRows = GetSubListRows(data, startIndex);
			var listType = typeof(List<>).MakeGenericType(subType);
			var list = (IList)Activator.CreateInstance(listType);

			foreach (var (rowIndex, rowData) in subRows)
			{
				try
				{
					list.Add(DeserializeTo(subType, rowData, deserializers));
				}
				catch (Exception e)
				{
					issues.Add(new ImportIssue(rowIndex, e.Message));
				}
			}

			if (type.IsArray)
			{
				var array = Array.CreateInstance(subType, list.Count);

				list.CopyTo(array, 0);

				return array;
			}

			return list;
		}

		/// <summary>
		/// Returns true when <paramref name="row"/> leaves every non-list column empty and populates at least one
		/// multi-row list column, so <see cref="ConfigsImporter{TConfig,TScriptableObject}"/> appends it to the previous row.
		/// </summary>
		internal static bool IsContinuationRow(Type type, Dictionary<string, string> row)
		{
			var hasScalarColumn = false;
			var hasListValue = false;

			foreach (var (column, value) in row)
			{
				if (!TryBindColumn(type, column, out var binding) || binding.IsIgnored)
				{
					continue;
				}

				if (binding.Kind == ColumnKind.VerticalList ||
					(binding.Kind == ColumnKind.Direct && GetSequenceElementType(binding.TargetType) != null))
				{
					if (value.Length > 0)
					{
						hasListValue = true;
					}
				}
				else
				{
					hasScalarColumn = true;

					if (value.Length > 0)
					{
						return false;
					}
				}
			}

			return hasScalarColumn && hasListValue;
		}

		/// <summary>
		/// Appends a continuation row's list items onto an already-deserialized <paramref name="instance"/>.
		/// </summary>
		internal static void AppendContinuationRow(Type type, ref object instance, Dictionary<string, string> row,
												   Func<string, Type, object>[] deserializers)
		{
			var verticalLists = new Dictionary<string, VerticalListGroup>(StringComparer.Ordinal);

			foreach (var (column, value) in row)
			{
				if (value.Length == 0 || !TryBindColumn(type, column, out var binding) || binding.IsIgnored)
				{
					continue;
				}

				if (binding.Kind == ColumnKind.VerticalList)
				{
					if (!verticalLists.TryGetValue(binding.ContainerPath, out var group))
					{
						group = new VerticalListGroup(binding.FieldChain, binding.ElementType);
						verticalLists.Add(binding.ContainerPath, group);
					}

					group.AddCell(binding.SubFieldChain, column, value);
				}
				else if (binding.Kind == ColumnKind.Direct && GetSequenceElementType(binding.TargetType) != null)
				{
					AppendDirectSequenceValues(ref instance, binding.FieldChain, column, value, deserializers);
				}
			}

			foreach (var group in verticalLists.Values)
			{
				ApplyVerticalListElement(ref instance, group, deserializers, true);
			}
		}

		private enum ColumnKind
		{
			Direct, // Scalar, nested struct leaf, or single-cell collection
			IndexedList, // Horizontal list/array slot: Tags:0 or Drops:0.ItemId
			KeyedDictionary, // Horizontal dictionary entry: Texts:en or Stats:Fire.Damage
			VerticalList // 2D multi-row list element field: Levels.Level
		}

		private sealed class ColumnBinding
		{
			public ColumnKind Kind;
			public string CanonicalPath;
			public string ContainerPath;
			public FieldInfo[] FieldChain;
			public FieldInfo[] SubFieldChain;
			public Type TargetType;
			public Type ElementType;
			public Type KeyType;
			public Type DictionaryType;
			public int ListIndex;
			public string DictionaryKey;
			public bool IsIgnored;
		}

		private sealed class ListColumnGroup
		{
			public readonly FieldInfo[] FieldChain;
			public readonly Type ElementType;
			public readonly SortedDictionary<int, List<(FieldInfo[] SubFields, string Column, string Value)>> Slots =
				new SortedDictionary<int, List<(FieldInfo[] SubFields, string Column, string Value)>>();

			public ListColumnGroup(FieldInfo[] fieldChain, Type elementType)
			{
				FieldChain = fieldChain;
				ElementType = elementType;
			}

			public void AddCell(int index, FieldInfo[] subFields, string column, string value)
			{
				if (!Slots.TryGetValue(index, out var cells))
				{
					cells = new List<(FieldInfo[], string, string)>();
					Slots.Add(index, cells);
				}

				cells.Add((subFields, column, value));
			}
		}

		private sealed class DictColumnGroup
		{
			public readonly FieldInfo[] FieldChain;
			public readonly Type KeyType;
			public readonly Type ValueType;
			public readonly Type DictionaryType;
			public readonly Dictionary<string, List<(FieldInfo[] SubFields, string Column, string Value)>> Entries =
				new Dictionary<string, List<(FieldInfo[] SubFields, string Column, string Value)>>(StringComparer.Ordinal);
			public readonly List<string> KeyOrder = new List<string>();

			public DictColumnGroup(FieldInfo[] fieldChain, Type keyType, Type valueType, Type dictionaryType)
			{
				FieldChain = fieldChain;
				KeyType = keyType;
				ValueType = valueType;
				DictionaryType = dictionaryType;
			}

			public void AddCell(string key, FieldInfo[] subFields, string column, string value)
			{
				if (!Entries.TryGetValue(key, out var cells))
				{
					cells = new List<(FieldInfo[], string, string)>();
					Entries.Add(key, cells);
					KeyOrder.Add(key);
				}

				cells.Add((subFields, column, value));
			}
		}

		private sealed class VerticalListGroup
		{
			public readonly FieldInfo[] FieldChain;
			public readonly Type ElementType;
			public readonly List<(FieldInfo[] SubFields, string Column, string Value)> Cells =
				new List<(FieldInfo[] SubFields, string Column, string Value)>();

			public VerticalListGroup(FieldInfo[] fieldChain, Type elementType)
			{
				FieldChain = fieldChain;
				ElementType = elementType;
			}

			public void AddCell(FieldInfo[] subFields, string column, string value)
			{
				Cells.Add((subFields, column, value));
			}
		}

		private static bool TryBindColumn(Type rootType, string column, out ColumnBinding binding)
		{
			binding = null;

			if (string.IsNullOrEmpty(column))
			{
				return false;
			}

			var colonIndex = column.IndexOf(COLLECTION_KEY_CHAR);

			if (colonIndex >= 0)
			{
				return TryBindColonColumn(rootType, column.Substring(0, colonIndex), column.Substring(colonIndex + 1), out binding);
			}

			var segments = column.Split(NESTED_FIELD_CHAR);
			var currentType = rootType;
			var chain = new List<FieldInfo>(segments.Length);
			var ignored = false;

			for (var i = 0; i < segments.Length; i++)
			{
				var field = GetInstanceField(currentType, segments[i]);

				if (field == null)
				{
					return false;
				}

				chain.Add(field);
				ignored |= IsParseIgnored(field);

				if (i == segments.Length - 1)
				{
					binding = new ColumnBinding
					{
						Kind = ColumnKind.Direct,
						CanonicalPath = column,
						FieldChain = chain.ToArray(),
						TargetType = field.FieldType,
						IsIgnored = ignored
					};

					return true;
				}

				var elementType = GetSequenceElementType(field.FieldType);

				if (elementType != null && IsCompositeType(elementType))
				{
					if (!TryResolveFieldChain(elementType, segments, i + 1, out var subChain, out var subIgnored))
					{
						return false;
					}

					var containerPath = string.Join(NESTED_FIELD_CHAR.ToString(), segments, 0, i + 1);

					binding = new ColumnBinding
					{
						Kind = ColumnKind.VerticalList,
						CanonicalPath = column,
						ContainerPath = containerPath,
						FieldChain = chain.ToArray(),
						SubFieldChain = subChain,
						TargetType = subChain[subChain.Length - 1].FieldType,
						ElementType = elementType,
						IsIgnored = ignored || subIgnored
					};

					return true;
				}

				if (!IsCompositeType(field.FieldType))
				{
					return false;
				}

				currentType = field.FieldType;
			}

			return false;
		}

		private static bool TryBindColonColumn(Type rootType, string left, string right, out ColumnBinding binding)
		{
			binding = null;

			if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
			{
				return false;
			}

			var leftSegments = left.Split(NESTED_FIELD_CHAR);

			if (!TryResolveFieldChain(rootType, leftSegments, 0, out var containerChain, out var containerIgnored))
			{
				return false;
			}

			var containerField = containerChain[containerChain.Length - 1];
			var elementType = GetSequenceElementType(containerField.FieldType);

			if (elementType != null)
			{
				var dotIndex = right.IndexOf(NESTED_FIELD_CHAR);
				var indexText = dotIndex < 0 ? right : right.Substring(0, dotIndex);

				if (!int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index < 0)
				{
					return false;
				}

				FieldInfo[] subChain = null;
				var subIgnored = false;

				if (dotIndex >= 0)
				{
					if (!IsCompositeType(elementType) ||
						!TryResolveFieldChain(elementType, right.Substring(dotIndex + 1).Split(NESTED_FIELD_CHAR), 0, out subChain, out subIgnored))
					{
						return false;
					}
				}

				binding = new ColumnBinding
				{
					Kind = ColumnKind.IndexedList,
					CanonicalPath = left,
					ContainerPath = left,
					FieldChain = containerChain,
					SubFieldChain = subChain,
					TargetType = subChain == null ? elementType : subChain[subChain.Length - 1].FieldType,
					ElementType = elementType,
					ListIndex = index,
					IsIgnored = containerIgnored || subIgnored
				};

				return true;
			}

			if (TryGetDictionaryTypes(containerField.FieldType, out var keyType, out var valueType, out var concreteType))
			{
				var keyText = right;
				FieldInfo[] subChain = null;
				var subIgnored = false;

				if (IsCompositeType(valueType))
				{
					TrySplitDictionaryKeyAndSubPath(valueType, right, out keyText, out subChain, out subIgnored);
				}

				if (string.IsNullOrEmpty(keyText))
				{
					return false;
				}

				binding = new ColumnBinding
				{
					Kind = ColumnKind.KeyedDictionary,
					CanonicalPath = left,
					ContainerPath = left,
					FieldChain = containerChain,
					SubFieldChain = subChain,
					TargetType = subChain == null ? valueType : subChain[subChain.Length - 1].FieldType,
					KeyType = keyType,
					ElementType = valueType,
					DictionaryType = concreteType,
					DictionaryKey = keyText,
					IsIgnored = containerIgnored || subIgnored
				};

				return true;
			}

			return false;
		}

		private static void TrySplitDictionaryKeyAndSubPath(Type valueType, string right, out string keyText,
															out FieldInfo[] subChain, out bool subIgnored)
		{
			keyText = right;
			subChain = null;
			subIgnored = false;

			for (var dot = right.IndexOf(NESTED_FIELD_CHAR); dot >= 0; dot = right.IndexOf(NESTED_FIELD_CHAR, dot + 1))
			{
				var candidateKey = right.Substring(0, dot);
				var candidateSub = right.Substring(dot + 1).Split(NESTED_FIELD_CHAR);

				if (candidateKey.Length > 0 && TryResolveFieldChain(valueType, candidateSub, 0, out var resolved, out var ignored))
				{
					keyText = candidateKey;
					subChain = resolved;
					subIgnored = ignored;

					return;
				}
			}
		}

		private static void CollectMissingColumns(Type type, string prefix, HashSet<string> coveredPaths,
												  HashSet<string> coveredContainers, List<string> problems)
		{
			foreach (var field in type.GetFields())
			{
				if (field.IsStatic || IsParseIgnored(field))
				{
					continue;
				}

				var path = prefix.Length == 0 ? field.Name : $"{prefix}{NESTED_FIELD_CHAR}{field.Name}";

				if (coveredPaths.Contains(path) || coveredContainers.Contains(path))
				{
					continue;
				}

				var prefixWithDot = path + NESTED_FIELD_CHAR;
				var hasChildColumn = coveredPaths.Any(column => column.StartsWith(prefixWithDot, StringComparison.Ordinal));

				if (IsCompositeType(field.FieldType) && hasChildColumn)
				{
					CollectMissingColumns(field.FieldType, path, coveredPaths, coveredContainers, problems);
					continue;
				}

				var elementType = GetSequenceElementType(field.FieldType);

				if (elementType != null && IsCompositeType(elementType) && hasChildColumn)
				{
					CollectMissingColumns(elementType, path, coveredPaths, coveredContainers, problems);
					continue;
				}

				problems.Add($"Missing column '{path}' for {type.Name}.{field.Name}");
			}
		}

		private static void CollectTemplateColumns(Type type, string prefix, List<string> headers, List<string> hints)
		{
			foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
			{
				if (field.IsStatic || IsParseIgnored(field))
				{
					continue;
				}

				var path = prefix.Length == 0 ? field.Name : $"{prefix}{NESTED_FIELD_CHAR}{field.Name}";
				var fieldType = field.FieldType;

				if (IsCompositeType(fieldType))
				{
					CollectTemplateColumns(fieldType, path, headers, hints);
					continue;
				}

				var elementType = GetSequenceElementType(fieldType);

				if (elementType != null && IsCompositeType(elementType))
				{
					CollectTemplateColumns(elementType, path, headers, hints);
					continue;
				}

				headers.Add(path);
				hints.Add(TypeHint(fieldType));
			}
		}

		private static string TypeHint(Type type)
		{
			var underlying = Nullable.GetUnderlyingType(type);

			if (underlying != null)
			{
				return TypeHint(underlying) + "?";
			}

			if (type.IsArray)
			{
				return $"{TypeHint(type.GetElementType())}[]";
			}

			if (type.IsGenericType)
			{
				var baseName = type.Name.Substring(0, type.Name.IndexOf('`'));
				var args = string.Join("|", type.GetGenericArguments().Select(TypeHint));

				return $"{baseName}<{args}>";
			}

			return type.Name;
		}

		private static void ValidateObject(object instance, string prefix, ImportContext context, List<string> problems)
		{
			var type = instance.GetType();

			foreach (var field in type.GetFields())
			{
				if (field.IsStatic || IsParseIgnored(field))
				{
					continue;
				}

				var path = prefix.Length == 0 ? field.Name : $"{prefix}{NESTED_FIELD_CHAR}{field.Name}";
				var value = field.GetValue(instance);

				foreach (var attribute in field.GetCustomAttributes(typeof(ValidationAttribute), true))
				{
					var validator = (ValidationAttribute)attribute;

					if (!validator.IsValid(value, out var message))
					{
						problems.Add($"Field '{path}': {message}");
					}
				}

				if (context != null)
				{
					foreach (var attribute in field.GetCustomAttributes(typeof(ForeignKeyAttribute), true))
					{
						ValidateForeignKey((ForeignKeyAttribute)attribute, value, path, context, problems);
					}
				}

				if (value == null)
				{
					continue;
				}

				if (value is IDictionary dictionary)
				{
					foreach (DictionaryEntry entry in dictionary)
					{
						if (entry.Value != null && IsCompositeType(entry.Value.GetType()))
						{
							ValidateObject(entry.Value, $"{path}[{entry.Key}]", context, problems);
						}
					}
				}
				else if (value is IList list)
				{
					for (var i = 0; i < list.Count; i++)
					{
						if (list[i] != null && IsCompositeType(list[i].GetType()))
						{
							ValidateObject(list[i], $"{path}[{i}]", context, problems);
						}
					}
				}
				else if (IsCompositeType(field.FieldType))
				{
					ValidateObject(value, path, context, problems);
				}
			}
		}

		private static void ValidateForeignKey(ForeignKeyAttribute attribute, object value, string path,
											   ImportContext context, List<string> problems)
		{
			if (value is IList list && !(value is string))
			{
				for (var i = 0; i < list.Count; i++)
				{
					ValidateSingleForeignKey(attribute, list[i], $"{path}[{i}]", context, problems);
				}

				return;
			}

			ValidateSingleForeignKey(attribute, value, path, context, problems);
		}

		private static void ValidateSingleForeignKey(ForeignKeyAttribute attribute, object value, string path,
													 ImportContext context, List<string> problems)
		{
			if (IsDefaultForeignKey(value))
			{
				if (attribute.AllowDefault)
				{
					return;
				}

				problems.Add($"Field '{path}': foreign key is empty; expected entry in " +
							 $"{attribute.TargetAssetType.Name}.{attribute.KeyFieldName}");

				return;
			}

			if (!context.ContainsKey(attribute.TargetAssetType, value, attribute.KeyFieldName))
			{
				problems.Add($"Field '{path}': foreign key '{value}' not found in " +
							 $"{attribute.TargetAssetType.Name}.{attribute.KeyFieldName}");
			}
		}

		private static bool IsDefaultForeignKey(object value)
		{
			if (value == null)
			{
				return true;
			}

			if (value is string s)
			{
				return string.IsNullOrEmpty(s);
			}

			var type = value.GetType();

			return type.IsValueType && Equals(value, Activator.CreateInstance(type));
		}

		private static void SetNestedValue(ref object root, FieldInfo[] chain, string column, string rawValue,
										   Func<string, Type, object>[] deserializers)
		{
			var leafType = chain[chain.Length - 1].FieldType;
			object parsed;

			try
			{
				parsed = DeserializeObject(rawValue, leafType, deserializers);
			}
			catch (Exception e)
			{
				throw new FormatException($"Column '{column}': cannot read '{rawValue}' as {leafType.Name} ({e.Message})", e);
			}

			SetFieldChainValue(ref root, chain, parsed);
		}

		private static void SetFieldChainValue(ref object root, FieldInfo[] chain, object value)
		{
			if (chain.Length == 1)
			{
				chain[0].SetValue(root, value);

				return;
			}

			var stack = new object[chain.Length];
			stack[0] = root;

			for (var i = 0; i < chain.Length - 1; i++)
			{
				var next = chain[i].GetValue(stack[i]) ?? Activator.CreateInstance(chain[i].FieldType);

				stack[i + 1] = next;
			}

			chain[chain.Length - 1].SetValue(stack[chain.Length - 1], value);

			for (var i = chain.Length - 2; i >= 0; i--)
			{
				chain[i].SetValue(stack[i], stack[i + 1]);
			}

			root = stack[0];
		}

		private static object GetFieldChainValue(object root, FieldInfo[] chain)
		{
			var current = root;

			for (var i = 0; i < chain.Length; i++)
			{
				if (current == null)
				{
					return null;
				}

				current = chain[i].GetValue(current);
			}

			return current;
		}

		private static void ApplyIndexedList(ref object instance, ListColumnGroup group, Func<string, Type, object>[] deserializers)
		{
			var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(group.ElementType));

			foreach (var slot in group.Slots.Values)
			{
				if (!slot.Exists(cell => cell.Value.Length > 0))
				{
					continue;
				}

				if (slot.Count == 1 && slot[0].SubFields == null)
				{
					var cell = slot[0];

					try
					{
						list.Add(DeserializeObject(cell.Value, group.ElementType, deserializers));
					}
					catch (Exception e)
					{
						throw new FormatException(
							$"Column '{cell.Column}': cannot read '{cell.Value}' as {group.ElementType.Name} ({e.Message})", e);
					}
				}
				else
				{
					var element = Activator.CreateInstance(group.ElementType);

					foreach (var cell in slot)
					{
						if (cell.Value.Length > 0)
						{
							SetNestedValue(ref element, cell.SubFields, cell.Column, cell.Value, deserializers);
						}
					}

					list.Add(element);
				}
			}

			var containerType = group.FieldChain[group.FieldChain.Length - 1].FieldType;

			SetFieldChainValue(ref instance, group.FieldChain, ToSequenceValue(containerType, group.ElementType, list));
		}

		private static void ApplyKeyedDictionary(ref object instance, DictColumnGroup group, Func<string, Type, object>[] deserializers)
		{
			var dictionary = (IDictionary)Activator.CreateInstance(group.DictionaryType);

			foreach (var rawKey in group.KeyOrder)
			{
				var cells = group.Entries[rawKey];

				if (!cells.Exists(cell => cell.Value.Length > 0))
				{
					continue;
				}

				object key;

				try
				{
					key = Parse(rawKey, group.KeyType, deserializers);
				}
				catch (Exception e)
				{
					throw new FormatException(
						$"Column '{cells[0].Column}': cannot read key '{rawKey}' as {group.KeyType.Name} ({e.Message})", e);
				}

				if (cells.Count == 1 && cells[0].SubFields == null)
				{
					var cell = cells[0];

					try
					{
						dictionary.Add(key, DeserializeObject(cell.Value, group.ValueType, deserializers));
					}
					catch (Exception e)
					{
						throw new FormatException(
							$"Column '{cell.Column}': cannot read '{cell.Value}' as {group.ValueType.Name} ({e.Message})", e);
					}
				}
				else
				{
					var value = Activator.CreateInstance(group.ValueType);

					foreach (var cell in cells)
					{
						if (cell.Value.Length > 0)
						{
							SetNestedValue(ref value, cell.SubFields, cell.Column, cell.Value, deserializers);
						}
					}

					dictionary.Add(key, value);
				}
			}

			SetFieldChainValue(ref instance, group.FieldChain, dictionary);
		}

		private static void ApplyVerticalListElement(ref object instance, VerticalListGroup group,
													 Func<string, Type, object>[] deserializers, bool append)
		{
			var containerType = group.FieldChain[group.FieldChain.Length - 1].FieldType;
			var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(group.ElementType));

			if (append && GetFieldChainValue(instance, group.FieldChain) is IEnumerable existing)
			{
				foreach (var item in existing)
				{
					list.Add(item);
				}
			}

			if (group.Cells.Exists(cell => cell.Value.Length > 0))
			{
				var element = Activator.CreateInstance(group.ElementType);

				foreach (var cell in group.Cells)
				{
					if (cell.Value.Length > 0)
					{
						SetNestedValue(ref element, cell.SubFields, cell.Column, cell.Value, deserializers);
					}
				}

				list.Add(element);
			}

			SetFieldChainValue(ref instance, group.FieldChain, ToSequenceValue(containerType, group.ElementType, list));
		}

		private static void AppendDirectSequenceValues(ref object instance, FieldInfo[] chain, string column, string value,
													   Func<string, Type, object>[] deserializers)
		{
			var containerType = chain[chain.Length - 1].FieldType;
			var elementType = GetSequenceElementType(containerType);
			var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType));

			if (GetFieldChainValue(instance, chain) is IEnumerable existing)
			{
				foreach (var item in existing)
				{
					list.Add(item);
				}
			}

			try
			{
				var added = (IList)ArrayParse(value, elementType, deserializers);

				foreach (var item in added)
				{
					list.Add(item);
				}
			}
			catch (Exception e)
			{
				throw new FormatException($"Column '{column}': cannot read '{value}' as {containerType.Name} ({e.Message})", e);
			}

			SetFieldChainValue(ref instance, chain, ToSequenceValue(containerType, elementType, list));
		}

		private static object ToSequenceValue(Type containerType, Type elementType, IList list)
		{
			if (!containerType.IsArray)
			{
				return list;
			}

			var array = Array.CreateInstance(elementType, list.Count);

			list.CopyTo(array, 0);

			return array;
		}

		private static bool TryResolveFieldChain(Type startType, string[] segments, int startIndex,
												 out FieldInfo[] chain, out bool ignored)
		{
			var list = new List<FieldInfo>(segments.Length - startIndex);
			var currentType = startType;

			ignored = false;

			for (var i = startIndex; i < segments.Length; i++)
			{
				var field = GetInstanceField(currentType, segments[i]);

				if (field == null)
				{
					chain = null;

					return false;
				}

				list.Add(field);
				ignored |= IsParseIgnored(field);

				if (i < segments.Length - 1 && !IsCompositeType(field.FieldType))
				{
					chain = null;

					return false;
				}

				currentType = field.FieldType;
			}

			chain = list.ToArray();

			return chain.Length > 0;
		}

		private static FieldInfo GetInstanceField(Type type, string name)
		{
			var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);

			return field != null && !field.IsStatic ? field : null;
		}

		private static bool IsParseIgnored(FieldInfo field)
		{
			return field.GetCustomAttributes(typeof(ParseIgnoreAttribute), false).Length > 0;
		}

		private static Type GetSequenceElementType(Type type)
		{
			if (type.IsArray)
			{
				return type.GetElementType();
			}

			if (typeof(IList).IsAssignableFrom(type) && type.IsGenericType && type.GenericTypeArguments.Length == 1)
			{
				return type.GenericTypeArguments[0];
			}

			return null;
		}

		private static bool TryGetDictionaryTypes(Type type, out Type keyType, out Type valueType, out Type concreteType)
		{
			var unityDictionaryType = typeof(UnitySerializedDictionary<,>).GetGenericTypeDefinition();

			if (type.BaseType != null && type.BaseType.IsGenericType &&
				type.BaseType.GetGenericTypeDefinition().IsAssignableFrom(unityDictionaryType))
			{
				var types = type.BaseType.GenericTypeArguments;
				keyType = types[0];
				valueType = types[1];
				concreteType = type;

				return true;
			}

			if (typeof(IDictionary).IsAssignableFrom(type) && type.IsGenericType && type.GenericTypeArguments.Length == 2)
			{
				var types = type.GenericTypeArguments;
				keyType = types[0];
				valueType = types[1];
				concreteType = typeof(Dictionary<,>).MakeGenericType(keyType, valueType);

				return true;
			}

			keyType = null;
			valueType = null;
			concreteType = null;

			return false;
		}

		private static bool IsCompositeType(Type type)
		{
			if (type == typeof(string) || type.IsPrimitive || type.IsEnum || type == typeof(decimal) ||
				type == typeof(DateTime) || type == typeof(TimeSpan) || Nullable.GetUnderlyingType(type) != null ||
				IsUnityScalarType(type) || IsKeyValueStruct(type) ||
				GetSequenceElementType(type) != null || TryGetDictionaryTypes(type, out _, out _, out _))
			{
				return false;
			}

			return type.GetFields(BindingFlags.Public | BindingFlags.Instance).Length > 0;
		}

		private static bool IsUnityScalarType(Type type)
		{
			return type == typeof(floatP) ||
				   type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4) ||
				   type == typeof(Vector2Int) || type == typeof(Vector3Int) ||
				   type == typeof(Color) || type == typeof(Color32);
		}

		private static bool TryParseUnityType(string text, Type type, out object value)
		{
			value = null;

			if (!IsUnityScalarType(type))
			{
				return false;
			}

			if (type == typeof(floatP))
			{
				value = (floatP)float.Parse(text, CultureInfo.InvariantCulture);

				return true;
			}

			if (type == typeof(Color) || type == typeof(Color32))
			{
				if (text.StartsWith("#"))
				{
					if (!ColorUtility.TryParseHtmlString(text, out var htmlColor))
					{
						throw new FormatException($"'{text}' is not a valid HTML color");
					}

					value = type == typeof(Color) ? (object)htmlColor : (Color32)htmlColor;

					return true;
				}

				var parts = text.Split(ArraySplitChars, StringSplitOptions.RemoveEmptyEntries);

				if (parts.Length != 3 && parts.Length != 4)
				{
					throw new FormatException($"Expected 3 or 4 color components or #RRGGBB, got '{text}'");
				}

				if (type == typeof(Color))
				{
					var r = float.Parse(parts[0].Trim(), CultureInfo.InvariantCulture);
					var g = float.Parse(parts[1].Trim(), CultureInfo.InvariantCulture);
					var b = float.Parse(parts[2].Trim(), CultureInfo.InvariantCulture);
					var a = parts.Length == 4 ? float.Parse(parts[3].Trim(), CultureInfo.InvariantCulture) : 1f;

					value = new Color(r, g, b, a);
				}
				else
				{
					var r = byte.Parse(parts[0].Trim(), CultureInfo.InvariantCulture);
					var g = byte.Parse(parts[1].Trim(), CultureInfo.InvariantCulture);
					var b = byte.Parse(parts[2].Trim(), CultureInfo.InvariantCulture);
					var a = parts.Length == 4 ? byte.Parse(parts[3].Trim(), CultureInfo.InvariantCulture) : (byte)255;

					value = new Color32(r, g, b, a);
				}

				return true;
			}

			var components = text.Split(ArraySplitChars, StringSplitOptions.RemoveEmptyEntries);

			if (type == typeof(Vector2))
			{
				EnsureComponentCount(components, 2, text, type);
				value = new Vector2(ParseFloat(components[0]), ParseFloat(components[1]));

				return true;
			}

			if (type == typeof(Vector3))
			{
				EnsureComponentCount(components, 3, text, type);
				value = new Vector3(ParseFloat(components[0]), ParseFloat(components[1]), ParseFloat(components[2]));

				return true;
			}

			if (type == typeof(Vector4))
			{
				EnsureComponentCount(components, 4, text, type);
				value = new Vector4(ParseFloat(components[0]), ParseFloat(components[1]), ParseFloat(components[2]), ParseFloat(components[3]));

				return true;
			}

			if (type == typeof(Vector2Int))
			{
				EnsureComponentCount(components, 2, text, type);
				value = new Vector2Int(ParseInt(components[0]), ParseInt(components[1]));

				return true;
			}

			EnsureComponentCount(components, 3, text, type);
			value = new Vector3Int(ParseInt(components[0]), ParseInt(components[1]), ParseInt(components[2]));

			return true;
		}

		private static void EnsureComponentCount(string[] components, int expected, string text, Type type)
		{
			if (components.Length != expected)
			{
				throw new FormatException($"Expected {expected} components for {type.Name}, got '{text}'");
			}
		}

		private static float ParseFloat(string value)
		{
			return float.Parse(value.Trim(), CultureInfo.InvariantCulture);
		}

		private static int ParseInt(string value)
		{
			return int.Parse(value.Trim(), CultureInfo.InvariantCulture);
		}

		private static List<(int RowIndex, Dictionary<string, string> Row)> GetSubListRows(
			List<Dictionary<string, string>> data, int startIndex)
		{
			var headerMap = new Dictionary<string, string>();

			foreach (var (key, value) in data[startIndex])
			{
				if (value.Length == 0 || value.EndsWith(SUB_LIST_SUFFIX))
				{
					continue;
				}

				headerMap.Add(key, value);
			}

			var rows = new List<(int RowIndex, Dictionary<string, string> Row)>();

			for (var i = startIndex + 1; i < data.Count; i++)
			{
				var dataLine = data[i];

				if (dataLine["Key"] != IGNORE_FIELD_CHAR)
				{
					break;
				}

				var rowData = new Dictionary<string, string>();

				foreach (var (key, value) in dataLine)
				{
					if (headerMap.TryGetValue(key, out var header))
					{
						rowData.Add(header, value);
					}
				}

				rows.Add((i, rowData));
			}

			return rows;
		}

		private static object DictionaryParse(string text, Type keyType, Type valueType, Type dictionaryType,
											  params Func<string, Type, object>[] deserializers)
		{
			var items = ArrayParse<string>(text, deserializers);
			var dictionary = (IDictionary)Activator.CreateInstance(dictionaryType);

			if (items.Count == 0)
			{
				return dictionary;
			}

			if (items[0].IndexOfAny(PairSplitChars) != -1)
			{
				foreach (var item in items)
				{
					var split = item.Split(PairSplitChars, 2);

					if (split.Length < 2)
					{
						throw new FormatException($"Dictionary entry '{item}' is missing a key/value separator");
					}

					var key = Parse(split[0], keyType, deserializers);
					var value = Parse(split[1], valueType, deserializers);

					dictionary.Add(key, value);
				}
			}
			else if (items.Count % 2 == 1)
			{
				throw new IndexOutOfRangeException(
					$"Dictionary must have an even amount of values and the following text has {items.Count} values.\nText:{text}");
			}
			else
			{
				for (var i = 0; i < items.Count; i += 2)
				{
					var key = Parse(items[i], keyType, deserializers);
					var value = Parse(items[i + 1], valueType, deserializers);

					dictionary.Add(key, value);
				}
			}

			return dictionary;
		}

		private static string[][] SplitRecords(string csv, List<int> recordLines)
		{
			var records = new List<string[]>();
			var fields = new List<string>();
			var field = new StringBuilder();
			var inQuotes = false;
			var line = 1;
			var recordLine = 1;

			void EndRecord()
			{
				fields.Add(field.ToString());
				field.Clear();

				if (fields.Exists(cell => cell.Trim().Length > 0))
				{
					records.Add(fields.ToArray());
					recordLines.Add(recordLine);
				}

				fields.Clear();
			}

			for (var i = csv.Length > 0 && csv[0] == '\uFEFF' ? 1 : 0; i < csv.Length; i++)
			{
				var c = csv[i];
				var isLineBreak = c == '\n' || (c == '\r' && (i + 1 == csv.Length || csv[i + 1] != '\n'));

				if (inQuotes)
				{
					if (c != '"')
					{
						field.Append(c);
						line += isLineBreak ? 1 : 0;
					}
					else if (i + 1 < csv.Length && csv[i + 1] == '"')
					{
						field.Append('"');
						i++;
					}
					else
					{
						inQuotes = false;
					}

					continue;
				}

				if (c == '"' && field.Length == 0)
				{
					inQuotes = true;
				}
				else if (c == ',')
				{
					fields.Add(field.ToString());
					field.Clear();
				}
				else if (isLineBreak)
				{
					EndRecord();
					line++;
					recordLine = line;
				}
				else if (c != '\r')
				{
					field.Append(c);
				}
			}

			if (inQuotes)
			{
				throw new FormatException($"Unterminated quoted cell in the row starting on line {recordLine}");
			}

			EndRecord();

			return records.ToArray();
		}

		private static bool IsKeyValueStruct(Type type)
		{
			return TryGetKeyValueTypes(type, out _, out _);
		}

		private static bool TryGetKeyValueTypes(Type type, out Type keyType, out Type valueType)
		{
			if (!type.IsGenericType)
			{
				keyType = null;
				valueType = null;

				return false;
			}

			var definition = type.GetGenericTypeDefinition();

			if (definition == typeof(KeyValuePair<,>) || definition == typeof(Pair<,>))
			{
				var args = type.GetGenericArguments();
				keyType = args[0];
				valueType = args[1];

				return true;
			}

			if (!type.IsValueType)
			{
				keyType = null;
				valueType = null;

				return false;
			}

			var fields = type.GetFields();

			if (fields.Length == 2 &&
				(fields[0].Name == "Key" || fields[0].Name == "Value1") &&
				(fields[1].Name == "Value" || fields[1].Name == "Value2"))
			{
				keyType = fields[0].FieldType;
				valueType = fields[1].FieldType;

				return true;
			}

			keyType = null;
			valueType = null;

			return false;
		}

		private static bool TryGetKeyValuePair(string data, Type type, out object key, out object value,
											   params Func<string, Type, object>[] deserializers)
		{
			if (!TryGetKeyValueTypes(type, out var keyType, out var valueType))
			{
				key = null;
				value = null;

				return false;
			}

			if (string.IsNullOrWhiteSpace(data))
			{
				key = keyType.IsValueType ? Activator.CreateInstance(keyType) : null;
				value = valueType.IsValueType ? Activator.CreateInstance(valueType) : null;

				return true;
			}

			var split = data.Split(PairSplitChars, 2);

			if (split.Length < 2)
			{
				throw new FormatException($"Pair value '{data}' is missing a key/value separator");
			}

			key = Parse(split[0], keyType, deserializers);
			value = Parse(split[1], valueType, deserializers);

			return true;
		}
	}
}
