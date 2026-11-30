using System;
using System.Collections.Generic;
using System.Linq;

namespace GameLovers.SpreadsheetImporter.Editor
{
	/// <summary>One row-scoped error collected during a spreadsheet import.</summary>
	public readonly struct ImportIssue
	{
		/// <summary>
		/// Zero-based index of the failing data row, or <see cref="SpreadsheetImportException.HeaderRow"/>.
		/// </summary>
		public int Row { get; }

		/// <summary>Description of the failure.</summary>
		public string Message { get; }

		public ImportIssue(int row, string message)
		{
			Row = row;
			Message = message;
		}
	}

	/// <summary>
	/// One or more import failures tied to rows of the CSV file, so tooling can report each as <c>path:line</c>.
	/// </summary>
	public sealed class SpreadsheetImportException : Exception
	{
		public const int HeaderRow = -1;

		/// <summary>
		/// Zero-based index of the first failing data row, or <see cref="HeaderRow"/> for the header line.
		/// </summary>
		public int Row { get; }

		/// <summary>All row-scoped errors collected during the import, in row order.</summary>
		public IReadOnlyList<ImportIssue> Errors { get; }

		public SpreadsheetImportException(int row, string message, Exception innerException = null) : base(message, innerException)
		{
			Row = row;
			Errors = new[] { new ImportIssue(row, message) };
		}

		public SpreadsheetImportException(IReadOnlyList<ImportIssue> errors) : base(FormatMessage(errors))
		{
			if (errors == null || errors.Count == 0)
			{
				throw new ArgumentException("At least one import issue is required", nameof(errors));
			}

			Row = errors[0].Row;
			Errors = errors;
		}

		private static string FormatMessage(IReadOnlyList<ImportIssue> errors)
		{
			return errors == null || errors.Count == 0 ? string.Empty : string.Join("\n", errors.Select(issue => issue.Message));
		}
	}
}
