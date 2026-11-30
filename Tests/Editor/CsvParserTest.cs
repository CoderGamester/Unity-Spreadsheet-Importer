using System;
using System.Collections.Generic;
using System.Globalization;
using GameLovers.GameData;
using GameLovers.SpreadsheetImporter;
using GameLovers.SpreadsheetImporter.Editor;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable ClassNeverInstantiated.Global
// ReSharper disable MemberCanBePrivate.Global
// ReSharper disable CheckNamespace
// ReSharper disable UnassignedField.Global

namespace GameLovers.SpreadsheetImporter.Editor.Tests
{
	public class CsvParserTest
	{
		public enum MockEnum
		{
			MockValue,
			SecondValue
		}

		[Serializable]
		public struct MockStats
		{
			[GameLovers.GameData.Range(1, 999)]
			public int Hp;
			public int Defense;
			[ParseIgnore]
			public int CachedPower;
		}

		[Serializable]
		public struct MockReward
		{
			[GameLovers.GameData.Range(1, 1000)]
			public int Id;
			[GameLovers.GameData.Range(1, 999)]
			public int Amount;
		}

		[Serializable]
		public struct MockRichConfig
		{
			[Required]
			public string Id;
			public MockStats Stats;
			[MinLength(1)]
			public List<string> Tags;
			public List<MockReward> Drops;
			public Dictionary<string, string> Texts;
		}

		[Serializable]
		public struct MockUnityTypesConfig
		{
			public Vector2 Pos2;
			public Vector3 Pos3;
			public Vector4 Pos4;
			public Vector2Int Grid2;
			public Vector3Int Grid3;
			public Color Tint;
			public Color32 ByteTint;
			public floatP DetSpeed;
		}

		[Serializable]
		public struct MockTargetItem
		{
			public int Id;
		}

		public sealed class MockTargetItemConfigs : ScriptableObject, IConfigsContainer<MockTargetItem>
		{
			public List<MockTargetItem> Configs { get; set; }
		}

		[Serializable]
		public struct MockForeignKeyRow
		{
			[ForeignKey(typeof(MockTargetItemConfigs), nameof(MockTargetItem.Id))]
			public int PrimaryItemId;

			[ForeignKey(typeof(MockTargetItemConfigs), nameof(MockTargetItem.Id), allowDefault: true)]
			public int OptionalItemId;

			[ForeignKey(typeof(MockTargetItemConfigs), nameof(MockTargetItem.Id))]
			public List<int> BonusItemIds;
		}

		[Serializable]
		public struct MockHeroLevel
		{
			[GameLovers.GameData.Range(1, 100)]
			public int Level;
			public float Multiplier;
		}

		[Serializable]
		public struct MockHeroConfig
		{
			[Required]
			public string Id;
			public string Name;
			public List<MockHeroLevel> Levels;
		}

		public class MockArrayClass
		{
			public int[] Array;
		}

		public class MockClass
		{
			[ParseIgnore]
			public string Ignored;
			public string String;
			public int Int;
			public float Float;
			public double Double;
			public MockEnum Enum;
			public Dictionary<int, int> Dictionary;
		}

		[Test]
		// ADMIT: CsvParser.SplitRecords keeps a double-quoted cell whole, so a quoted "1,2" stays one value
		// instead of splitting on its inner comma and shifting every later column.
		// RCR: CsvParser.cs SplitRecords — change `inQuotes = true;` to `inQuotes = false;` → RED
		// (dic[0]["Array"] is "1", not "1,2"). 2026-11-15
		public void ConvertCsv_Successfully()
		{
			var csv = "Ignored,String,Int,Float,Double,Enum,Array,List,Pair,Dictionary\r\n" +
					  "Ignored,text,1,1.1,1.1,MockValue,\"1,2\",\"1,2\",\"1:2\",\"1,2\"";
			var dic = CsvParser.ConvertCsv(csv);

			Assert.AreEqual(1, dic.Count);
			Assert.AreEqual(10, dic[0].Count);
			Assert.AreEqual("Ignored", dic[0]["Ignored"]);
			Assert.AreEqual("text", dic[0]["String"]);
			Assert.AreEqual("1", dic[0]["Int"]);
			Assert.AreEqual("1.1", dic[0]["Float"]);
			Assert.AreEqual("1.1", dic[0]["Double"]);
			Assert.AreEqual("MockValue", dic[0]["Enum"]);
			Assert.AreEqual("1,2", dic[0]["Array"]);
			Assert.AreEqual("1,2", dic[0]["List"]);
			Assert.AreEqual("1:2", dic[0]["Pair"]);
			Assert.AreEqual("1,2", dic[0]["Dictionary"]);
		}

		[Test]
		// ADMIT: CsvParser.SplitRecords ends a row on a bare LF, so a file saved with LF line endings yields its
		// data rows instead of one header-only record.
		// RCR: CsvParser.cs SplitRecords — change `var isLineBreak = c == '\n' ||` to test '\f' instead → RED
		// (dic.Count is 0, not 1). 2026-11-15
		public void ConvertCsv_LfLineEndings_ParsesRows()
		{
			var csv = "int,float\n" +
					  "1,1.1\n";
			var dic = CsvParser.ConvertCsv(csv);

			Assert.AreEqual(1, dic.Count);
			Assert.AreEqual("1", dic[0]["int"]);
			Assert.AreEqual("1.1", dic[0]["float"]);
		}

		[Test]
		// ADMIT: CsvParser.SplitRecords reads a doubled quote inside a quoted cell as one literal quote instead
		// of ending the cell.
		// RCR: CsvParser.cs SplitRecords — change the doubled-quote test `csv[i + 1] == '"'` to compare with '\f'
		// → RED (dic[0]["quote"] is `say hi`, not `say "hi"`). 2026-11-15
		public void ConvertCsv_QuotedCellWithLineBreakAndDoubledQuotes_KeepsCellText()
		{
			var csv = "note,quote\r\n" +
					  "\"line1\nline2\",\"say \"\"hi\"\"\"";
			var dic = CsvParser.ConvertCsv(csv);

			Assert.AreEqual(1, dic.Count);
			Assert.AreEqual("line1\nline2", dic[0]["note"]);
			Assert.AreEqual("say \"hi\"", dic[0]["quote"]);
		}

		[Test]
		// ADMIT: CsvParser.SplitRecords opens a quoted cell only at the start of a cell, so a quote inside plain
		// text stays text instead of swallowing the cells that follow.
		// RCR: CsvParser.cs SplitRecords — change `if (c == '"' && field.Length == 0)` to `if (c == '"')` → RED
		// (FormatException: unterminated quoted cell). 2026-11-15
		public void ConvertCsv_QuoteInsideUnquotedCell_IsKeptAsText()
		{
			var csv = "size,name\n" +
					  "6\" pipe,\"a,b\"";
			var dic = CsvParser.ConvertCsv(csv);

			Assert.AreEqual("6\" pipe", dic[0]["size"]);
			Assert.AreEqual("a,b", dic[0]["name"]);
		}

		[Test]
		// ADMIT: CsvParser.SplitRecords counts line breaks inside quoted cells, so ConvertCsv reports the file
		// line each row starts on even after a multi-line cell and a blank line.
		// RCR: CsvParser.cs SplitRecords — change `line += isLineBreak ? 1 : 0;` to `line += 0;` → RED
		// (the second row is reported on line 4, not 5). 2026-11-15
		public void ConvertCsv_RowLines_ReportsFileLineOfEachRow()
		{
			var csv = "note\n" +
					  "\"line1\nline2\"\n" +
					  "\n" +
					  "last";
			var lines = new List<int>();
			var dic = CsvParser.ConvertCsv(csv, lines);

			Assert.AreEqual(2, dic.Count);
			Assert.AreEqual(new[] { 2, 5 }, lines);
		}

		[Test]
		// ADMIT: CsvParser.ConvertCsv skips comment rows whose first active column starts with `$` while keeping
		// file line numbers aligned with returned rows.
		// RCR: CsvParser.cs ConvertCsv — replace `$` row check with `false` → RED (rows.Count is 3, not 2). 2026-11-26
		public void ConvertCsv_CommentRowWithDollarPrefix_SkipsRowAndPreservesLineNumbers()
		{
			var csv = "$Note,Id,Name\n" +
					  "keep,1,Sword\n" +
					  "ignored,$Section,Comment\n" +
					  "$note-only,2,Shield\n";
			var lines = new List<int>();
			var rows = CsvParser.ConvertCsv(csv, lines);

			Assert.AreEqual(2, rows.Count);
			Assert.AreEqual("1", rows[0]["Id"]);
			Assert.AreEqual("2", rows[1]["Id"]);
			Assert.AreEqual(new[] { 2, 4 }, lines);
		}

		[Test]
		// ADMIT: CsvParser.ToCsv doubles the quotes of a cell it wraps in quotes, so the cell reads back intact.
		// RCR: CsvParser.cs ToCsv — change `cell.Replace("\"", "\"\"")` to replace a quote with one quote → RED
		// (the csv holds `"say "hi""`, not `"say ""hi"""`). 2026-11-15
		public void ToCsv_CellsNeedingQuotes_AreQuotedAndReadBack()
		{
			var row = new[] { "plain", "a,b", "say \"hi\"", " padded " };
			var csv = CsvParser.ToCsv(new[] { new[] { "A", "B", "C", "D" }, row });
			var dic = CsvParser.ConvertCsv(csv);

			Assert.AreEqual("A,B,C,D\nplain,\"a,b\",\"say \"\"hi\"\"\",\" padded \"\n", csv);
			Assert.AreEqual("a,b", dic[0]["B"]);
			Assert.AreEqual("say \"hi\"", dic[0]["C"]);
		}

		[Test]
		// ADMIT: CsvParser.ValidateColumns reports a field with no column unless the field carries [ParseIgnore].
		// RCR: CsvParser.cs ValidateColumns — change the attribute test `.Length == 0` to `.Length == 1` → RED
		// (problems[0] names the ignored field 'Ignored', not 'Dictionary'). 2026-11-15
		public void ValidateColumns_UnknownColumnAndMissingField_ReportsBothAndSkipsIgnoredField()
		{
			var problems = CsvParser.ValidateColumns(typeof(MockClass),
				new[] { "String", "Int", "Float", "Double", "Enum", "Extra" });

			Assert.AreEqual(2, problems.Count);
			StringAssert.StartsWith("Missing column 'Dictionary'", problems[0]);
			StringAssert.StartsWith("Unknown column 'Extra'", problems[1]);
		}

		[Test]
		// ADMIT: CsvParser.ValidateColumns validates nested dot paths, colon collections, and vertical list fields,
		// reporting missing nested or vertical sub-fields.
		// RCR: CsvParser.cs CollectMissingColumns — disable nested/vertical recursion → RED (valid/missing mismatch). 2026-11-26
		public void ValidateColumns_NestedAndMultiColumnHeaders_AcceptsValidAndFlagsMissingNestedField()
		{
			var valid = CsvParser.ValidateColumns(typeof(MockRichConfig),
				new[] { "Id", "Stats.Hp", "Stats.Defense", "Tags:1", "Drops:0.Id", "Drops:0.Amount", "Texts:en" });
			var missingNested = CsvParser.ValidateColumns(typeof(MockRichConfig),
				new[] { "Id", "Stats.Hp", "Tags:1", "Drops:0.Id", "Texts:en" });
			var missingVertical = CsvParser.ValidateColumns(typeof(MockHeroConfig),
				new[] { "Id", "Name", "Levels.Level" });

			Assert.IsEmpty(valid);
			Assert.AreEqual(1, missingNested.Count);
			StringAssert.StartsWith("Missing column 'Stats.Defense'", missingNested[0]);
			Assert.AreEqual(1, missingVertical.Count);
			StringAssert.StartsWith("Missing column 'Levels.Multiplier'", missingVertical[0]);
		}

		[Test]
		// ADMIT: CsvParser.ConvertCsv starts its row loop at index 1, treating line 0 as the header, so a
		// header-only sheet produces no rows.
		// RCR: CsvParser.cs ConvertCsv — change `for (var i = 1; i < lines.Length; i++)` to start at 0 → RED
		// (dic.Count becomes 1, not 0; the header line is emitted as data).
		public void ConvertCsv_OnlyHeadlines_EmptyResult()
		{
			var csv = "int,float,double,enum,pair";
			var dic = CsvParser.ConvertCsv(csv);

			Assert.AreEqual(0, dic.Count);
		}

		[Test]
		// ADMIT: CsvParser.ConvertCsv pads a short data row with an empty string for every header past the
		// row's value count, rather than indexing past the end of the row.
		// RCR: CsvParser.cs ConvertCsv — change the `if (j >= values.Length)` pad branch to `if (false)` →
		// RED (IndexOutOfRangeException from `values[j]` on the missing "double" column).
		public void ConvertCsv_MissMatchColumnsCount_FillsWithDefaultData()
		{
			var csv = "int,float,double\r\n" +
					  "1,1.1";
			var dic = CsvParser.ConvertCsv(csv);

			Assert.AreEqual("", dic[0]["double"]);
		}

		[Test]
		// ADMIT: CsvParser.DeserializeTo skips any field carrying [ParseIgnore], so a CSV column whose name
		// matches an ignored field is never written to the instance.
		// RCR: CsvParser.cs IsParseIgnored — change `> 0` to `> 1` → RED
		// (result.Ignored is "Ignored" instead of null).
		public void Deserialize_Successfully()
		{
			var csv = "Ignored,String,Int,Float,Double,Enum,Array,List,Pair,Dictionary\r\n" +
					  "Ignored,text,1,1.1,1.1,MockValue,\"1,2\",\"1,2\",\"1:2\",\"1,2\"";
			var dic = CsvParser.ConvertCsv(csv);
			var result = CsvParser.DeserializeTo<MockClass>(dic[0]);

			Assert.AreEqual(null, result.Ignored);
			Assert.AreEqual("text", result.String);
			Assert.AreEqual(1, result.Int);
			Assert.AreEqual(1.1f, result.Float);
			Assert.AreEqual(1.1d, result.Double);
			Assert.AreEqual(MockEnum.MockValue, result.Enum);
			Assert.AreEqual(new Dictionary<int, int> { { 1, 2 } }, result.Dictionary);
		}

		[Test]
		// ADMIT: CsvParser.DeserializeTo skips a field the CSV has no column for, leaving it at its default
		// rather than faulting on the absent dictionary key.
		// RCR: CsvParser.cs DeserializeTo — delete the TryBindColumn loop guard → RED.
		public void Deserialize_MissingFields_Successfully()
		{
			var csv = "Int,Float\r\n" +
					  "1,1.1";
			var dic = CsvParser.ConvertCsv(csv);
			var result = CsvParser.DeserializeTo<MockClass>(dic[0]);

			Assert.AreEqual(null, result.String);
			Assert.AreEqual(1, result.Int);
			Assert.AreEqual(1.1f, result.Float);
			Assert.AreEqual(0, result.Double);
			Assert.AreEqual(MockEnum.MockValue, result.Enum);
			Assert.AreEqual(null, result.Dictionary);
		}

		[Test]
		// ADMIT: CsvParser.DeserializeTo populates nested structs, numerically sorted colon lists skipping blank
		// slots, and colon-keyed dictionaries preserving dotted keys and quoted commas.
		// RCR: CsvParser.cs ApplyIndexedList — skip blank-slot check → RED (Tags has 3 elements instead of 2). 2026-11-26
		public void Deserialize_NestedStructAndMultiColumnCollections_PopulatesAllFields()
		{
			var csv = "Id,Stats.Hp,Stats.Defense,Tags:10,Tags:2,Tags:3,Drops:1.Id,Drops:1.Amount,Drops:2.Id,Drops:2.Amount,Texts:en,Texts:ui.title,Texts:empty\n" +
					  "HERO,120,40,late,early,,7,3,,,\"Hello, world\",Hero Title,\n";
			var rows = CsvParser.ConvertCsv(csv);
			var result = CsvParser.DeserializeTo<MockRichConfig>(rows[0]);

			Assert.AreEqual("HERO", result.Id);
			Assert.AreEqual(120, result.Stats.Hp);
			Assert.AreEqual(40, result.Stats.Defense);
			CollectionAssert.AreEqual(new[] { "early", "late" }, result.Tags);
			Assert.AreEqual(1, result.Drops.Count);
			Assert.AreEqual(7, result.Drops[0].Id);
			Assert.AreEqual(3, result.Drops[0].Amount);
			Assert.AreEqual(2, result.Texts.Count);
			Assert.AreEqual("Hello, world", result.Texts["en"]);
			Assert.AreEqual("Hero Title", result.Texts["ui.title"]);
		}

		[Test]
		// ADMIT: CsvParser.TryParseUnityType parses Vector2/3/4, Vector2Int/3Int, Color, and Color32 with invariant
		// culture so they survive JsonUtility round-trip serialization.
		// RCR: CsvParser.cs TryParseUnityType — disable `type == typeof(Vector2)` branch → RED (FormatException). 2026-11-26
		public void Deserialize_UnityTypes_ParsesAndRoundTripsThroughJsonUtility()
		{
			var csv = "Pos2,Pos3,Pos4,Grid2,Grid3,Tint,ByteTint,DetSpeed\n" +
					  "\"1.5,2.5\",\"1,2,3\",\"1,2,3,4\",\"5,6\",\"7,8,9\",#FF8000,\"10,20,30,40\",3.75\n";
			var rows = CsvParser.ConvertCsv(csv);
			var parsed = CsvParser.DeserializeTo<MockUnityTypesConfig>(rows[0]);
			var roundTripped = JsonUtility.FromJson<MockUnityTypesConfig>(JsonUtility.ToJson(parsed));

			Assert.AreEqual(new Vector2(1.5f, 2.5f), roundTripped.Pos2);
			Assert.AreEqual(new Vector3(1f, 2f, 3f), roundTripped.Pos3);
			Assert.AreEqual(new Vector4(1f, 2f, 3f, 4f), roundTripped.Pos4);
			Assert.AreEqual(new Vector2Int(5, 6), roundTripped.Grid2);
			Assert.AreEqual(new Vector3Int(7, 8, 9), roundTripped.Grid3);
			Assert.AreEqual(1f, roundTripped.Tint.r, 0.01f);
			Assert.AreEqual(128f / 255f, roundTripped.Tint.g, 0.01f);
			Assert.AreEqual(new Color32(10, 20, 30, 40), roundTripped.ByteTint);
			Assert.AreEqual(((floatP)3.75f).RawValue, roundTripped.DetSpeed.RawValue);
		}

		[Test]
		// ADMIT: CsvParser.GenerateTemplateCsv expands nested structs and composite list fields into dot-separated
		// headers that pass ValidateColumns and prefixes the type-hint row with `$`.
		// RCR: CsvParser.cs CollectTemplateColumns — disable composite list expansion → RED (3 headers, not 4). 2026-11-26
		public void GenerateTemplateCsv_NestedAndVerticalFields_ProducesValidStrictHeaders()
		{
			var csv = CsvParser.GenerateTemplateCsv(typeof(MockHeroConfig));
			var headerLine = csv.Split('\n')[0];
			var headers = headerLine.Split(',');

			CollectionAssert.AreEqual(new[] { "Id", "Name", "Levels.Level", "Levels.Multiplier" }, headers);
			Assert.IsEmpty(CsvParser.ValidateColumns(typeof(MockHeroConfig), headers));
			Assert.IsEmpty(CsvParser.ConvertCsv(csv));
		}

		[Test]
		// ADMIT: CsvParser.ValidateValues checks [ForeignKey] on single fields and lists against ImportContext while
		// honoring AllowDefault for empty/default values.
		// RCR: CsvParser.cs ValidateSingleForeignKey — disable `ContainsKey` check → RED (problems.Count is 1, not 3). 2026-11-26
		public void ValidateValues_ForeignKeyAttribute_AcceptsKnownKeysAndRejectsMissingOrEmpty()
		{
			var targets = ScriptableObject.CreateInstance<MockTargetItemConfigs>();

			try
			{
				targets.Configs = new List<MockTargetItem> { new MockTargetItem { Id = 1 }, new MockTargetItem { Id = 2 } };

				var context = new ImportContext();

				context.RegisterAsset(typeof(MockTargetItemConfigs), targets);

				var valid = new MockForeignKeyRow
				{
					PrimaryItemId = 1,
					OptionalItemId = 0,
					BonusItemIds = new List<int> { 1, 2 }
				};
				var invalid = new MockForeignKeyRow
				{
					PrimaryItemId = 0,
					OptionalItemId = 99,
					BonusItemIds = new List<int> { 1, 42 }
				};

				Assert.IsEmpty(CsvParser.ValidateValues(valid, context));

				var problems = CsvParser.ValidateValues(invalid, context);

				Assert.AreEqual(3, problems.Count);
				StringAssert.Contains("Field 'PrimaryItemId'", problems[0]);
				StringAssert.Contains("Field 'OptionalItemId'", problems[1]);
				StringAssert.Contains("Field 'BonusItemIds[1]'", problems[2]);
			}
			finally
			{
				UnityEngine.Object.DestroyImmediate(targets);
			}
		}

		[Test]
		// ADMIT: CsvParser.ValidateValues evaluates GameData ValidationAttributes recursively across nested structs
		// and lists, naming each failing field path.
		// RCR: CsvParser.cs ValidateObject — disable `!validator.IsValid` check → RED (problems.Count is 0, not 4). 2026-11-26
		public void ValidateValues_NestedAttributes_ReportsEveryViolationWithFieldPath()
		{
			var config = new MockRichConfig
			{
				Id = "",
				Stats = new MockStats { Hp = 0, Defense = 10 },
				Tags = new List<string>(),
				Drops = new List<MockReward> { new MockReward { Id = 1, Amount = 0 } }
			};

			var problems = CsvParser.ValidateValues(config);

			Assert.AreEqual(4, problems.Count);
			StringAssert.Contains("Field 'Id'", problems[0]);
			StringAssert.Contains("Field 'Stats.Hp'", problems[1]);
			StringAssert.Contains("Field 'Tags'", problems[2]);
			StringAssert.Contains("Field 'Drops[0].Amount'", problems[3]);
		}

		[Test]
		// ADMIT: CsvParser.ArrayParse splits on every bracket form in ArraySplitChars, so `1,[2],{3,4},(5),6`
		// flattens to six elements rather than treating brackets as literal text.
		// RCR: CsvParser.cs ArraySplitChars — remove '[' and ']' from the array → RED (the "[2]" element no
		// longer splits, so Parse<int> throws FormatException on it).
		public void ArrayParse_Successfully()
		{
			var result = CsvParser.ArrayParse<int>("1,[2],{3,4},(5),6");

			Assert.AreEqual(new[] { 1, 2, 3, 4, 5, 6 }, result);
		}

		[Test]
		// ADMIT: CsvParser.TryGetKeyValueTypes recognizes System.Collections.Generic.KeyValuePair<,> alongside
		// public-field Pair structs.
		// RCR: CsvParser.cs TryGetKeyValueTypes — disable `typeof(KeyValuePair<,>)` check → RED (InvalidCastException). 2026-11-26
		public void ArrayParsePair_GenericKeyValuePairs_ParsesAllEntries()
		{
			var result = CsvParser.ArrayParse<KeyValuePair<int, int>>("1:2,(3 < 4),[5 > 6],{7 = 8}");
			var expected = new[]
			{
				new KeyValuePair<int, int>(1, 2),
				new KeyValuePair<int, int>(3, 4),
				new KeyValuePair<int, int>(5, 6),
				new KeyValuePair<int, int>(7, 8)
			};

			CollectionAssert.AreEqual(expected, result);
		}

		[Test]
		// ADMIT: CsvParser.TryGetKeyValueTypes recognizes GameLovers.GameData.Pair<,> reference-type pairs so
		// consumer configs using Pair<TKey, TValue> parse without falling through to JSON deserialization.
		// RCR: CsvParser.cs TryGetKeyValueTypes — remove `|| definition == typeof(Pair<,>)` → RED (JsonSerializationException). 2026-11-26
		public void ArrayParsePair_GameDataReferencePair_ParsesClassPairs()
		{
			var intPairs = CsvParser.ArrayParse<Pair<int, int>>("1>2,3>4");
			var stringPair = CsvParser.Parse<Pair<string, string>>("a>b");

			Assert.AreEqual(2, intPairs.Count);
			Assert.AreEqual(1, intPairs[0].Key);
			Assert.AreEqual(2, intPairs[0].Value);
			Assert.AreEqual(3, intPairs[1].Key);
			Assert.AreEqual(4, intPairs[1].Value);
			Assert.AreEqual("a", stringPair.Key);
			Assert.AreEqual("b", stringPair.Value);
		}

		[Test]
		// ADMIT: CsvParser.DictionaryParse consumes a flat, non-paired cell two values at a time as
		// key/value, so `1,2,3,4` becomes {1:2, 3:4}.
		// RCR: CsvParser.cs DictionaryParse — change the flat-pair loop step `i += 2` to `i += 1` → RED
		// (ArgumentException on a duplicate key: {1:2} then {2:3} then {3:4} collide).
		public void DictionaryParse_Successfully()
		{
			var result = CsvParser.DictionaryParse<int, int>("1,2,3,4");

			Assert.AreEqual(new Dictionary<int, int> { { 1, 2 }, { 3, 4 } }, result);
		}

		[Test]
		// ADMIT: CsvParser.DictionaryParse detects the paired form by scanning the FIRST element for any
		// PairSplitChars character, and only then splits each element on that set.
		// RCR: CsvParser.cs DictionaryParse — invert `items[0].IndexOfAny(PairSplitChars) != -1` to `== -1` →
		// RED (takes the flat branch; "1:2" is parsed as a single int and throws FormatException).
		public void DictionaryParsePair_Successfully()
		{
			var result = CsvParser.DictionaryParse<int, int>("1:2,(3>4)");

			Assert.AreEqual(new Dictionary<int, int> { { 1, 2 }, { 3, 4 } }, result);
		}

		[Test]
		// ADMIT: CsvParser.DictionaryParse returns an empty dictionary for empty text instead of null.
		// RCR: CsvParser.cs DictionaryParse — return `null` when `items.Count == 0` → RED (Expected: not null). 2026-11-26
		public void DictionaryParse_EmptyText_ReturnsEmptyDictionary()
		{
			var result = CsvParser.DictionaryParse<string, int>("");

			Assert.IsNotNull(result);
			Assert.AreEqual(0, result.Count);
		}

		[Test]
		// ADMIT: CsvParser.DictionaryParse splits paired entries on only the first separator so values with colons
		// such as URLs and timestamps stay intact.
		// RCR: CsvParser.cs DictionaryParse — change `item.Split(PairSplitChars, 2)` to `item.Split(PairSplitChars)`
		// → RED (site is "https", not "https://example.com"). 2026-11-26
		public void DictionaryParse_ValueContainingColons_KeepsFullValueAfterFirstSeparator()
		{
			var result = CsvParser.DictionaryParse<string, string>("site:https://example.com,time:12:30:00");

			Assert.AreEqual("https://example.com", result["site"]);
			Assert.AreEqual("12:30:00", result["time"]);
		}

		[Test]
		// ADMIT: CsvParser.DictionaryParse throws FormatException when a paired entry has no key/value separator.
		// RCR: CsvParser.cs DictionaryParse — disable `split.Length < 2` guard → RED (IndexOutOfRangeException). 2026-11-26
		public void DictionaryParse_PairedEntryMissingSeparator_ThrowsFormatException()
		{
			Assert.Throws<FormatException>(() => CsvParser.DictionaryParse<int, int>("1:2,3"));
		}

		[Test]
		// ADMIT: CsvParser.DictionaryParse rejects a flat cell with an odd value count instead of silently
		// dropping the trailing unpaired value.
		// RCR: CsvParser.cs DictionaryParse — change the guard `items.Count % 2 == 1` to `== 3` (never true
		// for this input) → RED (Assert.Throws<IndexOutOfRangeException> fails: no exception thrown).
		public void DictionaryParse_ElementOddAmount_ThrowsException()
		{
			Assert.Throws<IndexOutOfRangeException>(() => CsvParser.DictionaryParse<int, int>("1,2,3"));
		}

		[Test]
		// ADMIT: CsvParser.DeserializeTo names the column and the cell text when a cell cannot be converted.
		// RCR: CsvParser.cs SetNestedValue — change the message prefix `Column '{column}': cannot read` to
		// `Field: cannot read` → RED (the message starts with "Field: cannot read 'abc' as Int32"). 2026-11-15
		public void Deserialize_UnreadableCell_NamesColumnAndValue()
		{
			var data = new Dictionary<string, string> { { "Int", "abc" } };
			var exception = Assert.Throws<FormatException>(() => CsvParser.DeserializeTo<MockClass>(data));

			StringAssert.StartsWith("Column 'Int': cannot read 'abc' as Int32", exception.Message);
		}

		[Test]
		// ADMIT: CsvParser.DeserializeObject converts the parsed list into an array for an array field instead
		// of handing a List<T> to a T[] field.
		// RCR: CsvParser.cs DeserializeObject — change `list.CopyTo(array, 0);` to `list.Clear();` → RED
		// (result.Array[0] is 0, not 1). 2026-11-15
		public void Deserialize_ArrayField_ReturnsArrayOfTheCellValues()
		{
			var data = new Dictionary<string, string> { { "Array", "1,2,3" } };
			var result = CsvParser.DeserializeTo<MockArrayClass>(data);

			Assert.AreEqual(new[] { 1, 2, 3 }, result.Array);
		}

		[Test]
		// ADMIT: CsvParser.GetSubListRows skips blank cells of a sub-list header row, so unused columns do
		// not collide on an empty sub-field name.
		// RCR: CsvParser.cs GetSubListRows — delete `value.Length == 0 ||` from the skip test → RED
		// (ArgumentException: an item with the same key has already been added). 2026-11-15
		public void DeserializeSubList_BlankHeaderCells_AreSkipped()
		{
			var data = new List<Dictionary<string, string>>
			{
				new() { { "Key", "Rewards[]" }, { "Value", "Id" }, { "C", "Amount" }, { "D", "" }, { "E", "" } },
				new() { { "Key", "#" }, { "Value", "7" }, { "C", "10" }, { "D", "" }, { "E", "" } }
			};
			var result = (List<MockReward>)CsvParser.DeserializeSubList(data, 0, typeof(List<MockReward>), "Rewards");

			Assert.AreEqual(1, result.Count);
			Assert.AreEqual(7, result[0].Id);
			Assert.AreEqual(10, result[0].Amount);
		}

		[Test]
		// ADMIT: CsvParser.DeserializeSubList converts sub-lists to T[] for array fields and attributes sub-row
		// parse errors to the failing `#` row index.
		// RCR: CsvParser.cs DeserializeSubList — disable `if (type.IsArray)` → RED (InvalidCastException). 2026-11-26
		public void DeserializeSubList_ArrayFieldAndInvalidSubRow_SupportsArraysAndReportsSubRowIndex()
		{
			var validData = new List<Dictionary<string, string>>
			{
				new() { { "Key", "Rewards[]" }, { "Value", "Id" }, { "C", "Amount" } },
				new() { { "Key", "#" }, { "Value", "7" }, { "C", "10" } }
			};
			var arrayResult = (MockReward[])CsvParser.DeserializeSubList(validData, 0, typeof(MockReward[]), "Rewards");

			Assert.AreEqual(1, arrayResult.Length);
			Assert.AreEqual(7, arrayResult[0].Id);

			var badData = new List<Dictionary<string, string>>
			{
				new() { { "Key", "Rewards[]" }, { "Value", "Id" }, { "C", "Amount" } },
				new() { { "Key", "#" }, { "Value", "7" }, { "C", "10" } },
				new() { { "Key", "#" }, { "Value", "bad" }, { "C", "20" } }
			};
			var exception = Assert.Throws<SpreadsheetImportException>(() =>
				CsvParser.DeserializeSubList(badData, 0, typeof(List<MockReward>), "Rewards"));

			Assert.AreEqual(2, exception.Row);
			StringAssert.Contains("Column 'Id'", exception.Message);
		}

		[Test]
		// ADMIT: CsvParser.Parse runs custom deserializers before built-in enum and string parsing so callers can
		// override aliases or normalization.
		// RCR: CsvParser.cs Parse — bypass `deserializers` loop → RED (ArgumentException on "second"). 2026-11-26
		public void Parse_CustomDeserializer_RunsBeforeBuiltInEnumAndStringParsing()
		{
			Func<string, Type, object> aliasEnum = (text, type) =>
				type == typeof(MockEnum) && text.Equals("second", StringComparison.OrdinalIgnoreCase)
					? (object)MockEnum.SecondValue
					: null;

			Assert.AreEqual(MockEnum.SecondValue, CsvParser.Parse<MockEnum>("second", aliasEnum));
		}

		[Test]
		// ADMIT: CsvParser.TryGetKeyValuePair throws FormatException when a non-empty pair cell lacks a separator.
		// RCR: CsvParser.cs TryGetKeyValuePair — disable `split.Length < 2` guard → RED (IndexOutOfRangeException). 2026-11-26
		public void Parse_KeyValuePairMissingSeparator_ThrowsFormatException()
		{
			Assert.Throws<FormatException>(() => CsvParser.Parse<KeyValuePair<int, int>>("1"));
		}

		[Test]
		// ADMIT: CsvParser.Parse converts value types with the invariant culture, so "1.5" reads as 1.5 on a
		// machine whose regional settings use a decimal comma.
		// RCR: CsvParser.cs Parse — change `Convert.ChangeType(text, type, CultureInfo.InvariantCulture)` to
		// `Convert.ChangeType(text, type)` → RED (FormatException under fi-FI). 2026-11-15
		public void ParseFloat_CommaDecimalCulture_ReadsInvariantText()
		{
			var culture = CultureInfo.CurrentCulture;

			try
			{
				CultureInfo.CurrentCulture = new CultureInfo("fi-FI");

				Assert.AreEqual(1.5f, CsvParser.Parse<float>("1.5"));
			}
			finally
			{
				CultureInfo.CurrentCulture = culture;
			}
		}

		[Test]
		// ADMIT: CsvParser.Parse converts an unrecognised value type through Convert.ChangeType against the
		// REQUESTED type, so "1" comes back as a boxed int rather than as its source string.
		// RCR: CsvParser.cs Parse — change `Convert.ChangeType(text, type, CultureInfo.InvariantCulture)` to convert
		// to `typeof(string)` instead → RED (InvalidCastException unboxing the string as int). 2026-11-15
		public void ParseInt_Successfully()
		{
			var result = CsvParser.Parse<int>("1");

			Assert.AreEqual(1, result);
		}

		[Test]
		// ADMIT: CsvParser.Parse rethrows a conversion failure rather than swallowing it and returning a
		// default, so a malformed cell fails the import loudly instead of importing a silent zero.
		// RCR: CsvParser.cs Parse — return 0 on Convert.ChangeType failure → RED (no exception thrown).
		public void ParseInt_WithFloat_ThrowsException()
		{
			Assert.Throws<FormatException>(() => CsvParser.Parse<int>("1.1f"));
		}
	}
}
