using System;
using System.Collections.Generic;
using System.IO;
using GameLovers.GameData;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameLovers.SpreadsheetImporter.Editor.Tests
{
	public class SpreadsheetImporterEditorUtilsTest
	{
		[Serializable]
		public struct MockHeroLevel
		{
			[GameLovers.GameData.Range(1, 100)]
			public int Level;
			public float Multiplier;
		}

		[Serializable]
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

		[Serializable]
		public struct SavedLootRow
		{
			public int Id;
			[ForeignKey(typeof(SavedHeroConfigs), nameof(MockHeroRow.Id))]
			public string OwnerHeroId;
		}

		public abstract class SavedHeroImporter : ConfigsImporter<MockHeroRow, SavedHeroConfigs>
		{
			public Action<SavedHeroConfigs> AfterParse;
			public Action<SavedHeroConfigs> AfterImport;

			protected override object GetRowKey(MockHeroRow config) => config.Id;

			protected override void OnImport(SavedHeroConfigs configs, List<Dictionary<string, string>> rows)
			{
				base.OnImport(configs, rows);
				AfterParse?.Invoke(configs);
			}

			protected override void OnImportComplete(SavedHeroConfigs configs) => AfterImport?.Invoke(configs);
		}

		public abstract class SavedLootImporter : ConfigsImporter<SavedLootRow, SavedLootConfigs>
		{
		}

		private const string Sheet = "https://docs.google.com/spreadsheets/d/SHEET_id-1";
		private const string HeroCsvHeader = "Id,Power,Levels.Level,Levels.Multiplier\n";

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
		// ADMIT: This sentinel keeps concrete test fixtures out of SpreadsheetImporterEditorUtils.DiscoverImporters.
		// RCR: none claimed against production. A concrete MockHeroImporterBase appeared in TypeCache. 2026-12-24
		public void ImporterDiscoveryCandidates_TestAssembly_HasNoConcreteImporters()
		{
			var types = TypeCache.GetTypesDerivedFrom<ISpreadsheetImporter>();
			var testAssembly = typeof(SpreadsheetImporterEditorUtilsTest).Assembly;
			var concreteImporters = new List<string>();

			CollectionAssert.Contains(types, typeof(MockHeroImporterBase), "TypeCache must include the known abstract importer.");
			foreach (var type in types)
			{
				if (type.Assembly == testAssembly && !type.IsAbstract && !type.IsInterface)
				{
					concreteImporters.Add(type.FullName);
				}
			}

			Assert.IsEmpty(concreteImporters, "Concrete test importers would be discovered by Import All.");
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
		// RCR: SpreadsheetImporterEditorUtils.cs Run — change `result.Rows = rows.Count;` to 0 → RED (Rows is 0). 2026-12-23
		public void Run_SuccessfulImport_ReportsTheRowCountWithoutError()
		{
			var report = SpreadsheetImporterEditorUtils.Run(new[] { _importer }, false, null);

			Assert.AreEqual(0, report.Failed);
			Assert.AreEqual(2, report.Results[0].Rows);
			Assert.IsTrue(string.IsNullOrEmpty(report.Results[0].Error));
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.Validate marks direct importers' CSV-only checks as partial.
		// RCR: SpreadsheetImporterEditorUtils.cs Run — force ValidationIsPartial to false → RED. 2026-12-23
		public void Validate_CustomImporter_ReportsCsvOnlyWithoutRunningImport()
		{
			var report = SpreadsheetImporterEditorUtils.Validate(new[] { _importer });

			Assert.AreEqual(0, report.Failed);
			Assert.AreEqual(2, report.Results[0].Rows);
			Assert.IsTrue(report.Results[0].ValidationIsPartial);
			StringAssert.Contains("\"ValidationIsPartial\":true", JsonUtility.ToJson(report));
			_importer.DidNotReceive().Import(Arg.Any<List<Dictionary<string, string>>>());
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.Validate rejects CSV-only results when full validation is required.
		// RCR: SpreadsheetImporterEditorUtils.cs Run — require a context-aware importer to enter the error branch
		// instead → RED (Failed is 0 for the CSV-only importer). 2026-12-23
		public void Validate_StrictMode_ReportsCustomImporterAsFailureWithoutRunningImport()
		{
			LogAssert.Expect(LogType.Error,
				$"{_csvPath}:1: {_importer.GetType().Name} supports CSV format checks only. " +
				"Use a spreadsheet importer base class with in-memory validation to run strict validation.");

			var report = SpreadsheetImporterEditorUtils.Validate(new[] { _importer }, requireDomainValidation: true);

			Assert.AreEqual(1, report.Failed);
			Assert.IsTrue(report.Results[0].ValidationIsPartial);
			StringAssert.StartsWith($"{_csvPath}:1:", report.Results[0].Error);
			_importer.DidNotReceive().Import(Arg.Any<List<Dictionary<string, string>>>());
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
		// ADMIT: SpreadsheetImporterEditorUtils.PreviewDiff must not replace the caller's asset with a destroyed preview.
		// RCR: SpreadsheetImporterEditorUtils.cs PreviewDiff — use the caller context directly → RED (no registered asset). 2026-12-23
		public void PreviewDiff_WithSharedContext_PreservesRegisteredAsset()
		{
			var path = Path.Combine(Path.GetTempPath(), $"PreviewContext-{Guid.NewGuid():N}.csv");
			File.WriteAllText(path, HeroCsvHeader + "NEW,100,1,1.0\n");
			var context = new ImportContext();
			var existing = ScriptableObject.CreateInstance<MockHeroConfigs>();

			try
			{
				existing.Configs = new List<MockHeroRow> { new MockHeroRow { Id = "ORIGINAL" } };
				context.RegisterAsset(typeof(MockHeroConfigs), existing);
				var importer = Substitute.ForPartsOf<MockHeroImporterBase>();
				importer.CsvPath.Returns(path);

				var diff = SpreadsheetImporterEditorUtils.PreviewDiff(importer, context);

				Assert.AreEqual(1, diff.Rows);
				Assert.AreSame(existing, context.FindAsset<MockHeroConfigs>());
				Assert.IsTrue(context.ContainsKey<MockHeroConfigs>("ORIGINAL"));
			}
			finally
			{
				File.Delete(path);
				UnityEngine.Object.DestroyImmediate(existing);
			}
		}

		[TestCase(false, false)]
		[TestCase(false, true)]
		[TestCase(true, false)]
		[TestCase(true, true)]
		// ADMIT: SpreadsheetImporterEditorUtils.Validate must resolve keys in selected CSV data regardless of order.
		// RCR: SpreadsheetImporterEditorUtils.cs StageImport — run validation immediately → RED (NEW rejected in reverse order). 2026-12-23
		public void Validate_SelectedForeignKey_UsesFreshRowsInEitherOrder(bool removeKey, bool dependentFirst)
		{
			WithAssetFolder(folder =>
			{
				var heroes = CreateHeroImporter(folder, "NEW");
				var loot = CreateLootImporter(folder, removeKey ? "OLD" : "NEW");
				var assetPath = $"{folder}/SavedHeroConfigs.asset";
				if (removeKey)
				{
					CreateSavedHeroes(assetPath, "OLD");
				}

				var importers = InImportOrder(heroes, loot, dependentFirst);
				var report = ImportWithoutLogAssertions(() => SpreadsheetImporterEditorUtils.Validate(importers));
				var lootResult = report.Results[dependentFirst ? 0 : 1];

				Assert.AreEqual(removeKey ? 1 : 0, report.Failed, lootResult.Error);
				if (removeKey)
				{
					StringAssert.Contains($"{loot.CsvPath}:2: Field 'OwnerHeroId': foreign key 'OLD'", lootResult.Error);
					Assert.AreEqual("OLD", ReloadAsset<SavedHeroConfigs>(assetPath).Configs[0].Id);
				}
				else
				{
					Assert.AreEqual(1, lootResult.Rows);
					Assert.IsFalse(File.Exists(assetPath));
				}
				Assert.IsFalse(File.Exists($"{folder}/SavedLootConfigs.asset"));
			});
		}

		[Test]
		// ADMIT: ImportContext.FindAsset must still use persisted assets for types outside the selected import.
		// RCR: ImportContext.cs FindAsset — invert selected-type check → RED (saved key is rejected). 2026-12-23
		public void Validate_UnselectedForeignKey_ReadsPersistedRows()
		{
			WithAssetFolder(folder =>
			{
				CreateSavedHeroes($"{folder}/SavedHeroConfigs.asset", "SAVED");
				var loot = CreateLootImporter(folder, "SAVED");

				var report = SpreadsheetImporterEditorUtils.Validate(new ISpreadsheetImporter[] { loot });

				Assert.AreEqual(0, report.Failed);
				Assert.AreEqual(1, report.Results[0].Rows);
				Assert.IsFalse(File.Exists($"{folder}/SavedLootConfigs.asset"));
			});
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.Validate must reject references to malformed selected targets.
		// RCR: ImportContext.cs FindAsset — invert selected-type check → RED (only one error because the stale key passes). 2026-12-23
		public void Validate_SelectedMalformedTarget_RejectsItsOldPersistedKey()
		{
			WithAssetFolder(folder =>
			{
				var heroes = CreateHeroImporter(folder, "FRESH");
				File.WriteAllText(heroes.CsvPath, HeroCsvHeader + "FRESH,invalid,1,1.0\n");
				var loot = CreateLootImporter(folder, "SAVED");
				CreateSavedHeroes($"{folder}/SavedHeroConfigs.asset", "SAVED");

				var report = ImportWithoutLogAssertions(() =>
					SpreadsheetImporterEditorUtils.Validate(new ISpreadsheetImporter[] { loot, heroes }));

				Assert.AreEqual(2, report.Failed);
				StringAssert.Contains($"{loot.CsvPath}:2: Field 'OwnerHeroId': foreign key 'SAVED'", report.Results[0].Error);
				StringAssert.Contains($"{heroes.CsvPath}:2: Column 'Power'", report.Results[1].Error);
			});
		}

		[TestCase(false)]
		[TestCase(true)]
		// ADMIT: SpreadsheetImporterEditorUtils.Run must save matching target and dependent rows in either order.
		// RCR: SpreadsheetImporterEditorUtils.cs StageImport — run validation immediately → RED (managed batch fails in reverse order). 2026-12-23
		public void Run_SelectedForeignKey_ImportsFreshRowsInEitherOrder(bool dependentFirst)
		{
			WithAssetFolder(folder =>
			{
				var heroes = CreateHeroImporter(folder, "NEW");
				var loot = CreateLootImporter(folder, "NEW");
				var heroPath = $"{folder}/SavedHeroConfigs.asset";
				CreateSavedHeroes(heroPath, "OLD");
				var guid = AssetDatabase.AssetPathToGUID(heroPath);

				var report = ImportWithoutLogAssertions(() =>
					SpreadsheetImporterEditorUtils.Run(InImportOrder(heroes, loot, dependentFirst), false, null));

				Assert.AreEqual(0, report.Failed, report.Results[dependentFirst ? 0 : 1].Error);
				Assert.AreEqual(1, report.Results[0].Rows);
				Assert.AreEqual(1, report.Results[1].Rows);
				SaveOwnedAsset(heroPath);
				SaveOwnedAsset($"{folder}/SavedLootConfigs.asset");
				Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(heroPath));
				Assert.AreEqual("NEW", ReloadAsset<SavedHeroConfigs>(heroPath).Configs[0].Id);
				Assert.AreEqual("NEW", ReloadAsset<SavedLootConfigs>($"{folder}/SavedLootConfigs.asset").Configs[0].OwnerHeroId);
			});
		}

		[TestCase(false)]
		[TestCase(true)]
		// ADMIT: ScriptableObjectImporter.Import must undo asset changes when a JSON destination cannot be written.
		// RCR: SpreadsheetImporterEditorUtils.cs Run — omit the prepared asset rollback → RED (new file remains or OLD is overwritten). 2026-12-23
		public void Run_JsonDestinationIsDirectory_RollsBackAsset(bool existing)
		{
			WithAssetFolder(folder =>
			{
				var heroes = CreateHeroImporter(folder, "NEW");
				heroes.WriteJsonPayload.Returns(true);
				var assetPath = $"{folder}/SavedHeroConfigs.asset";
				var jsonPath = Path.ChangeExtension(assetPath, ".json");
				if (existing)
				{
					CreateSavedHeroes(assetPath, "OLD");
				}
				var guid = AssetDatabase.AssetPathToGUID(assetPath);
				Directory.CreateDirectory(jsonPath);
				var marker = $"{jsonPath}/unrelated.txt";
				File.WriteAllText(marker, "keep me");

				var report = ImportWithoutLogAssertions(() =>
					SpreadsheetImporterEditorUtils.Run(new ISpreadsheetImporter[] { heroes }, false, null));

				Assert.AreEqual(1, report.Failed);
				StringAssert.Contains("SavedHeroConfigs.json", report.Results[0].Error);
				Assert.AreEqual("keep me", File.ReadAllText(marker));
				SaveOwnedAsset(assetPath);
				if (existing)
				{
					Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(assetPath));
					Assert.AreEqual("OLD", ReloadAsset<SavedHeroConfigs>(assetPath).Configs[0].Id);
				}
				else
				{
					Assert.IsFalse(File.Exists(assetPath));
					Assert.IsFalse(File.Exists(assetPath + ".meta"));
				}
			});
		}

		[Test]
		// ADMIT: PreparedSpreadsheetAsset must restore a JSON file already replaced before another sheet fails.
		// RCR: PreparedSpreadsheetAsset.cs RollBack — skip restoring published JSON → RED (payload still contains NEW). 2026-12-23
		public void Run_LaterJsonWriteFails_RestoresEarlierAssetAndJson()
		{
			WithAssetFolder(folder =>
			{
				var heroes = CreateHeroImporter(folder, "NEW");
				var loot = CreateLootImporter(folder, "NEW");
				heroes.WriteJsonPayload.Returns(true);
				loot.WriteJsonPayload.Returns(true);
				var heroPath = $"{folder}/SavedHeroConfigs.asset";
				var jsonPath = Path.ChangeExtension(heroPath, ".json");
				var previousJson = JsonUtility.ToJson(CreateSavedHeroes(heroPath, "OLD"));
				var heroGuid = AssetDatabase.AssetPathToGUID(heroPath);
				File.WriteAllText(jsonPath, previousJson);
				AssetDatabase.ImportAsset(jsonPath);
				var jsonGuid = AssetDatabase.AssetPathToGUID(jsonPath);
				Assert.IsNotEmpty(jsonGuid);
				Directory.CreateDirectory($"{folder}/SavedLootConfigs.json");

				var report = ImportWithoutLogAssertions(() =>
					SpreadsheetImporterEditorUtils.Run(new ISpreadsheetImporter[] { heroes, loot }, false, null));

				Assert.AreEqual(2, report.Failed);
				StringAssert.Contains("SavedLootConfigs.json", report.Results[1].Error);
				Assert.AreEqual(previousJson, File.ReadAllText(jsonPath));
				Assert.AreEqual(jsonGuid, AssetDatabase.AssetPathToGUID(jsonPath));
				Assert.AreEqual(heroGuid, AssetDatabase.AssetPathToGUID(heroPath));
				Assert.AreEqual("OLD", ReloadAsset<SavedHeroConfigs>(heroPath).Configs[0].Id);
				Assert.IsFalse(File.Exists($"{folder}/SavedLootConfigs.asset"));
			});
		}

		[Test]
		// ADMIT: ConfigsImporter.ParseRows validates CSV rows without treating values appended by overrides as input rows.
		// RCR: ConfigsImporter.cs ParseRows — validate the list passed to the override → RED (CSV row index out of range). 2026-12-23
		public void Run_ImportHookAddsComputedRow_PreservesHookOutput()
		{
			WithAssetFolder(folder =>
			{
				var heroes = CreateHeroImporter(folder, "NEW");
				heroes.AfterParse = configs => configs.Configs.Add(new MockHeroRow { Id = "COMPUTED", Power = 0 });

				var report = ImportWithoutLogAssertions(() => SpreadsheetImporterEditorUtils.Run(new[] { heroes }, false, null));

				Assert.AreEqual(0, report.Failed, report.Results[0].Error);
				var configs = ReloadAsset<SavedHeroConfigs>($"{folder}/SavedHeroConfigs.asset").Configs;
				Assert.AreEqual(2, configs.Count);
				Assert.AreEqual("COMPUTED", configs[1].Id);
			});
		}

		[Test]
		// ADMIT: ScriptableObjectImporter evaluates the opt-in after the completion hook can change it.
		// RCR: ConfigsImporter.cs PrepareImport — evaluate WriteJsonPayload before completion → RED (payload file missing). 2026-12-23
		public void Run_CompletionHookEnablesJson_WritesPayload()
		{
			WithAssetFolder(folder =>
			{
				var heroes = CreateHeroImporter(folder, "NEW");
				var requested = false;
				heroes.WriteJsonPayload.Returns(_ => requested);
				heroes.AfterImport = _ => requested = true;

				var report = SpreadsheetImporterEditorUtils.Run(new[] { heroes }, false, null);

				Assert.AreEqual(0, report.Failed);
				StringAssert.Contains("NEW", File.ReadAllText($"{folder}/SavedHeroConfigs.json"));
			});
		}

		[Test]
		// ADMIT: SpreadsheetImporterEditorUtils.Run reports a throwing source getter and finishes unrelated imports.
		// RCR: SpreadsheetImporterEditorUtils.cs Run — read the source outside the guarded block → RED (source exception escapes). 2026-12-23
		public void Run_CustomSourceGetterThrows_ReportsFailureAndFinishesManagedImport()
		{
			WithAssetFolder(folder =>
			{
				var heroes = CreateHeroImporter(folder, "NEW");
				_otherImporter.Source.Returns(_ => throw new InvalidOperationException("test source failure"));

				var report = ImportWithoutLogAssertions(() =>
					SpreadsheetImporterEditorUtils.Run(new ISpreadsheetImporter[] { heroes, _otherImporter }, true, null));

				Assert.AreEqual(1, report.Failed);
				Assert.IsEmpty(report.Results[0].Error ?? string.Empty);
				StringAssert.Contains("test source failure", report.Results[1].Error);
				Assert.AreEqual("NEW", ReloadAsset<SavedHeroConfigs>($"{folder}/SavedHeroConfigs.asset").Configs[0].Id);
			});
		}

		[Test]
		// ADMIT: ScriptableObjectImporter.Import must leave the saved asset and payload intact when completion fails.
		// RCR: ConfigsImporter.cs Import — omit prepared rollback → RED (saved asset contains NEW). 2026-12-23
		public void Import_CompletionHookThrows_PreservesSavedAssetAndJson()
		{
			WithAssetFolder(folder =>
			{
				var heroes = CreateHeroImporter(folder, "NEW");
				heroes.WriteJsonPayload.Returns(true);
				var assetPath = $"{folder}/SavedHeroConfigs.asset";
				var jsonPath = Path.ChangeExtension(assetPath, ".json");
				var oldAsset = CreateSavedHeroes(assetPath, "OLD");
				var previousJson = JsonUtility.ToJson(oldAsset);
				File.WriteAllText(jsonPath, previousJson);
				var guid = AssetDatabase.AssetPathToGUID(assetPath);
				heroes.AfterImport = _ => throw new InvalidOperationException("test completion failure");

				var ex = Assert.Catch<Exception>(() => heroes.Import(CsvParser.ConvertCsv(File.ReadAllText(heroes.CsvPath))));

				StringAssert.Contains("test completion failure", ex.Message);
				SaveOwnedAsset(assetPath);
				Assert.AreEqual(previousJson, File.ReadAllText(jsonPath));
				Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(assetPath));
				Assert.AreEqual("OLD", ReloadAsset<SavedHeroConfigs>(assetPath).Configs[0].Id);
			});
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

		private static void WithAssetFolder(Action<string> test)
		{
			Assert.IsNull(SpreadsheetImporterEditorUtils.FindAsset(typeof(SavedHeroConfigs)));
			Assert.IsNull(SpreadsheetImporterEditorUtils.FindAsset(typeof(SavedLootConfigs)));
			var folderName = $"SpreadsheetImporterTest-{Guid.NewGuid():N}";
			Assert.IsNotEmpty(AssetDatabase.CreateFolder("Assets", folderName));
			var folder = $"Assets/{folderName}";
			try
			{
				test(folder);
			}
			finally
			{
				AssetDatabase.DeleteAsset(folder);
			}
		}

		private static SavedHeroImporter CreateHeroImporter(string folder, string id)
		{
			var path = $"{folder}/Heroes.csv";
			File.WriteAllText(path, HeroCsvHeader + $"{id},100,1,1.0\n");
			var importer = Substitute.ForPartsOf<SavedHeroImporter>();
			importer.CsvPath.Returns(path);
			return importer;
		}

		private static SavedLootImporter CreateLootImporter(string folder, string id)
		{
			var path = $"{folder}/Loot.csv";
			File.WriteAllText(path, $"Id,OwnerHeroId\n1,{id}\n");
			var importer = Substitute.ForPartsOf<SavedLootImporter>();
			importer.CsvPath.Returns(path);
			return importer;
		}

		private static SavedHeroConfigs CreateSavedHeroes(string assetPath, string id)
		{
			var asset = ScriptableObject.CreateInstance<SavedHeroConfigs>();
			asset.Configs = new List<MockHeroRow> { new MockHeroRow { Id = id, Power = 80 } };
			AssetDatabase.CreateAsset(asset, assetPath);
			AssetDatabase.SaveAssetIfDirty(asset);
			return asset;
		}

		private static void SaveOwnedAsset(string assetPath)
		{
			var asset = AssetDatabase.LoadMainAssetAtPath(assetPath);
			if (asset != null)
			{
				AssetDatabase.SaveAssetIfDirty(asset);
			}
		}

		private static T ReloadAsset<T>(string assetPath) where T : ScriptableObject
		{
			var loaded = AssetDatabase.LoadAssetAtPath<T>(assetPath);
			if (loaded != null)
			{
				Resources.UnloadAsset(loaded);
			}
			AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
			return AssetDatabase.LoadAssetAtPath<T>(assetPath);
		}

		private static ISpreadsheetImporter[] InImportOrder(ISpreadsheetImporter heroes, ISpreadsheetImporter loot,
															  bool dependentFirst)
		{
			return dependentFirst
				? new[] { loot, heroes }
				: new[] { heroes, loot };
		}

		private static ImportReport ImportWithoutLogAssertions(Func<ImportReport> import)
		{
			var previous = LogAssert.ignoreFailingMessages;
			try
			{
				LogAssert.ignoreFailingMessages = true;
				return import();
			}
			finally
			{
				LogAssert.ignoreFailingMessages = previous;
			}
		}
	}
}
