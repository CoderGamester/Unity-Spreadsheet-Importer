using System;

namespace GameLovers.SpreadsheetImporter
{
	/// <summary>
	/// Validates at import time that a field's value matches an entry in another config asset.
	/// </summary>
	[AttributeUsage(AttributeTargets.Field)]
	public sealed class ForeignKeyAttribute : Attribute
	{
		/// <summary>
		/// The target ScriptableObject config container type whose entries hold valid keys.
		/// </summary>
		public Type TargetAssetType { get; }

		/// <summary>
		/// Public field or property name on each entry of <see cref="TargetAssetType"/> that holds the key.
		/// </summary>
		public string KeyFieldName { get; }

		/// <summary>
		/// When true, empty strings and default value types are accepted without matching a target entry.
		/// </summary>
		public bool AllowDefault { get; }

		public ForeignKeyAttribute(Type targetAssetType, string keyFieldName = "Id", bool allowDefault = false)
		{
			TargetAssetType = targetAssetType ?? throw new ArgumentNullException(nameof(targetAssetType));
			KeyFieldName = string.IsNullOrWhiteSpace(keyFieldName) ? "Id" : keyFieldName;
			AllowDefault = allowDefault;
		}
	}
}
