using System;
using System.Collections.Generic;
using System.IO;
using GameLovers.GameData;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameLovers.SpreadsheetImporter.Editor.Tests
{
	public class SpreadsheetImporterEditorUtilsTest
	{
		public struct MockHeroLevel
		{
			[GameLovers.GameData.Range(1, 100)]
			public int Level;
			public float Multiplier;
		}

		public struct MockHeroRow
		{
			[Required]
			public string Id;
			[GameLovers.GameData.Range(1, 500)]
			public int Power;
			public List<MockHeroLevel> Levels;
		}

		public sealed class MockHeroConfigs : ScriptableObject, IConfigsContainer<MockHeroRow>
		{
			public List<MockHeroRow> Configs { get; set; }
		}

		// Abstract so TypeCache importer discovery ignores it (see Tests/AGENTS.md).
		public abstract class MockHeroImporterBase : ConfigsImporter<MockHeroRow, MockHeroConfigs>
		{
			protected override object GetRowKey(MockHeroRow config) => config.Id;
		}

		public struct MockSingleConfig
		{
			[Required]
			public string Title;
		}

		public sealed class MockSingleConfigs : ScriptableObject, ISingleConfigContainer<MockSingleConfig>
		{
			public MockSingleConfig Config { get; set; }
		}

		public abstract class MockSingleImporterBase : SingleConfigSubListImporter<MockSingleConfig, MockSingleConfigs>
		{
		}

		public struct MockLootRow
		{
			public int Id;
			[ForeignKey(typeof(MockHeroConfigs), nameof(MockHeroRow.Id))]
			public string OwnerHeroId;
		}

		public sealed class MockLootConfigs : ScriptableObject, IConfigsContainer<MockLootRow>
		{
			public List<MockLootRow> Configs { get; set; }
		}

		public abstract class MockLootImporterBase : ConfigsImporter<MockLootRow, MockLootConfigs>
		{
		}

		private const string Sheet = "https://docs.google.com/spreadsheets/d/SHEET_id-1";

		private ISpreadsheetImporter _importer;
		private ISpreadsheetImporter _otherImporter;
		private string _csvPath;

		[SetUp]
		public void SetUp()
		{
			_csvPath = Path.Combine(Path.GetTempPath(), $"SpreadsheetImporterTest-{Guid.NewGuid():N}.csv");
			File.WriteAllText(_csvPath, "Name\nA\nB\n");
			_importer = Substitute.For<ISpreadsheetImporter>();
			_otherImporter = Substitute.For<ISpreadsheetImporter, IScriptableObjectImporter>();
			_importer.CsvPath.Returns(_csvPath);
			_otherImporter.CsvPath.Returns(_csvPath);
		}

		[TearDown]
		public void TearDown()
		{
			File.Delete(_csvPath);
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.Run records a failing importer's path:line error, counts it, and still
		// runs the importers after it.
		// RCR: SpreadsheetImporterEditorUtils.cs Run — delete `report.Failed++;` → RED (Failed is 0). 2026-11-16
		public void Run_OneImporterFails_RecordsTheErrorAndRunsTheNextImporter()
		{
			_importer.When(importer => importer.Import(Arg.Any<List<Dictionary<string, string>>>()))
				.Do(_ => throw new SpreadsheetImportException(1, "bad row"));
			LogAssert.Expect(LogType.Error, $"{_csvPath}:3: bad row");

			var report = SpreadsheetImporterEditorUtils.Run(new[] { _importer, _otherImporter }, false, null);

			Assert.AreEqual(1, report.Failed);
			Assert.AreEqual($"{_csvPath}:3: bad row", report.Results[0].Error);
			Assert.AreEqual(2, report.Results[1].Rows);
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.Run reports how many data rows each importer imported.
		// RCR: SpreadsheetImporterEditorUtils.cs Run — change `result.Rows = Import(importer, context);` to
		// `Import(importer, context);` → RED (Rows is 0). 2026-11-26
		public void Run_SuccessfulImport_ReportsTheRowCountWithoutError()
		{
			var report = SpreadsheetImporterEditorUtils.Run(new[] { _importer }, false, null);

			Assert.AreEqual(0, report.Failed);
			Assert.AreEqual(2, report.Results[0].Rows);
			Assert.IsTrue(string.IsNullOrEmpty(report.Results[0].Error));
		}

		[Test]
		// ADMIT: ImportReport serializes its counters under the field names agents read from the JSON report.
		// RCR: ImportReport.cs ImportReport — change `public int Failed;` to `public int Failed { get; set; }`
		// → RED (the JSON has no Failed field). 2026-11-16
		public void ImportReport_ToJson_WritesTheReportFieldNames()
		{
			var report = new ImportReport { Failed = 1 };

			report.Results.Add(new ImportResult { Importer = "ItemsImporter", Rows = 2, Error = "x.csv:3: bad" });

			var json = JsonUtility.ToJson(report);

			StringAssert.Contains("\"Failed\":1", json);
			StringAssert.Contains("\"Importer\":\"ItemsImporter\"", json);
			StringAssert.Contains("\"Rows\":2", json);
			StringAssert.Contains("\"Error\":\"x.csv:3: bad\"", json);
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.SelectImporters keeps only the importers named on the command line.
		// RCR: SpreadsheetImporterEditorUtils.cs SelectImporters — change `if (names == null)` to `if (names != "")`
		// → RED (both importers are returned). 2026-11-16
		public void SelectImporters_OneName_ReturnsOnlyThatImporter()
		{
			Assume.That(_otherImporter.GetType().Name, Is.Not.EqualTo(_importer.GetType().Name));

			var selected = SpreadsheetImporterEditorUtils.SelectImporters(new[] { _importer, _otherImporter },
				_otherImporter.GetType().Name);

			CollectionAssert.AreEqual(new[] { _otherImporter }, selected);
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.SelectImporters fails on a name that matches no importer instead of
		// silently running fewer importers.
		// RCR: SpreadsheetImporterEditorUtils.cs SelectImporters — change `if (requested.Count > 0)` to
		// `if (requested.Count > 1)` → RED (no ArgumentException). 2026-11-16
		public void SelectImporters_UnknownName_ThrowsListingTheAvailableImporters()
		{
			var available = _importer.GetType().Name;

			var exception = Assert.Throws<ArgumentException>(() =>
				SpreadsheetImporterEditorUtils.SelectImporters(new[] { _importer }, $"{available}, Missing"));

			StringAssert.Contains("Missing", exception.Message);
			StringAssert.Contains($"available: {available}", exception.Message);
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.ArgValue returns the argument after the flag even when it starts with a
		// dash, as a Google spreadsheet id can.
		// RCR: SpreadsheetImporterEditorUtils.cs ArgValue — change `index + 1 >= args.Length` to
		// `index + 1 >= args.Length || args[index + 1].StartsWith("-")` → RED (ArgumentException). 2026-11-16
		public void ArgValue_ValueStartingWithDash_ReturnsIt()
		{
			var args = new[] { "Unity", "-spreadsheetId", "-abc_1", "-quit" };

			Assert.AreEqual("-abc_1", SpreadsheetImporterEditorUtils.ArgValue(args, "-spreadsheetId"));
		}

		[TestCase("/keys/arg.json", true, "/keys/env.json", "/keys/arg.json")]
		[TestCase(null, true, "/keys/env.json", null)]
		[TestCase(" ", false, "/keys/env.json", "/keys/env.json")]
		[TestCase(null, false, "", null)]
		// ADMIT: SpreadsheetImporterEditorUtils.ServiceAccountKeyFor lets a signed-in user win over GOOGLE_APPLICATION_CREDENTIALS
		// but not over an explicit command-line key.
		// RCR: SpreadsheetImporterEditorUtils.cs ServiceAccountKeyFor — change `if (userSignedIn)` to `if (false)` → RED (the
		// signed-in case returns env.json). 2026-11-16
		public void ServiceAccountKeyFor_Sources_PrefersCommandLineThenSignedInUserThenEnvironment(string argument,
			bool userSignedIn, string environment, string expected)
		{
			Assert.AreEqual(expected, SpreadsheetImporterEditorUtils.ServiceAccountKeyFor(argument, userSignedIn, environment));
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.SheetRange quotes a tab title and doubles its quotes, so a title such as A1 or
		// one with an apostrophe still selects the whole tab.
		// RCR: SpreadsheetImporterEditorUtils.cs SheetRange — change `title.Replace("'", "''")` to `title` → RED (the
		// apostrophe stays single). 2026-11-16
		public void SheetRange_TitleWithApostrophe_QuotesAndDoublesIt()
		{
			Assert.AreEqual("'Bob''s tab'", SpreadsheetImporterEditorUtils.SheetRange("Bob's tab"));
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.SheetRows pads the rows the Sheets API trims, so every CSV row has the header's
		// width like the CSV export.
		// RCR: SpreadsheetImporterEditorUtils.cs SheetRows — change `rows.Max(row => row.Length)` to
		// `rows.Min(row => row.Length)` → RED (ArgumentOutOfRangeException on the negative padding). 2026-11-16
		public void SheetRows_RaggedRows_PadsToTheWidestRow()
		{
			var rows = SpreadsheetImporterEditorUtils.SheetRows(JArray.Parse("[[\"Id\",\"Name\",\"Power\"],[\"1\"],[]]"));

			CollectionAssert.AreEqual(new[] { "Id", "Name", "Power" }, rows[0]);
			CollectionAssert.AreEqual(new[] { "1", "", "" }, rows[1]);
			CollectionAssert.AreEqual(new[] { "", "", "" }, rows[2]);
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.SheetRows reads an empty tab, for which the Sheets API omits "values", as no
		// rows, so the import reports the empty file instead of crashing.
		// RCR: SpreadsheetImporterEditorUtils.cs SheetRows — change `values?.Select` to `values.Select` → RED
		// (ArgumentNullException). 2026-11-16
		public void SheetRows_NoValues_ReturnsNoRows()
		{
			Assert.IsEmpty(SpreadsheetImporterEditorUtils.SheetRows(null));
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.ArgValue names the flag that is missing its value.
		// RCR: SpreadsheetImporterEditorUtils.cs ArgValue — change `index + 1 >= args.Length` to `index + 1 > args.Length`
		// → RED (IndexOutOfRangeException instead of ArgumentException). 2026-11-16
		public void ArgValue_FlagWithoutValue_ThrowsNamingTheFlag()
		{
			var exception = Assert.Throws<ArgumentException>(() =>
				SpreadsheetImporterEditorUtils.ArgValue(new[] { "Unity", "-spreadsheetReport" }, "-spreadsheetReport"));

			StringAssert.Contains("-spreadsheetReport", exception.Message);
		}

		[TestCase(Sheet + "/edit#gid=5", "5")]
		[TestCase(Sheet + "/edit?gid=7#gid=7", "7")]
		[TestCase(Sheet + "/edit?gid=9", "9")]
		[TestCase(Sheet + "/edit?usp=sharing", "0")]
		// ADMIT: SpreadsheetImporterEditorUtils.GoogleSheetCsvUrl finds the tab id after `#`, `?` or `&`, so a URL
		// copied from the browser in any current form exports the same tab.
		// RCR: SpreadsheetImporterEditorUtils.cs GoogleSheetCsvUrl — change `[#?&]gid=` to `[#]gid=` → RED
		// (the `/edit?gid=9` case exports gid=0). 2026-11-15
		public void GoogleSheetCsvUrl_BrowserUrlForms_ReturnsCsvExportOfTheSameTab(string url, string gid)
		{
			Assert.AreEqual($"{Sheet}/export?format=csv&gid={gid}", SpreadsheetImporterEditorUtils.GoogleSheetCsvUrl(url));
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.GoogleSheetCsvUrl accepts the account-scoped `/spreadsheets/u/<n>/d/` form.
		// RCR: SpreadsheetImporterEditorUtils.cs GoogleSheetCsvUrl — delete `(?:u/\d+/)?` from the id pattern → RED
		// (FormatException: not a Google Sheet URL). 2026-11-15
		public void GoogleSheetCsvUrl_AccountScopedUrl_ReturnsCsvExport()
		{
			var url = SpreadsheetImporterEditorUtils.GoogleSheetCsvUrl("https://docs.google.com/spreadsheets/u/1/d/SHEET_id-1/edit#gid=5");

			Assert.AreEqual($"{Sheet}/export?format=csv&gid=5", url);
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.GoogleSheetCsvUrl rejects a published-to-web URL instead of building an
		// export URL for the spreadsheet id "e".
		// RCR: SpreadsheetImporterEditorUtils.cs GoogleSheetCsvUrl — change `== PublishedUrlMarker` to `== null` → RED
		// (no FormatException is thrown). 2026-11-15
		public void GoogleSheetCsvUrl_PublishedToWebUrl_Throws()
		{
			Assert.Throws<System.FormatException>(() =>
				SpreadsheetImporterEditorUtils.GoogleSheetCsvUrl("https://docs.google.com/spreadsheets/d/e/2PACX-1vAbC/pubhtml"));
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.GoogleSheetCsvUrl swaps in a trimmed spreadsheet-id override and keeps
		// the tab id.
		// RCR: SpreadsheetImporterEditorUtils.cs GoogleSheetCsvUrl — change `: spreadsheetIdOverride.Trim();` to
		// `: id.Groups[1].Value;` → RED (the URL keeps SHEET_id-1). 2026-11-15
		public void GoogleSheetCsvUrl_SpreadsheetIdOverride_ReplacesOnlyTheSpreadsheetId()
		{
			var url = SpreadsheetImporterEditorUtils.GoogleSheetCsvUrl(Sheet + "/edit#gid=5", " COPY_id ");

			Assert.AreEqual("https://docs.google.com/spreadsheets/d/COPY_id/export?format=csv&gid=5", url);
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.Import maps every issue in a multi-error SpreadsheetImportException
		// to its 1-based CSV file line and joins them with newlines.
		// RCR: SpreadsheetImporterEditorUtils.cs Import — loop `i < 1` instead of `i < e.Errors.Count` → RED (only line 2). 2026-11-26
		public void Run_MultiErrorImporter_FormatsEveryRowWithExactCsvFileLine()
		{
			File.WriteAllText(_csvPath, "Name\nA\n$comment\nB\nC\n");
			_importer.When(importer => importer.Import(Arg.Any<List<Dictionary<string, string>>>()))
				.Do(_ => throw new SpreadsheetImportException(new[]
				{
					new ImportIssue(0, "first bad"),
					new ImportIssue(2, "third bad")
				}));
			var expected = $"{_csvPath}:2: first bad\n{_csvPath}:5: third bad";

			LogAssert.Expect(LogType.Error, expected);

			var report = SpreadsheetImporterEditorUtils.Run(new[] { _importer }, false, null);

			Assert.AreEqual(1, report.Failed);
			Assert.AreEqual(expected, report.Results[0].Error);
		}

		[Test]
		// ADMIT: ScriptableObjectImporter.DefaultAssetPath falls back to `Assets/` when CsvPath has no directory
		// separator and normalizes backslashes.
		// RCR: ConfigsImporter.cs DefaultAssetPath — remove `slash > 0` fallback → RED (ArgumentOutOfRangeException). 2026-11-26
		public void DefaultAssetPath_NoSlashOrBackslashCsvPath_BuildsValidAssetPath()
		{
			Assert.AreEqual("Assets/MockHeroConfigs.asset",
				ScriptableObjectImporter<MockHeroConfigs>.DefaultAssetPath("Items.csv", "MockHeroConfigs"));
			Assert.AreEqual("Assets/Data/MockHeroConfigs.asset",
				ScriptableObjectImporter<MockHeroConfigs>.DefaultAssetPath("Assets\\Data\\Items.csv", "MockHeroConfigs"));
		}

		[Test]
		// ADMIT: ConfigsImporter.ParseRows groups continuation rows into the parent row's vertical list and rejects
		// an orphaned first-row continuation.
		// RCR: ConfigsImporter.cs ParseRows — disable `CsvParser.IsContinuationRow` check → RED. 2026-11-26
		public void ConfigsImporter_ContinuationRows_GroupsLevelsAndRejectsOrphanedFirstRow()
		{
			var importer = Substitute.ForPartsOf<MockHeroImporterBase>();
			var validRows = CsvParser.ConvertCsv(
				"Id,Power,Levels.Level,Levels.Multiplier\n" +
				"HERO1,100,1,1.0\n" +
				",,2,1.5\n" +
				"HERO2,200,1,1.0\n");

			var configs = importer.ParseRows(validRows);

			Assert.AreEqual(2, configs.Count);
			Assert.AreEqual(2, configs[0].Levels.Count);
			Assert.AreEqual(2, configs[0].Levels[1].Level);
			Assert.AreEqual(1.5f, configs[0].Levels[1].Multiplier);
			Assert.AreEqual(1, configs[1].Levels.Count);

			var orphanRows = CsvParser.ConvertCsv(
				"Id,Power,Levels.Level,Levels.Multiplier\n" +
				",,1,1.0\n");
			var exception = Assert.Throws<SpreadsheetImportException>(() => importer.ParseRows(orphanRows));

			Assert.AreEqual(0, exception.Row);
			StringAssert.Contains("no parent row", exception.Message);
		}

		[Test]
		// ADMIT: ConfigsImporter.ParseRows collects parse, duplicate-key, and ValidationAttribute failures across all
		// rows in one pass instead of aborting on the first failure.
		// RCR: ConfigsImporter.cs ParseRows — rethrow inside row catch → RED (Errors.Count is 1, not 3). 2026-11-26
		public void ConfigsImporter_ParseValidationAndDuplicates_CollectsAllErrorsInOnePass()
		{
			var importer = Substitute.ForPartsOf<MockHeroImporterBase>();
			var rows = CsvParser.ConvertCsv(
				"Id,Power,Levels.Level,Levels.Multiplier\n" +
				"HERO1,999,1,1.0\n" +
				"HERO2,bad,1,1.0\n" +
				"HERO1,50,1,1.0\n");

			var exception = Assert.Throws<SpreadsheetImportException>(() => importer.ParseRows(rows));

			Assert.AreEqual(3, exception.Errors.Count);
			Assert.IsTrue(exception.Errors[0].Row == 1 && exception.Errors[0].Message.Contains("Column 'Power'"));
			Assert.IsTrue(exception.Errors[1].Row == 2 && exception.Errors[1].Message.Contains("Duplicate key 'HERO1'"));
			Assert.IsTrue(exception.Errors[2].Row == 0 && exception.Errors[2].Message.Contains("Field 'Power'"));
		}

		[Test]
		// ADMIT: SingleConfigSubListImporter.Deserialize reports missing Key/Value columns as a header error instead
		// of throwing KeyNotFoundException.
		// RCR: ConfigsImporter.cs Deserialize — disable `Key`/`Value` check → RED (KeyNotFoundException). 2026-11-26
		public void SingleConfigSubListImporter_MissingKeyValueColumns_ThrowsHeaderError()
		{
			var importer = Substitute.ForPartsOf<MockSingleImporterBase>();
			var rows = CsvParser.ConvertCsv("Wrong,Header\nTitle,Hello\n");

			var exception = Assert.Throws<SpreadsheetImportException>(() => importer.ParseSingle(rows));

			Assert.AreEqual(SpreadsheetImportException.HeaderRow, exception.Row);
			StringAssert.Contains("'Key' and 'Value'", exception.Message);
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.Validate shares an ImportContext across importers in order so
		// cross-sheet [ForeignKey] checks see upstream rows in memory without creating assets on disk.
		// RCR: ImportContext.cs FindAsset — disable `_inMemoryAssets` lookup → RED (valid HERO1 also fails). 2026-11-26
		public void Validate_CrossSheetForeignKeyAndDryRun_ValidatesInMemoryWithoutCreatingAsset()
		{
			var heroCsv = Path.Combine(Path.GetTempPath(), $"Heroes-{Guid.NewGuid():N}.csv");
			var lootCsv = Path.Combine(Path.GetTempPath(), $"Loot-{Guid.NewGuid():N}.csv");

			try
			{
				File.WriteAllText(heroCsv, "Id,Power,Levels.Level,Levels.Multiplier\nHERO1,100,1,1.0\n");
				File.WriteAllText(lootCsv, "Id,OwnerHeroId\n1,HERO1\n2,MISSING\n");

				var heroImporter = Substitute.ForPartsOf<MockHeroImporterBase>();
				var lootImporter = Substitute.ForPartsOf<MockLootImporterBase>();

				heroImporter.CsvPath.Returns(heroCsv);
				lootImporter.CsvPath.Returns(lootCsv);

				LogAssert.Expect(LogType.Error, $"{lootCsv}:3: Field 'OwnerHeroId': foreign key 'MISSING' not found in MockHeroConfigs.Id");

				var report = SpreadsheetImporterEditorUtils.Validate(new ISpreadsheetImporter[] { heroImporter, lootImporter });

				Assert.AreEqual(1, report.Failed);
				Assert.AreEqual(1, report.Results[0].Rows);
				Assert.IsTrue(string.IsNullOrEmpty(report.Results[0].Error));
				StringAssert.Contains("MISSING", report.Results[1].Error);
				Assert.IsNull(SpreadsheetImporterEditorUtils.FindAsset(typeof(MockHeroConfigs)));
			}
			finally
			{
				File.Delete(heroCsv);
				File.Delete(lootCsv);
			}
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.PreviewDiff parses into a temporary in-memory asset and reports
		// IsNewAsset and line counts without writing any asset to disk.
		// RCR: SpreadsheetImporterEditorUtils.cs PreviewDiff — force `isNew = false` → RED (IsNewAsset is false). 2026-11-26
		public void PreviewDiff_NewAsset_ComputesLineDiffWithoutCreatingAsset()
		{
			var heroCsv = Path.Combine(Path.GetTempPath(), $"Preview-{Guid.NewGuid():N}.csv");

			try
			{
				File.WriteAllText(heroCsv, "Id,Power,Levels.Level,Levels.Multiplier\nHERO1,100,1,1.0\n");

				var heroImporter = Substitute.ForPartsOf<MockHeroImporterBase>();

				heroImporter.CsvPath.Returns(heroCsv);

				var diff = SpreadsheetImporterEditorUtils.PreviewDiff(heroImporter);

				Assert.IsTrue(diff.IsNewAsset);
				Assert.IsTrue(diff.HasChanges);
				Assert.AreEqual(1, diff.Rows);
				Assert.Greater(diff.AddedLines, 0);
				Assert.IsNull(SpreadsheetImporterEditorUtils.FindAsset(typeof(MockHeroConfigs)));
			}
			finally
			{
				File.Delete(heroCsv);
			}
		}

		[Test]
		// ADMIT: SpreadsheetCsvPostprocessor.MatchAutoImportImporters suppresses auto-import in batchmode, during
		// active Pull/Run scopes, and when disabled, and matches only importer CSV paths otherwise.
		// RCR: SpreadsheetCsvPostprocessor.cs MatchAutoImportImporters — disable guard check → RED (returns importer in batchmode). 2026-11-26
		public void MatchAutoImportImporters_BatchmodeActiveRunAndToggleGuards_FiltersCorrectly()
		{
			var importer = Substitute.For<ISpreadsheetImporter>();

			importer.CsvPath.Returns("Assets/Data/Items.csv");

			var importers = new[] { importer };
			var paths = new[] { "Assets\\Data\\Items.csv", "Assets/Data/Other.asset" };

			Assert.IsEmpty(SpreadsheetCsvPostprocessor.MatchAutoImportImporters(true, false, true, paths, importers));
			Assert.IsEmpty(SpreadsheetCsvPostprocessor.MatchAutoImportImporters(false, true, true, paths, importers));
			Assert.IsEmpty(SpreadsheetCsvPostprocessor.MatchAutoImportImporters(false, false, false, paths, importers));

			var matched = SpreadsheetCsvPostprocessor.MatchAutoImportImporters(false, false, true, paths, importers);

			CollectionAssert.AreEqual(importers, matched);
		}
	}
}
