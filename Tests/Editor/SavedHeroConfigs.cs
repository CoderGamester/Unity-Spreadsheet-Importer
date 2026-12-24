using System.Collections.Generic;
using GameLovers.GameData;
using UnityEngine;
using static GameLovers.SpreadsheetImporter.Editor.Tests.SpreadsheetImporterEditorUtilsTest;

namespace GameLovers.SpreadsheetImporter.Editor.Tests
{
	public sealed class SavedHeroConfigs : ScriptableObject, IConfigsContainer<MockHeroRow>
	{
		[field: SerializeField] public List<MockHeroRow> Configs { get; set; }
	}
}
