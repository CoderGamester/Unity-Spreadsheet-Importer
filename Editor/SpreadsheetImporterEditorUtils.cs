using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>Summary of changes an import would apply to its target asset, computed without saving.</summary>
	public readonly struct ImportDiff
	{
		/// <summary>Type name of the previewed importer.</summary>
		public string Importer { get; }

		/// <summary>Project-relative CSV path read during the preview.</summary>
		public string CsvPath { get; }

		/// <summary>True when no target asset exists in the project yet.</summary>
		public bool IsNewAsset { get; }

		/// <summary>True when the serialized asset content would change.</summary>
		public bool HasChanges { get; }

		/// <summary>Number of data rows parsed.</summary>
		public int Rows { get; }

		/// <summary>Approximate count of added JSON lines compared against the existing asset.</summary>
		public int AddedLines { get; }

		/// <summary>Approximate count of removed JSON lines compared against the existing asset.</summary>
		public int RemovedLines { get; }

		/// <summary>Human-readable one-line diff summary.</summary>
		public string Summary { get; }

		public ImportDiff(string importer, string csvPath, bool isNewAsset, bool hasChanges, int rows,
						  int addedLines, int removedLines, string summary)
		{
			Importer = importer;
			CsvPath = csvPath;
			IsNewAsset = isNewAsset;
			HasChanges = hasChanges;
			Rows = rows;
			AddedLines = addedLines;
			RemovedLines = removedLines;
			Summary = summary;
		}
	}

	/// <summary>
	/// Discovers the project's importers and runs their pull, validate, preview, and import steps, in the Editor or headless.
	/// </summary>
	public static class SpreadsheetImporterEditorUtils
	{
		private const string MenuRoot = "Tools/GameLovers/Spreadsheet Importer/";
		private const string PublishedUrlMarker = "e";
		private const int DownloadTimeoutSeconds = 30;
		private const string ProgressTitle = "Spreadsheet Importer";
		private const string ImportersArg = "-spreadsheetImporters";
		private const string PullArg = "-spreadsheetPull";
		private const string ValidateOnlyArg = "-spreadsheetValidateOnly";
		private const string SpreadsheetIdArg = "-spreadsheetId";
		private const string ReportArg = "-spreadsheetReport";
		private const string ServiceAccountKeyArg = "-spreadsheetServiceAccountKey";
		private const string ServiceAccountKeyVariable = "GOOGLE_APPLICATION_CREDENTIALS";
		private const string SheetsApi = "https://sheets.googleapis.com/v4/spreadsheets";

		/// <summary>Key of the Google error code in the Data of a <see cref="PostToken"/> exception.</summary>
		internal const string GoogleErrorKey = "GoogleError";

		private static int _activeRunDepth;

		/// <summary>
		/// True while a pull, import, or validation pass is active so postprocessors skip self-triggers.
		/// </summary>
		internal static bool IsPullOrRunActive => _activeRunDepth > 0;

		/// <summary>
		/// Imports every CSV file into its target and throws when any importer fails, so a batchmode
		/// <c>-executeMethod</c> run exits with a non-zero code.
		/// </summary>
		[MenuItem(MenuRoot + "Import All", priority = 100)]
		public static void ImportAll()
		{
			ImportAll(false, null);
		}

		/// <summary>Refreshes every CSV file that has an upstream source, then imports all of them.</summary>
		[MenuItem(MenuRoot + "Pull And Import All", priority = 101)]
		public static void PullAndImportAll()
		{
			ImportAll(true, null);
		}

		/// <summary>Validates every CSV file in memory without modifying any project assets.</summary>
		[MenuItem(MenuRoot + "Validate All", priority = 102)]
		public static void ValidateAll()
		{
			ThrowIfFailed(Validate(DiscoverImporters()));
		}

		/// <summary>
		/// Runs every importer in order, optionally pulling each upstream first, logs one <c>path:line</c>
		/// error per failing importer and throws once all of them have run.
		/// </summary>
		public static void ImportAll(bool pull, string spreadsheetIdOverride)
		{
			ThrowIfFailed(RunAndSave(DiscoverImporters(), pull, spreadsheetIdOverride));
		}

		/// <summary>
		/// Headless entry point for <c>-executeMethod</c>. Reads <c>-spreadsheetImporters A,B</c>,
		/// <c>-spreadsheetPull</c>, <c>-spreadsheetValidateOnly</c>, <c>-spreadsheetId &lt;id&gt;</c>, and
		/// <c>-spreadsheetReport &lt;path&gt;</c> from the command line, writes the JSON report when asked, and throws
		/// when any importer fails so the process exits non-zero.
		/// </summary>
		public static void RunFromCommandLine()
		{
			var args = Environment.GetCommandLineArgs();
			var reportPath = ArgValue(args, ReportArg);

			if (reportPath != null && File.Exists(reportPath))
			{
				File.Delete(reportPath);
			}

			var importers = SelectImporters(DiscoverImporters(), ArgValue(args, ImportersArg));
			var validateOnly = Array.IndexOf(args, ValidateOnlyArg) >= 0;
			var report = validateOnly
							 ? Validate(importers)
							 : RunAndSave(importers, Array.IndexOf(args, PullArg) >= 0, ArgValue(args, SpreadsheetIdArg));

			if (reportPath != null)
			{
				var directory = Path.GetDirectoryName(reportPath);

				if (!string.IsNullOrEmpty(directory))
				{
					Directory.CreateDirectory(directory);
				}

				File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
			}

			ThrowIfFailed(report);
		}

		/// <summary>
		/// Runs the given importers in order, optionally pulling each upstream first, and returns one result per
		/// importer. Logs each failure as <c>path:line: message</c> and never throws; it does not save assets.
		/// </summary>
		public static ImportReport Run(IReadOnlyList<ISpreadsheetImporter> importers, bool pull, string spreadsheetIdOverride)
		{
			var report = new ImportReport();
			var context = new ImportContext();

			_activeRunDepth++;

			try
			{
				using var cache = pull ? new PullCache() : null;

				for (var i = 0; i < importers.Count; i++)
				{
					var importer = importers[i];
					var result = new ImportResult
					{
						Importer = importer.GetType().Name,
						CsvPath = importer.CsvPath,
						Source = importer.Source
					};

					ShowProgress($"Importing {result.Importer}", (float)i / importers.Count);

					try
					{
						if (pull && !string.IsNullOrWhiteSpace(importer.Source))
						{
							Pull(importer, spreadsheetIdOverride, cache);
							result.Pulled = true;
						}

						result.Rows = Import(importer, context);
						Debug.Log($"Imported {result.Rows} rows from {importer.CsvPath} with {result.Importer}");
					}
					catch (Exception e)
					{
						result.Error = e.Message;
						report.Failed++;
						Debug.LogFormat(LogType.Error, LogOption.NoStacktrace, null, "{0}", e.Message);
					}

					report.Results.Add(result);
				}
			}
			finally
			{
				_activeRunDepth--;
				ClearProgress();
			}

			return report;
		}

		/// <summary>
		/// Dry-run validates the given importers in order without modifying any project assets or JSON payloads,
		/// propagating parsed in-memory assets through a shared <see cref="ImportContext"/> for cross-sheet checks.
		/// </summary>
		public static ImportReport Validate(IReadOnlyList<ISpreadsheetImporter> importers)
		{
			var report = new ImportReport();
			var context = new ImportContext();
			var temporaryAssets = new List<ScriptableObject>();

			_activeRunDepth++;

			try
			{
				for (var i = 0; i < importers.Count; i++)
				{
					var importer = importers[i];
					var result = new ImportResult
					{
						Importer = importer.GetType().Name,
						CsvPath = importer.CsvPath,
						Source = importer.Source
					};

					ShowProgress($"Validating {result.Importer}", (float)i / importers.Count);

					try
					{
						result.Rows = ValidateImporter(importer, context, temporaryAssets);
						Debug.Log($"Validated {result.Rows} rows from {importer.CsvPath} with {result.Importer}");
					}
					catch (Exception e)
					{
						result.Error = e.Message;
						report.Failed++;
						Debug.LogFormat(LogType.Error, LogOption.NoStacktrace, null, "{0}", e.Message);
					}

					report.Results.Add(result);
				}
			}
			finally
			{
				for (var i = 0; i < temporaryAssets.Count; i++)
				{
					UnityEngine.Object.DestroyImmediate(temporaryAssets[i]);
				}

				_activeRunDepth--;
				ClearProgress();
			}

			return report;
		}

		/// <summary>
		/// Computes a diff summary for <paramref name="importer"/> by parsing into a temporary in-memory asset and
		/// comparing its JSON representation against the existing asset without saving.
		/// </summary>
		public static ImportDiff PreviewDiff(ISpreadsheetImporter importer, ImportContext context = null)
		{
			if (importer is not IContextAwareImporter contextAware || importer is not IScriptableObjectImporter assetImporter)
			{
				throw new InvalidOperationException($"{importer.GetType().Name} does not support ScriptableObject diff preview");
			}

			var activeContext = context ?? new ImportContext();
			var existing = FindAsset(assetImporter.ScriptableObjectType) as ScriptableObject;
			var beforeJson = existing == null ? string.Empty : JsonUtility.ToJson(existing, true);
			var path = importer.CsvPath;
			var lines = new List<int>();
			var rows = ReadCsvRows(path, lines);
			ScriptableObject candidate = null;

			try
			{
				candidate = InvokeWithLineMapping(path, lines, () => contextAware.ImportToMemory(rows, activeContext));

				var afterJson = JsonUtility.ToJson(candidate, true);
				var isNew = existing == null;
				var hasChanges = isNew || !string.Equals(beforeJson, afterJson, StringComparison.Ordinal);
				var (added, removed) = CountLineDiff(beforeJson, afterJson);
				var summary = isNew
								  ? $"New asset ({rows.Count} rows, +{added} lines)"
								  : hasChanges
										? $"{rows.Count} rows (+{added} / -{removed} lines)"
										: $"No changes ({rows.Count} rows)";

				return new ImportDiff(importer.GetType().Name, path, isNew, hasChanges, rows.Count, added, removed, summary);
			}
			finally
			{
				if (candidate != null)
				{
					UnityEngine.Object.DestroyImmediate(candidate);
				}
			}
		}

		/// <summary>
		/// Generates a starter CSV matching <paramref name="importer"/>'s config schema, or null when unsupported.
		/// </summary>
		public static string GenerateTemplateCsv(ISpreadsheetImporter importer, bool includeTypeHints = true)
		{
			return importer is IContextAwareImporter contextAware ? contextAware.GenerateTemplateCsv(includeTypeHints) : null;
		}

		/// <summary>
		/// Writes a starter template CSV to <paramref name="importer"/>'s <c>CsvPath</c> and imports the asset.
		/// Returns false when the file already exists and <paramref name="overwrite"/> is false.
		/// </summary>
		public static bool TryWriteTemplateCsv(ISpreadsheetImporter importer, bool overwrite = false, bool includeTypeHints = true)
		{
			if (importer == null || string.IsNullOrWhiteSpace(importer.CsvPath))
			{
				return false;
			}

			if (!overwrite && File.Exists(importer.CsvPath))
			{
				return false;
			}

			var csv = GenerateTemplateCsv(importer, includeTypeHints);

			if (string.IsNullOrEmpty(csv))
			{
				return false;
			}

			var directory = Path.GetDirectoryName(importer.CsvPath);

			if (!string.IsNullOrEmpty(directory))
			{
				Directory.CreateDirectory(directory);
			}

			File.WriteAllText(importer.CsvPath, csv);
			AssetDatabase.ImportAsset(importer.CsvPath);

			return true;
		}

		/// <summary>
		/// Creates one instance of every concrete importer, sorted by import order and then type name.
		/// </summary>
		public static List<ISpreadsheetImporter> DiscoverImporters()
		{
			var importers = new List<ISpreadsheetImporter>();

			foreach (var type in TypeCache.GetTypesDerivedFrom<ISpreadsheetImporter>())
			{
				if (!type.IsAbstract && !type.IsInterface)
				{
					importers.Add((ISpreadsheetImporter)Activator.CreateInstance(type));
				}
			}

			importers.Sort((left, right) =>
			{
				var order = ImportOrder(left).CompareTo(ImportOrder(right));

				return order != 0 ? order : string.Compare(left.GetType().Name, right.GetType().Name, StringComparison.Ordinal);
			});

			return importers;
		}

		/// <summary>
		/// Overwrites the importer's CSV file with the current content of its upstream source. A non-empty
		/// <paramref name="spreadsheetIdOverride"/> replaces the spreadsheet id of a Google Sheet source.
		/// </summary>
		public static void Pull(ISpreadsheetImporter importer, string spreadsheetIdOverride = null)
		{
			_activeRunDepth++;

			try
			{
				Pull(importer, spreadsheetIdOverride, null);
			}
			finally
			{
				_activeRunDepth--;
			}
		}

		/// <summary>
		/// Reads the importer's CSV file, runs the importer on it and returns the number of data rows, throwing a
		/// <see cref="SpreadsheetImportException"/> whose lines start with <c>path:line</c> when the file or any row
		/// cannot be imported.
		/// </summary>
		public static int Import(ISpreadsheetImporter importer)
		{
			return Import(importer, null);
		}

		/// <summary>
		/// Turns any Google Sheet URL copied from the browser into the CSV export URL of the same tab. A
		/// non-empty <paramref name="spreadsheetIdOverride"/> replaces the spreadsheet id.
		/// </summary>
		public static string GoogleSheetCsvUrl(string sheetUrl, string spreadsheetIdOverride = null)
		{
			var id = Regex.Match(sheetUrl, @"/spreadsheets/(?:u/\d+/)?d/([A-Za-z0-9_-]+)");
			var gid = Regex.Match(sheetUrl, @"[#?&]gid=(\d+)");

			if (!id.Success)
			{
				throw new FormatException($"'{sheetUrl}' is not a Google Sheet URL: no /spreadsheets/d/<id> part");
			}

			if (id.Groups[1].Value == PublishedUrlMarker)
			{
				throw new FormatException($"'{sheetUrl}' is a published-to-web URL: use the URL of the sheet's edit page instead");
			}

			var spreadsheetId = string.IsNullOrWhiteSpace(spreadsheetIdOverride) ? id.Groups[1].Value : spreadsheetIdOverride.Trim();

			return $"https://docs.google.com/spreadsheets/d/{spreadsheetId}/export?format=csv&gid={(gid.Success ? gid.Groups[1].Value : "0")}";
		}

		/// <summary>
		/// Returns the project's asset of exactly the given <paramref name="type"/>, or null when it has none. A
		/// type name shared with another namespace does not match.
		/// </summary>
		public static UnityEngine.Object FindAsset(Type type)
		{
			foreach (var guid in AssetDatabase.FindAssets($"t:{type.Name}"))
			{
				var asset = AssetDatabase.LoadAssetAtPath(AssetDatabase.GUIDToAssetPath(guid), type);

				if (asset != null)
				{
					return asset;
				}
			}

			return null;
		}

		/// <summary>
		/// Picks the importers named in a comma-separated list of type names, keeping import order. Returns all of
		/// them when <paramref name="names"/> is null and throws when a name matches no importer.
		/// </summary>
		internal static List<ISpreadsheetImporter> SelectImporters(IReadOnlyList<ISpreadsheetImporter> importers, string names)
		{
			if (names == null)
			{
				return new List<ISpreadsheetImporter>(importers);
			}

			var requested = new HashSet<string>(StringComparer.Ordinal);

			foreach (var name in names.Split(','))
			{
				if (name.Trim().Length > 0)
				{
					requested.Add(name.Trim());
				}
			}

			var selected = importers.Where(importer => requested.Remove(importer.GetType().Name)).ToList();

			if (requested.Count > 0)
			{
				var available = string.Join(", ", importers.Select(importer => importer.GetType().Name));

				throw new ArgumentException($"No importer named {string.Join(", ", requested)}; available: {available}");
			}

			return selected;
		}

		/// <summary>Returns the argument after <paramref name="name"/>, or null when the flag is absent.</summary>
		internal static string ArgValue(string[] args, string name)
		{
			var index = Array.IndexOf(args, name);

			if (index < 0)
			{
				return null;
			}

			if (index + 1 >= args.Length)
			{
				throw new ArgumentException($"{name} needs a value");
			}

			return args[index + 1];
		}

		/// <summary>
		/// The service-account key a pull signs in with: the command-line key, else none when the user is signed in,
		/// else <c>GOOGLE_APPLICATION_CREDENTIALS</c>. Null means the signed-in user or an anonymous download.
		/// </summary>
		internal static string ServiceAccountKeyFor(string argument, bool userSignedIn, string environment)
		{
			if (!string.IsNullOrWhiteSpace(argument))
			{
				return argument.Trim();
			}

			if (userSignedIn)
			{
				return null;
			}

			return string.IsNullOrWhiteSpace(environment) ? null : environment.Trim();
		}

		/// <summary>The A1 range that selects a whole tab, with the title always quoted and quotes doubled.</summary>
		internal static string SheetRange(string title)
		{
			return $"'{title.Replace("'", "''")}'";
		}

		/// <summary>Sheets API cell rows as CSV rows, padded to the widest row because the API drops trailing blanks.</summary>
		internal static List<string[]> SheetRows(JArray values)
		{
			var rows = values?.Select(row => row.Select(cell => cell.ToString()).ToArray()).ToList() ?? new List<string[]>();
			var width = rows.Count == 0 ? 0 : rows.Max(row => row.Length);

			return rows.Select(row => row.Concat(Enumerable.Repeat(string.Empty, width - row.Length)).ToArray()).ToList();
		}

		/// <summary>Sends a form to Google's token endpoint and returns the JSON reply, or throws with Google's error.</summary>
		internal static JObject PostToken(IDictionary<string, string> fields, string info, string tokenUri = GoogleServiceAccount.DefaultTokenUri)
		{
			var form = new WWWForm();

			foreach (var field in fields)
			{
				form.AddField(field.Key, field.Value);
			}

			using var request = UnityWebRequest.Post(tokenUri, form);

			Send(request, info);

			var body = request.downloadHandler?.text ?? string.Empty;

			if (request.result != UnityWebRequest.Result.Success)
			{
				var error = GoogleError(body);
				var exception = new IOException($"Google refused the sign-in ({request.responseCode}): {error.Message ?? request.error}");

				exception.Data[GoogleErrorKey] = error.Code;

				throw exception;
			}

			return JObject.Parse(body);
		}

		private sealed class PullCache : IDisposable
		{
			public readonly Dictionary<string, (string Token, string NoAccess)> Tokens =
				new Dictionary<string, (string Token, string NoAccess)>(StringComparer.Ordinal);
			public readonly Dictionary<string, List<(string SheetId, string Title)>> TabsBySpreadsheet =
				new Dictionary<string, List<(string SheetId, string Title)>>(StringComparer.Ordinal);
			public readonly Dictionary<string, XlsxReader.Workbook> Workbooks =
				new Dictionary<string, XlsxReader.Workbook>(StringComparer.Ordinal);

			public void Dispose()
			{
				foreach (var workbook in Workbooks.Values)
				{
					workbook.Dispose();
				}

				Workbooks.Clear();
			}
		}

		private static int Import(ISpreadsheetImporter importer, ImportContext context)
		{
			var path = importer.CsvPath;
			var lines = new List<int>();
			var rows = ReadCsvRows(path, lines);

			InvokeWithLineMapping(path, lines, () =>
			{
				if (importer is IContextAwareImporter contextAware)
				{
					contextAware.ImportWithContext(rows, context);
				}
				else
				{
					importer.Import(rows);
				}

				return 0;
			});

			return rows.Count;
		}

		private static int ValidateImporter(ISpreadsheetImporter importer, ImportContext context, List<ScriptableObject> temporaryAssets)
		{
			var path = importer.CsvPath;
			var lines = new List<int>();
			var rows = ReadCsvRows(path, lines);

			if (importer is IContextAwareImporter contextAware)
			{
				var candidate = InvokeWithLineMapping(path, lines, () => contextAware.ImportToMemory(rows, context));

				if (candidate != null)
				{
					temporaryAssets.Add(candidate);
				}
			}

			return rows.Count;
		}

		private static List<Dictionary<string, string>> ReadCsvRows(string path, List<int> lines)
		{
			try
			{
				var rows = CsvParser.ConvertCsv(File.ReadAllText(path), lines);

				if (rows.Count == 0)
				{
					throw new SpreadsheetImportException(SpreadsheetImportException.HeaderRow,
						"no data rows: the file needs a header line and at least one row");
				}

				return rows;
			}
			catch (SpreadsheetImportException e)
			{
				throw FormatLineMappedException(path, lines, e);
			}
			catch (Exception e)
			{
				throw new SpreadsheetImportException(SpreadsheetImportException.HeaderRow, $"{path}: {e.Message}", e);
			}
		}

		private static T InvokeWithLineMapping<T>(string path, List<int> lines, Func<T> action)
		{
			try
			{
				return action();
			}
			catch (SpreadsheetImportException e)
			{
				throw FormatLineMappedException(path, lines, e);
			}
			catch (Exception e)
			{
				throw new SpreadsheetImportException(SpreadsheetImportException.HeaderRow, $"{path}: {e.Message}", e);
			}
		}

		private static SpreadsheetImportException FormatLineMappedException(string path, List<int> lines, SpreadsheetImportException e)
		{
			var formatted = new List<ImportIssue>(e.Errors.Count);

			for (var i = 0; i < e.Errors.Count; i++)
			{
				var issue = e.Errors[i];
				var line = issue.Row >= 0 && issue.Row < lines.Count ? lines[issue.Row] : 1;

				formatted.Add(new ImportIssue(issue.Row, $"{path}:{line}: {issue.Message}"));
			}

			return new SpreadsheetImportException(formatted);
		}

		private static (int Added, int Removed) CountLineDiff(string before, string after)
		{
			var beforeLines = string.IsNullOrEmpty(before) ? Array.Empty<string>() : before.Split('\n');
			var afterLines = string.IsNullOrEmpty(after) ? Array.Empty<string>() : after.Split('\n');
			var counts = new Dictionary<string, int>(StringComparer.Ordinal);

			foreach (var line in beforeLines)
			{
				counts[line] = counts.TryGetValue(line, out var c) ? c + 1 : 1;
			}

			var added = 0;

			foreach (var line in afterLines)
			{
				if (counts.TryGetValue(line, out var c) && c > 0)
				{
					counts[line] = c - 1;
				}
				else
				{
					added++;
				}
			}

			var removed = 0;

			foreach (var remaining in counts.Values)
			{
				removed += remaining;
			}

			return (added, removed);
		}

		private static void Pull(ISpreadsheetImporter importer, string spreadsheetIdOverride, PullCache cache)
		{
			var source = importer.Source;

			if (string.IsNullOrWhiteSpace(source))
			{
				throw new InvalidOperationException($"{importer.GetType().Name} has no upstream source to pull {importer.CsvPath} from");
			}

			var csv = source.StartsWith("http", StringComparison.OrdinalIgnoreCase)
						  ? DownloadGoogleSheet(source, spreadsheetIdOverride, cache)
						  : ReadWorkbookAsCsv(source, cache);
			var directory = Path.GetDirectoryName(importer.CsvPath);

			if (!string.IsNullOrEmpty(directory))
			{
				Directory.CreateDirectory(directory);
			}

			File.WriteAllText(importer.CsvPath, csv);
			AssetDatabase.ImportAsset(importer.CsvPath);
		}

		private static bool IsInsideProject(string path)
		{
			var project = Path.GetFullPath(Directory.GetCurrentDirectory()).TrimEnd(Path.DirectorySeparatorChar) +
						  Path.DirectorySeparatorChar;

			return Path.GetFullPath(path).StartsWith(project, StringComparison.Ordinal);
		}

		private static string ReadServiceAccountKey(string path)
		{
			if (!File.Exists(path))
			{
				throw new FileNotFoundException($"Service-account key not found: {path}");
			}

			if (IsInsideProject(path))
			{
				Debug.LogWarning($"The service-account key {path} is inside the project. Keep it outside so it cannot be committed.");
			}

			return File.ReadAllText(path);
		}

		private static string ServiceAccountToken(string keyJson)
		{
			var reply = PostToken(new Dictionary<string, string>
			{
				["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
				["assertion"] = GoogleServiceAccount.CreateAssertion(keyJson, DateTime.UtcNow)
			}, "Signing in with the service-account key", GoogleServiceAccount.TokenUri(keyJson));

			return reply.Value<string>("access_token") ?? throw new IOException("Google's sign-in reply has no access token");
		}

		private static (string Code, string Message) GoogleError(string body)
		{
			try
			{
				var reply = JObject.Parse(body);

				if (reply["error"] is JObject apiError)
				{
					return (apiError.Value<string>("status"), apiError.Value<string>("message"));
				}

				var code = reply.Value<string>("error");

				return (code, $"{code}: {reply.Value<string>("error_description")}");
			}
			catch (JsonException)
			{
				return (null, null);
			}
		}

		private static string DownloadGoogleSheet(string sheetUrl, string spreadsheetIdOverride, PullCache cache)
		{
			var csvUrl = GoogleSheetCsvUrl(sheetUrl, spreadsheetIdOverride);
			var keyPath = ServiceAccountKeyFor(ArgValue(Environment.GetCommandLineArgs(), ServiceAccountKeyArg), GoogleSignIn.SignedIn,
				Environment.GetEnvironmentVariable(ServiceAccountKeyVariable));

			if (keyPath != null)
			{
				var authKey = "sa:" + keyPath;

				if (cache == null || !cache.Tokens.TryGetValue(authKey, out var auth))
				{
					var keyJson = ReadServiceAccountKey(keyPath);
					var account = GoogleServiceAccount.ClientEmail(keyJson);

					auth = (ServiceAccountToken(keyJson),
						$"the service account {account} cannot read this sheet; share the sheet with that address");

					if (cache != null)
					{
						cache.Tokens[authKey] = auth;
					}
				}

				return ReadSheet(csvUrl, auth.Token, auth.NoAccess, cache);
			}

			if (GoogleSignIn.SignedIn)
			{
				const string userAuthKey = "user";

				if (cache == null || !cache.Tokens.TryGetValue(userAuthKey, out var auth))
				{
					auth = (GoogleSignIn.AccessToken(),
						$"your Google account {GoogleSignIn.Account} cannot open this sheet; ask its owner to share it with you");

					if (cache != null)
					{
						cache.Tokens[userAuthKey] = auth;
					}
				}

				return ReadSheet(csvUrl, auth.Token, auth.NoAccess, cache);
			}

			return DownloadCsv(csvUrl);
		}

		private static string ReadSheet(string csvUrl, string token, string noAccess, PullCache cache)
		{
			var ids = Regex.Match(csvUrl, @"/d/([^/]+)/export\?format=csv&gid=(\d+)");
			var spreadsheetId = ids.Groups[1].Value;
			var spreadsheet = $"{SheetsApi}/{spreadsheetId}";

			if (cache == null || !cache.TabsBySpreadsheet.TryGetValue(spreadsheetId, out var tabs))
			{
				var sheets = GetSheetsJson($"{spreadsheet}?fields=sheets.properties(sheetId%2Ctitle)", token, noAccess)["sheets"] as JArray;

				tabs = sheets?.Select(tab => (tab["properties"].Value<string>("sheetId"), tab["properties"].Value<string>("title"))).ToList()
					   ?? new List<(string SheetId, string Title)>();

				if (cache != null)
				{
					cache.TabsBySpreadsheet[spreadsheetId] = tabs;
				}
			}

			var gid = ids.Groups[2].Value;
			var tab = tabs.FirstOrDefault(p => p.SheetId == gid);

			if (tab.Title == null && gid == "0" && tabs.Count > 0)
			{
				tab = tabs[0];
			}

			if (tab.Title == null)
			{
				throw new IOException($"The spreadsheet has no tab with gid={gid}; it has: " +
									  string.Join(", ", tabs.Select(p => $"{p.Title} (gid={p.SheetId})")));
			}

			var range = Uri.EscapeDataString(SheetRange(tab.Title));
			var values = GetSheetsJson($"{spreadsheet}/values/{range}?valueRenderOption=FORMATTED_VALUE", token, noAccess);

			return CsvParser.ToCsv(SheetRows(values["values"] as JArray));
		}

		private static JObject GetSheetsJson(string url, string token, string noAccess)
		{
			using var request = UnityWebRequest.Get(url);

			request.SetRequestHeader("Authorization", $"Bearer {token}");
			Send(request, "Reading the Google Sheet");

			if (request.result == UnityWebRequest.Result.Success)
			{
				return JObject.Parse(request.downloadHandler.text);
			}

			var detail = GoogleError(request.downloadHandler?.text ?? string.Empty).Message ?? request.error;

			throw new IOException(request.responseCode is 403 or 404
									  ? $"Google Sheets ({request.responseCode}): {noAccess} ({detail})"
									  : $"Google Sheets ({request.responseCode}): {detail}");
		}

		private static ImportReport RunAndSave(IReadOnlyList<ISpreadsheetImporter> importers, bool pull, string spreadsheetIdOverride)
		{
			var report = Run(importers, pull, spreadsheetIdOverride);

			AssetDatabase.SaveAssets();
			AssetDatabase.Refresh();

			return report;
		}

		private static void ThrowIfFailed(ImportReport report)
		{
			if (report.Failed > 0)
			{
				throw new InvalidOperationException(
					$"Data import failed: {report.Failed} of {report.Results.Count} importers reported errors");
			}
		}

		private static int ImportOrder(ISpreadsheetImporter importer)
		{
			return importer.GetType().GetCustomAttribute<ImportOrderAttribute>()?.ImportOrder ?? int.MaxValue;
		}

		private static void ShowProgress(string info, float progress)
		{
			if (!Application.isBatchMode)
			{
				EditorUtility.DisplayProgressBar(ProgressTitle, info, progress);
			}
		}

		private static void ClearProgress()
		{
			if (!Application.isBatchMode)
			{
				EditorUtility.ClearProgressBar();
			}
		}

		private static void Send(UnityWebRequest request, string info)
		{
			request.timeout = DownloadTimeoutSeconds;

			var operation = request.SendWebRequest();

			try
			{
				while (!operation.isDone)
				{
					if (!Application.isBatchMode &&
						EditorUtility.DisplayCancelableProgressBar(ProgressTitle, info, request.downloadProgress))
					{
						request.Abort();

						throw new OperationCanceledException($"Cancelled: {info}");
					}

					Thread.Sleep(10);
				}
			}
			finally
			{
				ClearProgress();
			}
		}

		private static string DownloadCsv(string url)
		{
			using var request = UnityWebRequest.Get(url);

			Send(request, $"Downloading {url}");

			if (request.result != UnityWebRequest.Result.Success)
			{
				throw new IOException($"Download failed for {url}: {request.error}");
			}

			var text = request.downloadHandler.text;
			var contentType = request.GetResponseHeader("Content-Type") ?? string.Empty;

			if (contentType.Contains("text/html") || text.TrimStart().StartsWith("<"))
			{
				throw new IOException($"{url} returned a web page instead of CSV: the sheet is private. Sign in with Google in " +
									  "the Spreadsheet Importer window, or share the sheet as 'Anyone with the link'");
			}

			text = text.Replace("\r\n", "\n");

			return text.EndsWith("\n") ? text : text + "\n";
		}

		private static string ReadWorkbookAsCsv(string source, PullCache cache)
		{
			var separator = source.LastIndexOf('#');
			var path = separator < 0 ? source : source.Substring(0, separator);
			var sheetName = separator < 0 ? null : source.Substring(separator + 1);

			if (cache == null)
			{
				return CsvParser.ToCsv(XlsxReader.ReadSheet(path, sheetName));
			}

			var key = Path.GetFullPath(path);

			if (!cache.Workbooks.TryGetValue(key, out var workbook))
			{
				workbook = XlsxReader.OpenWorkbook(path);
				cache.Workbooks[key] = workbook;
			}

			return CsvParser.ToCsv(workbook.ReadSheet(sheetName));
		}
	}
}
