using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>
	/// Opt-in postprocessor that queues matching importers when a CSV file is saved in the Editor and runs them
	/// once via <see cref="EditorApplication.delayCall"/> in import order. Suppressed during batchmode and active pulls.
	/// </summary>
	internal sealed class SpreadsheetCsvPostprocessor : AssetPostprocessor
	{
		private static readonly HashSet<string> _pendingCsvPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private static bool _flushScheduled;

		/// <summary>
		/// Filters imported asset paths against registered importers, returning only matched importers when
		/// interactive auto-import is enabled and no pull or import run is already active.
		/// </summary>
		internal static List<ISpreadsheetImporter> MatchAutoImportImporters(bool isBatchMode, bool isPullOrRunActive,
																			bool autoImportEnabled,
																			IEnumerable<string> importedPaths,
																			IReadOnlyList<ISpreadsheetImporter> importers)
		{
			var matched = new List<ISpreadsheetImporter>();

			if (isBatchMode || isPullOrRunActive || !autoImportEnabled || importedPaths == null || importers == null)
			{
				return matched;
			}

			var csvPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			foreach (var path in importedPaths)
			{
				if (!string.IsNullOrEmpty(path) && path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
				{
					csvPaths.Add(NormalizePath(path));
				}
			}

			if (csvPaths.Count == 0)
			{
				return matched;
			}

			for (var i = 0; i < importers.Count; i++)
			{
				var importer = importers[i];

				if (!string.IsNullOrWhiteSpace(importer.CsvPath) && csvPaths.Contains(NormalizePath(importer.CsvPath)))
				{
					matched.Add(importer);
				}
			}

			return matched;
		}

		private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets,
												   string[] movedAssets, string[] movedFromAssetPaths)
		{
			if (Application.isBatchMode ||
				SpreadsheetImporterEditorUtils.IsPullOrRunActive ||
				!SpreadsheetImporterSettings.instance.EffectiveAutoImportEnabled)
			{
				return;
			}

			var queuedAny = false;

			foreach (var path in importedAssets)
			{
				if (!string.IsNullOrEmpty(path) && path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
				{
					queuedAny |= _pendingCsvPaths.Add(NormalizePath(path));
				}
			}

			if (queuedAny && !_flushScheduled)
			{
				_flushScheduled = true;
				EditorApplication.delayCall += FlushPending;
			}
		}

		private static void FlushPending()
		{
			_flushScheduled = false;

			if (_pendingCsvPaths.Count == 0)
			{
				return;
			}

			var paths = new List<string>(_pendingCsvPaths);

			_pendingCsvPaths.Clear();

			var matched = MatchAutoImportImporters(
				Application.isBatchMode,
				SpreadsheetImporterEditorUtils.IsPullOrRunActive,
				SpreadsheetImporterSettings.instance.EffectiveAutoImportEnabled,
				paths,
				SpreadsheetImporterEditorUtils.DiscoverImporters());

			if (matched.Count == 0)
			{
				return;
			}

			SpreadsheetImporterEditorUtils.Run(matched, false, null);
			AssetDatabase.SaveAssets();
		}

		private static string NormalizePath(string path)
		{
			return path.Replace('\\', '/');
		}
	}
}
