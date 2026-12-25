using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>Stages one importer’s asset and optional JSON and retains their prior state until publication succeeds.</summary>
	internal sealed class PreparedSpreadsheetAsset : IDisposable
	{
		private readonly ScriptableObject _asset;
		private readonly ScriptableObject _original;
		private readonly string _assetPath;
		private readonly string _jsonPath;
		private readonly bool _wasDirty;
		private readonly Func<bool> _completeImport;
		private readonly HideFlags _originalHideFlags;
		private string _assetBackup;
		private string _jsonBackup;
		private string _jsonCandidate;
		private bool _createdAsset;
		private bool _assetBackupReady;
		private bool _publishedJson;
		private bool _finished;
		private bool _rollbackFailed;

		public PreparedSpreadsheetAsset(ScriptableObject asset, string assetPath, bool isNew, Func<bool> completeImport)
		{
			_asset = asset;
			_assetPath = assetPath;
			_jsonPath = Path.ChangeExtension(assetPath, ".json");
			_wasDirty = EditorUtility.IsDirty(asset);
			_originalHideFlags = asset.hideFlags;
			_completeImport = completeImport;

			if (!isNew)
			{
				_original = Object.Instantiate(asset);
				_original.name = asset.name;
				_original.hideFlags = HideFlags.HideAndDontSave;
			}
		}

		/// <inheritdoc />
		public void Dispose()
		{
			if (_original != null)
			{
				Object.DestroyImmediate(_original);
			}

			if (!_rollbackFailed)
			{
				DeleteTemporaryFile(_assetBackup);
				DeleteTemporaryFile(_jsonBackup);
				DeleteTemporaryFile(_jsonCandidate);
			}
		}

		/// <summary>Preserves the original asset file before importer code can write it.</summary>
		internal void BackUpAsset()
		{
			if (_original != null)
			{
				_assetBackup = SiblingTemporaryPath(_assetPath);
				File.Copy(_assetPath, _assetBackup);
				_assetBackupReady = true;
			}
		}

		/// <summary>Registers a new destination before other assets referring to it can be saved.</summary>
		internal void CreateDestination()
		{
			if (_original != null)
			{
				return;
			}

			if (File.Exists(_assetPath) || Directory.Exists(_assetPath) || File.Exists(_assetPath + ".meta"))
			{
				throw new IOException($"Asset path '{_assetPath}' is already occupied.");
			}

			try
			{
				AssetDatabase.CreateAsset(_asset, _assetPath);
			}
			finally
			{
				_createdAsset = AssetDatabase.GetAssetPath(_asset) == _assetPath;
			}

			if (!_createdAsset)
			{
				throw new IOException($"Unity did not create '{_assetPath}'.");
			}
		}

		/// <summary>Applies the completion hook and stages the JSON in its destination directory.</summary>
		internal void StageOutputs()
		{
			EditorUtility.SetDirty(_asset);

			if (!_completeImport())
			{
				return;
			}

			if (File.Exists(_jsonPath))
			{
				_jsonBackup = SiblingTemporaryPath(_jsonPath);
				File.Copy(_jsonPath, _jsonBackup);
			}

			_jsonCandidate = SiblingTemporaryPath(_jsonPath);
			File.WriteAllText(_jsonCandidate, JsonUtility.ToJson(_asset));
		}

		/// <summary>Saves this asset without flushing other dirty assets in the project.</summary>
		internal void SaveAsset()
		{
			AssetDatabase.SaveAssetIfDirty(_asset);

			if (EditorUtility.IsDirty(_asset) || !File.Exists(_assetPath))
			{
				throw new IOException($"Unity did not save '{_assetPath}'.");
			}
		}

		/// <summary>Atomically installs the staged JSON file without changing its metadata.</summary>
		internal void PublishJson()
		{
			if (_jsonCandidate == null)
			{
				return;
			}

			if (_jsonBackup == null)
			{
				File.Move(_jsonCandidate, _jsonPath);
			}
			else
			{
				File.Replace(_jsonCandidate, _jsonPath, null);
			}

			_publishedJson = true;
		}

		/// <summary>Disables rollback after publication succeeds. Disposal releases the snapshots.</summary>
		internal void Complete()
		{
			_finished = true;
		}

		/// <summary>Restores both outputs, or destroys a new unsaved candidate.</summary>
		internal void RollBack()
		{
			if (_finished || _rollbackFailed)
			{
				return;
			}

			try
			{
				try
				{
					if (_publishedJson)
					{
						if (_jsonBackup == null)
						{
							File.Delete(_jsonPath);
						}
						else
						{
							File.Replace(_jsonBackup, _jsonPath, null);
						}
					}
				}
				finally
				{
					RestoreAsset();
				}

				_finished = true;
			}
			catch (Exception error)
			{
				_rollbackFailed = true;
				throw new IOException($"Could not fully restore '{_assetPath}'. Asset backup: '{_assetBackup}'. " +
					$"JSON backup: '{_jsonBackup}'. {error.Message}", error);
			}
		}

		private void RestoreAsset()
		{
			if (_original == null)
			{
				if (_createdAsset)
				{
					if (!AssetDatabase.DeleteAsset(_assetPath))
					{
						throw new IOException($"Unity did not remove the failed import '{_assetPath}'.");
					}
				}
				else if (_asset != null)
				{
					Object.DestroyImmediate(_asset);
				}

				return;
			}

			var destination = _asset;

			if (_assetBackupReady)
			{
				File.Copy(_assetBackup, _assetPath, overwrite: true);
				AssetDatabase.ImportAsset(_assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
				destination = AssetDatabase.LoadAssetAtPath<ScriptableObject>(_assetPath);
			}

			EditorUtility.CopySerialized(_original, destination);
			destination.hideFlags = _originalHideFlags;

			if (_wasDirty)
			{
				EditorUtility.SetDirty(destination);
			}
			else
			{
				EditorUtility.ClearDirty(destination);
			}
		}

		private static string SiblingTemporaryPath(string path)
		{
			return Path.Combine(Path.GetDirectoryName(path), $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
		}

		private static void DeleteTemporaryFile(string path)
		{
			if (path == null)
			{
				return;
			}

			try
			{
				File.Delete(path);
			}
			catch (IOException error)
			{
				Debug.LogWarning($"Could not remove temporary import file '{path}': {error.Message}");
			}
			catch (UnauthorizedAccessException error)
			{
				Debug.LogWarning($"Could not remove temporary import file '{path}': {error.Message}");
			}
		}
	}
}
