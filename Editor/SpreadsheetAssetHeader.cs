using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>
	/// Draws a compact CSV / re-import action strip in the Inspector header of ScriptableObject assets owned by an
	/// <see cref="IScriptableObjectImporter"/> without replacing any custom inspector.
	/// </summary>
	[InitializeOnLoad]
	internal static class SpreadsheetAssetHeader
	{
		private const float OpenCsvWidth = 72;
		private const float ImportWidth = 56;
		private const float PullAndImportWidth = 90;
		private const float HeaderSpacing = 32;

		private static Dictionary<Type, ISpreadsheetImporter> _importersByAssetType;

		static SpreadsheetAssetHeader()
		{
			UnityEditor.Editor.finishedDefaultHeaderGUI += OnPostHeaderGUI;
		}

		private static void OnPostHeaderGUI(UnityEditor.Editor editor)
		{
			if (editor == null || editor.targets == null || editor.targets.Length != 1)
			{
				return;
			}

			var target = editor.target;

			if (target == null)
			{
				return;
			}

			if (!TryGetImporter(target.GetType(), out var importer))
			{
				return;
			}

			var hasSource = !string.IsNullOrWhiteSpace(importer.Source);
			var path = new GUIContent($"Spreadsheet: {importer.CsvPath}", importer.CsvPath);
			var pathWidth = EditorStyles.miniLabel.CalcSize(path).x;
			var inlineWidth = pathWidth + OpenCsvWidth + ImportWidth + PullAndImportWidth + HeaderSpacing;
			var stack = EditorGUIUtility.currentViewWidth < inlineWidth;

			using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
			{
				if (stack)
				{
					EditorGUILayout.LabelField(path, EditorStyles.miniLabel);
				}

				using (new EditorGUILayout.HorizontalScope())
				{
					if (!stack)
					{
						EditorGUILayout.LabelField(path, EditorStyles.miniLabel);
					}

					DrawActions(importer, hasSource);
				}
			}
		}

		private static void DrawActions(ISpreadsheetImporter importer, bool hasSource)
		{
			if (GUILayout.Button("Open CSV", EditorStyles.miniButton, GUILayout.Width(OpenCsvWidth)))
			{
				var csvPath = importer.CsvPath;

				EditorApplication.delayCall += () => EditorUtility.OpenWithDefaultApp(csvPath);
			}

			if (GUILayout.Button("Import", EditorStyles.miniButton, GUILayout.Width(ImportWidth)))
			{
				var captured = importer;

				EditorApplication.delayCall += () => RunSingle(captured, false);
			}

			using (new EditorGUI.DisabledScope(!hasSource))
			{
				if (GUILayout.Button("Pull & Import", EditorStyles.miniButton, GUILayout.Width(PullAndImportWidth)))
				{
					var captured = importer;

					EditorApplication.delayCall += () => RunSingle(captured, true);
				}
			}
		}

		private static bool TryGetImporter(Type assetType, out ISpreadsheetImporter importer)
		{
			if (_importersByAssetType == null)
			{
				_importersByAssetType = new Dictionary<Type, ISpreadsheetImporter>();

				foreach (var candidate in SpreadsheetImporterEditorUtils.DiscoverImporters())
				{
					if (candidate is IScriptableObjectImporter assetImporter && assetImporter.ScriptableObjectType != null)
					{
						_importersByAssetType[assetImporter.ScriptableObjectType] = candidate;
					}
				}
			}

			return _importersByAssetType.TryGetValue(assetType, out importer);
		}

		private static void RunSingle(ISpreadsheetImporter importer, bool pull)
		{
			SpreadsheetImporterEditorUtils.Run(new[] { importer }, pull, null);
			AssetDatabase.SaveAssets();
			AssetDatabase.Refresh();
		}
	}
}
