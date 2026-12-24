using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GameLovers.GameData;
using UnityEditor;
using UnityEngine;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>Optional surface that lets tooling locate the ScriptableObject asset an importer writes.</summary>
	public interface IScriptableObjectImporter
	{
		/// <summary>The type of the ScriptableObject asset the importer writes.</summary>
		Type ScriptableObjectType { get; }
	}

	/// <summary>
	/// Imports one CSV file into the project at edit time. Concrete implementations are discovered by reflection.
	/// </summary>
	public interface ISpreadsheetImporter
	{
		/// <summary>Project-relative path of the CSV file this importer reads.</summary>
		string CsvPath { get; }

		/// <summary>
		/// Optional upstream the CSV file is pulled from: a Google Sheet URL, or an <c>.xlsx</c> path with an
		/// optional <c>#SheetName</c> suffix. Null or empty when the CSV file is authored directly.
		/// </summary>
		string Source { get; }

		/// <summary>Writes the parsed <paramref name="data"/> rows into the project.</summary>
		// ReSharper disable once ParameterTypeCanBeEnumerable.Global
		void Import(List<Dictionary<string, string>> data);
	}

	/// <summary>
	/// Internal contract enabling dry-run validation, diff preview, cross-sheet context propagation, and template
	/// CSV generation for ScriptableObject-backed importers.
	/// </summary>
	internal interface IContextAwareImporter : IScriptableObjectImporter
	{
		/// <summary>Parses rows onto their destination and returns the pending asset and JSON write.</summary>
		PreparedSpreadsheetAsset PrepareImport(List<Dictionary<string, string>> data, ImportContext context);

		/// <summary>Parses and validates into a temporary in-memory asset without writing to disk.</summary>
		ScriptableObject ImportToMemory(List<Dictionary<string, string>> data, ImportContext context);

		/// <summary>Generates a starter CSV matching this importer's expected schema, or null if unsupported.</summary>
		string GenerateTemplateCsv(bool includeTypeHints = true);
	}

	/// <summary>
	/// Imports a CSV file into the single asset of <typeparamref name="TScriptableObject"/> type, creating it
	/// next to the CSV file when the project has none.
	/// </summary>
	public abstract class ScriptableObjectImporter<TScriptableObject> :
		IScriptableObjectImporter, ISpreadsheetImporter, IContextAwareImporter where TScriptableObject : ScriptableObject
	{
		/// <inheritdoc />
		public abstract string CsvPath { get; }

		/// <inheritdoc />
		public virtual string Source => null;

		/// <summary>
		/// When true, every import also writes the asset's content as a JSON TextAsset next to it, for content
		/// that is delivered remotely and must load into a player built with a different schema.
		/// </summary>
		public virtual bool WriteJsonPayload => false;

		/// <inheritdoc />
		public Type ScriptableObjectType => typeof(TScriptableObject);

		/// <summary>Active cross-sheet lookup context during import or dry-run validation.</summary>
		protected ImportContext CurrentContext { get; private set; }

		/// <inheritdoc />
		public void Import(List<Dictionary<string, string>> data)
		{
			var validations = new List<Action>();
			var context = new ImportContext(new HashSet<Type> { typeof(TScriptableObject) }) { DeferredValidation = validations };
			using var prepared = PrepareImport(data, context);
			context.DeferredValidation = null;

			try
			{
				foreach (var validate in validations)
				{
					validate();
				}

				prepared.CreateDestination();
				prepared.StageOutputs();
				prepared.SaveAsset();
				prepared.PublishJson();
				prepared.Complete();
			}
			catch (Exception error)
			{
				try
				{
					prepared.RollBack();
				}
				catch (Exception rollbackError)
				{
					throw new AggregateException(error, rollbackError);
				}

				throw;
			}
		}

		/// <summary>
		/// Generates a starter CSV matching this importer's expected schema, or null when unsupported.
		/// </summary>
		public virtual string GenerateTemplateCsv(bool includeTypeHints = true)
		{
			return null;
		}

		/// <summary>
		/// Builds the default asset path beside <paramref name="csvPath"/>, falling back to <c>Assets/</c>.
		/// </summary>
		internal static string DefaultAssetPath(string csvPath, string typeName)
		{
			var normalized = (csvPath ?? string.Empty).Replace('\\', '/');
			var slash = normalized.LastIndexOf('/');
			var folder = slash > 0 ? normalized.Substring(0, slash) : "Assets";

			return $"{folder}/{typeName}.asset";
		}

		/// <summary>Validates parsed values after the selected sheets have been loaded, when part of a batch.</summary>
		internal void ValidateWhenReady(ImportContext context, Action validate)
		{
			if (context?.DeferredValidation == null)
			{
				validate();
				return;
			}

			context.DeferredValidation.Add(() => InContext(context, validate));
		}

		/// <inheritdoc />
		internal ScriptableObject ImportToMemory(List<Dictionary<string, string>> data, ImportContext context)
		{
			var previous = CurrentContext;
			var candidate = ScriptableObject.CreateInstance<TScriptableObject>();

			candidate.hideFlags = HideFlags.HideAndDontSave;
			CurrentContext = context ?? new ImportContext();

			try
			{
				OnImport(candidate, data);
				CurrentContext.RegisterAsset(typeof(TScriptableObject), candidate);

				return candidate;
			}
			catch
			{
				UnityEngine.Object.DestroyImmediate(candidate);
				throw;
			}
			finally
			{
				CurrentContext = previous;
			}
		}

		/// <summary>
		/// Writes the parsed rows onto the target asset. Called with the asset already located or instantiated,
		/// and with saving plus <c>OnImportComplete</c> handled by the caller.
		/// </summary>
		protected abstract void OnImport(TScriptableObject scriptableObject, List<Dictionary<string, string>> data);

		/// <summary>Runs after the asset has been written and dirtied; the base implementation does nothing.</summary>
		protected virtual void OnImportComplete(TScriptableObject scriptableObject) { }

		PreparedSpreadsheetAsset IContextAwareImporter.PrepareImport(List<Dictionary<string, string>> data, ImportContext context)
		{
			return PrepareImport(data, context);
		}

		ScriptableObject IContextAwareImporter.ImportToMemory(List<Dictionary<string, string>> data, ImportContext context)
		{
			return ImportToMemory(data, context);
		}

		private PreparedSpreadsheetAsset PrepareImport(List<Dictionary<string, string>> data, ImportContext context)
		{
			var type = typeof(TScriptableObject);
			var asset = SpreadsheetImporterEditorUtils.FindAsset(type) as TScriptableObject;
			var isNew = asset == null;
			var path = isNew ? DefaultAssetPath(CsvPath, type.Name) : AssetDatabase.GetAssetPath(asset);

			if (isNew)
			{
				asset = ScriptableObject.CreateInstance<TScriptableObject>();
			}

			var prepared = new PreparedSpreadsheetAsset(asset, path, isNew, CompleteImport);

			try
			{
				prepared.BackUpAsset();
				InContext(context, () => OnImport(asset, data));
				context.RegisterAsset(type, asset);
				return prepared;
			}
			catch (Exception error)
			{
				try
				{
					prepared.RollBack();
				}
				catch (Exception rollbackError)
				{
					throw new AggregateException(error, rollbackError);
				}
				finally
				{
					prepared.Dispose();
				}

				throw;
			}

			bool CompleteImport()
			{
				var writeJson = false;
				InContext(context, () =>
				{
					OnImportComplete(asset);
					writeJson = WriteJsonPayload;
				});
				return writeJson;
			}
		}

		private void InContext(ImportContext context, Action action)
		{
			var previous = CurrentContext;
			CurrentContext = context;

			try
			{
				action();
			}
			finally
			{
				CurrentContext = previous;
			}
		}
	}

	/// <summary>
	/// Imports one row per data entry: each row becomes one <typeparamref name="TConfig"/> in the asset's list.
	/// </summary>
	public abstract class ConfigsImporter<TConfig, TScriptableObject> :
		ScriptableObjectImporter<TScriptableObject>
		where TConfig : struct
		where TScriptableObject : ScriptableObject, IConfigsContainer<TConfig>
	{
		/// <summary>
		/// When true, a column without a matching field, or a field without a column, fails the import instead
		/// of being skipped. Turn it off when <c>Deserialize</c> maps rows by something other than field names.
		/// </summary>
		protected virtual bool StrictColumns => true;

		/// <summary>
		/// When true, <see cref="ValidationAttribute"/> and <see cref="ForeignKeyAttribute"/> attributes on
		/// <typeparamref name="TConfig"/> fields are evaluated during import and any violation fails the import.
		/// </summary>
		protected virtual bool ValidateAttributes => true;

		/// <inheritdoc />
		public override string GenerateTemplateCsv(bool includeTypeHints = true)
		{
			return CsvParser.GenerateTemplateCsv(typeof(TConfig), includeTypeHints);
		}

		/// <summary>Parses and validates all rows, collecting every error before returning the configs list.</summary>
		internal List<TConfig> ParseRows(List<Dictionary<string, string>> data, ImportContext context = null)
		{
			var activeContext = context ?? CurrentContext;
			var configs = new List<TConfig>(data.Count);
			var configRows = new List<int>(data.Count);
			var issues = new List<ImportIssue>();
			var seenKeys = new HashSet<object>();

			if (StrictColumns && data.Count > 0)
			{
				var problems = CsvParser.ValidateColumns(typeof(TConfig), data[0].Keys);

				if (problems.Count > 0)
				{
					throw new SpreadsheetImportException(SpreadsheetImportException.HeaderRow, string.Join("; ", problems));
				}
			}

			for (var i = 0; i < data.Count; i++)
			{
				if (CsvParser.IsContinuationRow(typeof(TConfig), data[i]))
				{
					if (configs.Count == 0)
					{
						issues.Add(new ImportIssue(i, "Continuation row has no parent row above it"));
						continue;
					}

					try
					{
						object parent = configs[configs.Count - 1];

						CsvParser.AppendContinuationRow(typeof(TConfig), ref parent, data[i], GetDeserializers());
						configs[configs.Count - 1] = (TConfig)parent;
					}
					catch (SpreadsheetImportException e)
					{
						issues.AddRange(e.Errors);
					}
					catch (Exception e)
					{
						issues.Add(new ImportIssue(i, e.Message));
					}

					continue;
				}

				try
				{
					var config = Deserialize(data[i]);
					var key = GetRowKey(config);

					if (key != null && !seenKeys.Add(key))
					{
						issues.Add(new ImportIssue(i, $"Duplicate key '{key}'"));
					}

					configs.Add(config);
					configRows.Add(i);
				}
				catch (SpreadsheetImportException e)
				{
					issues.AddRange(e.Errors);
				}
				catch (Exception e)
				{
					issues.Add(new ImportIssue(i, e.Message));
				}
			}

			if (issues.Count > 0 && activeContext?.DeferredValidation != null)
			{
				throw new SpreadsheetImportException(issues);
			}

			var parsedConfigs = activeContext?.DeferredValidation == null ? configs : new List<TConfig>(configs);
			ValidateWhenReady(activeContext, ValidateConfigs);
			return configs;

			void ValidateConfigs()
			{
				if (ValidateAttributes)
				{
					for (var i = 0; i < parsedConfigs.Count; i++)
					{
						foreach (var problem in CsvParser.ValidateValues(parsedConfigs[i], activeContext))
						{
							issues.Add(new ImportIssue(configRows[i], problem));
						}
					}
				}

				Validate(parsedConfigs, (row, message) => issues.Add(new ImportIssue(row, message)));

				if (issues.Count > 0)
				{
					throw new SpreadsheetImportException(issues);
				}
			}
		}

		/// <inheritdoc />
		protected override void OnImport(TScriptableObject scriptableObject, List<Dictionary<string, string>> data)
		{
			var configs = ParseRows(data, CurrentContext);

			scriptableObject.Configs = configs;
		}

		/// <summary>
		/// Turns one row into a config. The default reflects over <typeparamref name="TConfig"/>'s public
		/// fields; override for rows the parser cannot map by name alone.
		/// </summary>
		protected virtual TConfig Deserialize(Dictionary<string, string> data)
		{
			return CsvParser.DeserializeTo<TConfig>(data, GetDeserializers());
		}

		/// <summary>Custom per-type parsers handed to <see cref="CsvParser"/> before built-in conversions.</summary>
		protected virtual Func<string, Type, object>[] GetDeserializers()
		{
			return Array.Empty<Func<string, Type, object>>();
		}

		/// <summary>
		/// Optional key extracted per row to reject duplicates during import. Return null to skip duplicate checks.
		/// </summary>
		protected virtual object GetRowKey(TConfig config)
		{
			return null;
		}

		/// <summary>
		/// Optional post-parse validation pass over all imported configs; call <paramref name="reportError"/> with
		/// the zero-based data row and message for each failure.
		/// </summary>
		protected virtual void Validate(IReadOnlyList<TConfig> configs, Action<int, string> reportError) { }
	}

	/// <summary>
	/// Imports the whole sheet into one <typeparamref name="TConfig"/>: each row is a Key/Value pair naming one
	/// field of the config.
	/// </summary>
	public abstract class SingleConfigImporter<TConfig, TScriptableObject> :
		ScriptableObjectImporter<TScriptableObject>
		where TConfig : struct
		where TScriptableObject : ScriptableObject, ISingleConfigContainer<TConfig>
	{
		/// <summary>
		/// When true, <see cref="ValidationAttribute"/> and <see cref="ForeignKeyAttribute"/> attributes on
		/// <typeparamref name="TConfig"/> fields are evaluated during import and any violation fails the import.
		/// </summary>
		protected virtual bool ValidateAttributes => true;

		/// <summary>Parses and validates the single config before returning it.</summary>
		internal TConfig ParseSingle(List<Dictionary<string, string>> data, ImportContext context = null)
		{
			var activeContext = context ?? CurrentContext;
			var config = Deserialize(data);
			var issues = new List<ImportIssue>();

			ValidateWhenReady(activeContext, ValidateConfig);
			return config;

			void ValidateConfig()
			{
				if (ValidateAttributes)
				{
					foreach (var problem in CsvParser.ValidateValues(config, activeContext))
					{
						issues.Add(new ImportIssue(SpreadsheetImportException.HeaderRow, problem));
					}
				}

				Validate(config, (row, message) => issues.Add(new ImportIssue(row, message)));

				if (issues.Count > 0)
				{
					throw new SpreadsheetImportException(issues);
				}
			}
		}

		/// <inheritdoc />
		protected override void OnImport(TScriptableObject scriptableObject, List<Dictionary<string, string>> data)
		{
			scriptableObject.Config = ParseSingle(data, CurrentContext);
		}

		/// <summary>
		/// Turns the whole sheet into a single config. No default is provided, because the row-to-field
		/// mapping for a single-config sheet is entirely importer-specific.
		/// </summary>
		protected abstract TConfig Deserialize(List<Dictionary<string, string>> data);

		/// <summary>Optional post-parse validation pass over the imported config.</summary>
		protected virtual void Validate(TConfig config, Action<int, string> reportError) { }
	}

	/// <summary>
	/// Works like <see cref="SingleConfigImporter{TConfig,TScriptableObject}"/> and also reads lists of nested
	/// rows: a Key ending in <c>[]</c> starts a list whose entries are the following rows keyed <c>#</c>.
	/// </summary>
	public abstract class SingleConfigSubListImporter<TConfig, TScriptableObject> :
		SingleConfigImporter<TConfig, TScriptableObject>
		where TConfig : struct
		where TScriptableObject : ScriptableObject, ISingleConfigContainer<TConfig>
	{
		/// <inheritdoc />
		public override string GenerateTemplateCsv(bool includeTypeHints = true)
		{
			var rows = new List<string[]> { new[] { "Key", "Value" } };

			foreach (var field in typeof(TConfig).GetFields(BindingFlags.Public | BindingFlags.Instance))
			{
				if (field.IsStatic || field.GetCustomAttributes(typeof(ParseIgnoreAttribute), false).Length > 0)
				{
					continue;
				}

				var elementType = field.FieldType.IsArray
									  ? field.FieldType.GetElementType()
									  : typeof(IList).IsAssignableFrom(field.FieldType) && field.FieldType.IsGenericType
											? field.FieldType.GenericTypeArguments[0]
											: null;

				if (elementType != null && !elementType.IsPrimitive && elementType != typeof(string) && !elementType.IsEnum)
				{
					var subFields = elementType.GetFields(BindingFlags.Public | BindingFlags.Instance);
					var headerRow = new List<string> { field.Name + CsvParser.SUB_LIST_SUFFIX };

					foreach (var sub in subFields)
					{
						if (!sub.IsStatic && sub.GetCustomAttributes(typeof(ParseIgnoreAttribute), false).Length == 0)
						{
							headerRow.Add(sub.Name);
						}
					}

					rows.Add(headerRow.ToArray());
					continue;
				}

				rows.Add(new[] { field.Name, includeTypeHints ? field.FieldType.Name : string.Empty });
			}

			return CsvParser.ToCsv(rows);
		}

		/// <inheritdoc />
		protected override TConfig Deserialize(List<Dictionary<string, string>> data)
		{
			if (data.Count > 0 && (!data[0].ContainsKey("Key") || !data[0].ContainsKey("Value")))
			{
				throw new SpreadsheetImportException(SpreadsheetImportException.HeaderRow,
					"Single-config sheet requires 'Key' and 'Value' columns");
			}

			var config = new TConfig() as object;
			var type = typeof(TConfig);
			var issues = new List<ImportIssue>();

			for (var i = 0; i < data.Count; i++)
			{
				var row = data[i];
				var fieldName = row["Key"];
				var isSubList = fieldName.EndsWith(CsvParser.SUB_LIST_SUFFIX);

				if (fieldName == CsvParser.IGNORE_FIELD_CHAR || fieldName.StartsWith(CsvParser.IGNORE_COLUMN_CHAR))
				{
					continue;
				}

				if (isSubList)
				{
					fieldName = fieldName.Substring(0, fieldName.Length - CsvParser.SUB_LIST_SUFFIX.Length);
				}

				var field = type.GetField(fieldName);

				if (field == null)
				{
					issues.Add(new ImportIssue(i,
						$"Unknown key '{fieldName}': {type.Name} has no public field with that name " +
						$"(prefix the key with '{CsvParser.IGNORE_COLUMN_CHAR}' to ignore the row)"));
					continue;
				}

				try
				{
					var value = isSubList
									? CsvParser.DeserializeSubList(data, i, field.FieldType, GetDeserializers(), issues)
									: CsvParser.DeserializeObject(row["Value"], field.FieldType, GetDeserializers());

					field.SetValue(config, value);
				}
				catch (SpreadsheetImportException e)
				{
					issues.AddRange(e.Errors);
				}
				catch (Exception e)
				{
					issues.Add(new ImportIssue(i, $"Key '{fieldName}': {e.Message}"));
				}
			}

			if (issues.Count > 0)
			{
				throw new SpreadsheetImportException(issues);
			}

			return (TConfig)config;
		}

		/// <summary>
		/// Custom per-type parsers handed to <see cref="CsvParser"/> before built-in conversions.
		/// </summary>
		protected virtual Func<string, Type, object>[] GetDeserializers()
		{
			return Array.Empty<Func<string, Type, object>>();
		}
	}
}
