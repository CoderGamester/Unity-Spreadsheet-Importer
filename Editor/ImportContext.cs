using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>
	/// Shared cross-sheet lookup context for an import or dry-run validation pass. Selected sheets are resolved
	/// from the current run. Targets outside the selection can be resolved from persisted project assets.
	/// </summary>
	public sealed class ImportContext
	{
		private readonly Dictionary<Type, ScriptableObject> _inMemoryAssets = new Dictionary<Type, ScriptableObject>();
		private readonly Dictionary<Type, Dictionary<string, HashSet<object>>> _keyCache =
			new Dictionary<Type, Dictionary<string, HashSet<object>>>();
		private readonly HashSet<Type> _selectedTypes;
		private readonly ImportContext _fallback;

		/// <summary>Validation callbacks collected while parsing the active sheet.</summary>
		internal List<Action> DeferredValidation { get; set; }

		public ImportContext()
		{
		}

		internal ImportContext(HashSet<Type> selectedTypes, ImportContext fallback = null)
		{
			_selectedTypes = selectedTypes;
			_fallback = fallback;
		}

		/// <summary>
		/// Returns the target asset of <typeparamref name="TAsset"/> from the current run, or uses disk for an
		/// asset outside the current selection.
		/// </summary>
		public TAsset FindAsset<TAsset>() where TAsset : ScriptableObject
		{
			return FindAsset(typeof(TAsset)) as TAsset;
		}

		/// <summary>
		/// Returns the target asset of <paramref name="assetType"/> from the current run, or uses disk for an
		/// asset outside the current selection.
		/// </summary>
		public ScriptableObject FindAsset(Type assetType)
		{
			if (assetType == null)
			{
				return null;
			}

			if (_inMemoryAssets.TryGetValue(assetType, out var inMemory))
			{
				return inMemory;
			}

			if (_selectedTypes?.Contains(assetType) == true)
			{
				return null;
			}

			return _fallback != null
				? _fallback.FindAsset(assetType)
				: SpreadsheetImporterEditorUtils.FindAsset(assetType) as ScriptableObject;
		}

		/// <summary>
		/// Returns true when <typeparamref name="TAsset"/> contains an entry whose <paramref name="keyFieldName"/>
		/// equals <paramref name="key"/>.
		/// </summary>
		public bool ContainsKey<TAsset>(object key, string keyFieldName = "Id") where TAsset : ScriptableObject
		{
			return ContainsKey(typeof(TAsset), key, keyFieldName);
		}

		/// <summary>
		/// Returns true when <paramref name="assetType"/> contains an entry whose <paramref name="keyFieldName"/>
		/// equals <paramref name="key"/>.
		/// </summary>
		public bool ContainsKey(Type assetType, object key, string keyFieldName = "Id")
		{
			if (assetType == null || key == null)
			{
				return false;
			}

			var keys = GetKeys(assetType, keyFieldName);

			if (keys == null)
			{
				return false;
			}

			return keys.Contains(NormalizeKey(key));
		}

		/// <summary>Registers a freshly parsed asset for downstream cross-sheet lookups during this run.</summary>
		internal void RegisterAsset(Type assetType, ScriptableObject asset)
		{
			if (assetType == null || asset == null)
			{
				return;
			}

			_inMemoryAssets[assetType] = asset;
			_keyCache.Remove(assetType);
		}

		private HashSet<object> GetKeys(Type assetType, string keyFieldName)
		{
			var fieldName = string.IsNullOrWhiteSpace(keyFieldName) ? "Id" : keyFieldName;
			if (_keyCache.TryGetValue(assetType, out var fields) && fields.TryGetValue(fieldName, out var cached))
			{
				return cached;
			}

			var asset = FindAsset(assetType);

			if (asset == null)
			{
				return null;
			}

			var keys = new HashSet<object>();

			foreach (var entry in EnumerateEntries(asset))
			{
				if (entry == null)
				{
					continue;
				}

				if (TryReadMember(entry, fieldName, out var keyValue) && keyValue != null)
				{
					keys.Add(NormalizeKey(keyValue));
				}
			}

			if (fields == null)
			{
				fields = new Dictionary<string, HashSet<object>>(StringComparer.Ordinal);
				_keyCache.Add(assetType, fields);
			}

			fields[fieldName] = keys;

			return keys;
		}

		private static IEnumerable<object> EnumerateEntries(ScriptableObject asset)
		{
			var type = asset.GetType();
			var configsProp = type.GetProperty("Configs", BindingFlags.Public | BindingFlags.Instance);

			if (configsProp != null && configsProp.GetValue(asset) is IEnumerable enumerable)
			{
				foreach (var item in enumerable)
				{
					yield return item;
				}

				yield break;
			}

			var configProp = type.GetProperty("Config", BindingFlags.Public | BindingFlags.Instance);

			if (configProp != null)
			{
				var single = configProp.GetValue(asset);

				if (single != null)
				{
					yield return single;
				}
			}
		}

		private static bool TryReadMember(object target, string memberName, out object value)
		{
			var type = target.GetType();
			var field = type.GetField(memberName, BindingFlags.Public | BindingFlags.Instance);

			if (field != null)
			{
				value = field.GetValue(target);

				return true;
			}

			var property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance);

			if (property != null && property.CanRead)
			{
				value = property.GetValue(target);

				return true;
			}

			value = null;

			return false;
		}

		private static object NormalizeKey(object key)
		{
			if (key is Enum)
			{
				return key.ToString();
			}

			return key;
		}
	}
}
