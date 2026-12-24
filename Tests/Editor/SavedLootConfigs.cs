using System.Collections.Generic;
using GameLovers.GameData;
using UnityEngine;
using static GameLovers.SpreadsheetImporter.Editor.Tests.SpreadsheetImporterEditorUtilsTest;

namespace GameLovers.SpreadsheetImporter.Editor.Tests
{
	public sealed class SavedLootConfigs : ScriptableObject, IConfigsContainer<SavedLootRow>
	{
		[field: SerializeField] public List<SavedLootRow> Configs { get; set; }
	}
}
