using UnityEditor;
using UnityEngine;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>
	/// Project-wide Spreadsheet Importer settings, saved in <c>ProjectSettings/</c> so the whole team shares them.
	/// </summary>
	[FilePath("ProjectSettings/GameLoversSpreadsheetImporterSettings.asset", FilePathAttribute.Location.ProjectFolder)]
	public sealed class SpreadsheetImporterSettings : ScriptableSingleton<SpreadsheetImporterSettings>
	{
		private const string AutoImportPausedPrefsPrefix = "GameLovers.SpreadsheetImporter.AutoImportPaused:";

		[SerializeField] private string _googleClientId;
		[SerializeField] private string _googleClientSecret;
		[SerializeField] private bool _autoImportOnCsvSave;

		/// <summary>OAuth client id of the project's Google Desktop app client, used by Sign in with Google.</summary>
		public string GoogleClientId => _googleClientId;

		/// <summary>Secret of the same client; Google treats a Desktop client's secret as not confidential.</summary>
		public string GoogleClientSecret => _googleClientSecret;

		/// <summary>True when the project has a Google client, so team members can sign in.</summary>
		public bool HasGoogleClient => !string.IsNullOrEmpty(_googleClientId) && !string.IsNullOrEmpty(_googleClientSecret);

		/// <summary>
		/// Project-wide opt-in for automatically re-importing matching CSV files when saved in the Editor.
		/// </summary>
		public bool AutoImportOnCsvSave => _autoImportOnCsvSave;

		/// <summary>
		/// Per-developer EditorPrefs pause switch that temporarily disables auto-import for this machine only.
		/// </summary>
		public static bool AutoImportPaused
		{
			get => EditorPrefs.GetBool(AutoImportPausedPrefsKey, false);
			set => EditorPrefs.SetBool(AutoImportPausedPrefsKey, value);
		}

		/// <summary>True when project auto-import is enabled and not paused locally for this developer.</summary>
		public bool EffectiveAutoImportEnabled => _autoImportOnCsvSave && !AutoImportPaused;

		private static string AutoImportPausedPrefsKey => AutoImportPausedPrefsPrefix + Application.dataPath;

		/// <summary>Stores the Google client and saves the settings file.</summary>
		public void SetGoogleClient(string clientId, string clientSecret)
		{
			_googleClientId = clientId;
			_googleClientSecret = clientSecret;
			Save(true);
		}

		/// <summary>Enables or disables project-wide auto-import on CSV save and saves the settings file.</summary>
		public void SetAutoImportOnCsvSave(bool enabled)
		{
			_autoImportOnCsvSave = enabled;
			Save(true);
		}
	}
}
