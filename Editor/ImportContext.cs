using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>
	/// Shared cross-sheet lookup context for an import or dry-run validation pass, preferring freshly parsed
	/// in-memory assets from earlier importers in the same run over persisted project assets.
	/// </summary>
	public sealed class ImportContext
	{
		private readonly Dictionary<Type, ScriptableObject> _inMemoryAssets = new Dictionary<Type, ScriptableObject>();
		private readonly Dictionary<string, HashSet<object>> _keyCache = new Dictionary<string, HashSet<object>>(StringComparer.Ordinal);

		/// <summary>
		/// Returns the target asset of <typeparamref name="TAsset"/> from the current run if already parsed,
		/// otherwise loads the project's persisted asset.
		/// </summary>
		public TAsset FindAsset<TAsset>() where TAsset : ScriptableObject
		{
			return FindAsset(typeof(TAsset)) as TAsset;
		}

		/// <summary>
		/// Returns the target asset of <paramref name="assetType"/> from the current run if already parsed,
		/// otherwise loads the project's persisted asset.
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

			return SpreadsheetImporterEditorUtils.FindAsset(assetType) as ScriptableObject;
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

			var prefix = assetType.FullName + "|";
			var stale = new List<string>();

			foreach (var cacheKey in _keyCache.Keys)
			{
				if (cacheKey.StartsWith(prefix, StringComparison.Ordinal))
				{
					stale.Add(cacheKey);
				}
			}

			foreach (var cacheKey in stale)
			{
				_keyCache.Remove(cacheKey);
			}
		}

		private HashSet<object> GetKeys(Type assetType, string keyFieldName)
		{
			var fieldName = string.IsNullOrWhiteSpace(keyFieldName) ? "Id" : keyFieldName;
			var cacheKey = $"{assetType.FullName}|{fieldName}";

			if (_keyCache.TryGetValue(cacheKey, out var cached))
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

			_keyCache[cacheKey] = keys;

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
