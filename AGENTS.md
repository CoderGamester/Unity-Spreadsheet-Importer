# GameLovers Spreadsheet Importer — Agent Guide

This guide adds package-specific rules to the host repository guide. Consumer usage belongs in `README.md`.

## Scope

- Package: `com.gamelovers.spreadsheetimporter`; minimum Unity version and dependencies are authoritative in `package.json`.
- The pipeline is Editor-only: an upstream (Google Sheet or Excel worksheet) is pulled into a CSV file in the project, and the CSV file is imported into a ScriptableObject asset. Nothing parses sheet data in a player.
- Runtime assembly `GameLovers.SpreadsheetImporter` holds only zero-dependency attributes (`ParseIgnoreAttribute` and `ForeignKeyAttribute`), because config structs in player assemblies carry them. Editor namespace: `GameLovers.SpreadsheetImporter.Editor`.
- This package is render-pipeline-neutral.

## Assembly boundaries

- `Runtime/GameLovers.SpreadsheetImporter.asmdef` must stay free of `UnityEditor`, GameData, and Newtonsoft references. Do not move parsing, reading, or writing code into it.
- The CSV parser, the Excel reader, importer discovery, menus, the window, asset writes, and web requests belong under `Editor/`.
- The Editor assembly depends on GameData types exposed in its API. Preserve direct asmdef/package dependencies; do not rely on transitive resolution.
- `XlsxReader` uses only `System.IO.Compression` and `System.Xml.Linq`. Do not add a third-party spreadsheet library.

## Pipeline invariants

- The CSV file is the single input of an import. `Import` never reads the upstream; only `Pull` does, and `Pull` only rewrites the CSV file. Keep the two steps separate so an import is reproducible offline and in CI.
- Pulled CSV files are written with LF line endings and a final newline, so a pull that changes no data produces no diff.
- The ScriptableObject asset is the default output and is always written. The JSON payload is opt-in per importer through `WriteJsonPayload` and is `JsonUtility.ToJson` of the same asset, so both outputs always hold the same content. Do not add a second serializer or a runtime reader type for it.
- `Run` keeps one `ImportResult` per importer in selection order. The built-in asset importers parse the selection before evaluating cross-sheet rules. A failed or unparsed selected type never falls back to disk. A type outside the selection can use its persisted asset. Reject multiple selected importers targeting the same asset type.
- `PreparedSpreadsheetAsset` owns paired output publication. It retains the original files and serialized values, saves only the selected destination assets, and publishes JSON from a temporary sibling file. A managed batch failure restores its prior output and removes its new assets. Custom implementations own their files and any side effects beyond the managed outputs. Keep the final caller save for custom importers.
- `ImportAll` and `RunFromCommandLine` select importers in `ImportOrderAttribute` order, then type name, and throw when any importer failed. That exception is what makes a batchmode `-executeMethod` run exit non-zero.
- The public field names of `ImportReport` and `ImportResult` are the JSON report format agents parse. Renaming one or turning it into a property is a breaking change.
- `RunFromCommandLine` deletes an existing report before running, so a report on disk always belongs to the last run. An unknown `-spreadsheetImporters` name fails before any importer runs.
- Progress bars are skipped in batchmode. Cancelling a download aborts the request and fails only that importer.
- A CSV file without data rows is an import error, so an emptied sheet or worksheet cannot silently empty an asset.
- Report a row failure by throwing `SpreadsheetImportException` with the zero-based data row. `SpreadsheetImporterEditorUtils` maps it to the CSV file and line using the original parse's line map.
- Google Sheet URLs are rewritten to public CSV export URLs from the spreadsheet id and `gid` wherever they appear in the URL, including the account-scoped `/u/<n>/` form. A published-to-web URL is rejected. An HTML response is an error, not data.
- A pull of a Google Sheet picks one credential, in this order: the `-spreadsheetServiceAccountKey` key, the signed-in user (`GoogleSignIn`), the `GOOGLE_APPLICATION_CREDENTIALS` key, then an anonymous download of the CSV export URL. `ServiceAccountKeyFor` owns that order.
- With a credential, the pull reads the tab through the Sheets API (`spreadsheets.readonly` only; never a Drive scope) and writes the values as CSV, padded to the widest row. Do not send a token to the CSV export URL: Google does not document it for that endpoint.
- `GoogleSignIn` is an installed-app OAuth flow: loopback redirect on `127.0.0.1`, PKCE S256, and a state check. Google still requires the Desktop client's secret. The client comes from `SpreadsheetImporterSettings` in `ProjectSettings/`, shared by the team. The refresh token and account live per user and project in EditorPrefs. An `invalid_grant` on refresh signs the user out and asks for a new sign-in.
- Never log, report, or store a key's content, an assertion, an authorization code, or a token outside those places. A service-account key inside the project folder gets a warning, not a refusal, because CI may write the key into its workspace.
- The Editor's Mono runtime cannot import PKCS#8 keys (`RSA.ImportPkcs8PrivateKey` throws `PlatformNotSupportedException`), so `GoogleServiceAccount.ReadPrivateKey` reads the DER itself. Keep it dependency-free.
- The spreadsheet-id override is a per-pull argument and must not mutate importer definitions.

## Parser invariants

- `CsvParser.ConvertCsv` is quote-aware: a quoted cell may contain commas, doubled quotes, and line breaks, and CRLF, LF, and CR files read the same. A quote opens a quoted cell only at the start of a cell; anywhere else it is text. Rows whose cells are all blank are skipped. Cell values and headers are trimmed.
- Headers that are empty or begin with `$` are ignored, and data rows whose first active column begins with `$` are skipped while keeping `rowLines` synchronized. A duplicate header is an error.
- All scalar parsing uses the invariant culture. Never parse or format a number, date, or time with the current culture.
- Custom deserializers run before built-in string/enum/scalar parsing, and `Nullable<T>` delegates to `Parse` for its underlying type. Built-in scalar converters cover `floatP`, `Vector2`, `Vector3`, `Vector4`, `Vector2Int`, `Vector3Int`, `Color`, and `Color32`.
- `CsvParser.GenerateTemplateCsv` reuses the same field-traversal rules as `ValidateColumns` so generated headers always pass strict validation.
- Dry-run validation (`Validate` / `-spreadsheetValidateOnly`) and diff preview (`PreviewDiff`) parse into `HideFlags.HideAndDontSave` in-memory assets and destroy them in `finally` without touching persisted assets or `.json` files.
- `SpreadsheetCsvPostprocessor` is opt-in via `SpreadsheetImporterSettings.AutoImportOnCsvSave` (with per-machine `AutoImportPaused`), suppressed during `Application.isBatchMode` and `IsPullOrRunActive`, and flushes queued CSVs once via `EditorApplication.delayCall`.
- `SpreadsheetAssetHeader` uses `UnityEditor.Editor.finishedDefaultHeaderGUI` + `EditorApplication.delayCall` instead of `[CustomEditor(typeof(ScriptableObject), true)]` so it never collides with `ConfigsScriptableObjectInspector` or mutates assets during Inspector layout.
- `CsvParser.DeserializeTo<T>` populates public fields, not properties, and stays lenient: missing columns and unmatched headers leave defaults.
- `ValidateColumns` and `DeserializeTo` share the same header-binding grammar: `.` for nested structs and vertical multi-row lists (`Stats.Hp`, `Levels.Level`), and `:` (split before `.`) for indexed multi-column lists (`Tags:0`, `Drops:0.Id`) and keyed dictionaries (`Texts:en`, `Texts:ui.title`). Strictness lives in `ValidateColumns`, which `ConfigsImporter` calls unless `StrictColumns` is overridden.
- `ConfigsImporter` collects row parse, continuation, and duplicate-key (`GetRowKey`) errors before staging parsed configs. It evaluates validation attributes and custom `Validate` callbacks against the staged selection, and reports errors through `SpreadsheetImportException.Errors`.
- Headers ending in `[]` drive the single-config sub-list importer (supporting both `List<T>` and `T[]`); matching trims the suffix and requires `Key`/`Value` columns. An unknown Key is an error unless the key starts with `$`.
- Preserve `DeserializeObject` dispatch precedence: arrays, lists, `UnitySerializedDictionary`, plain dictionaries, then scalar/JSON parsing.
- Array and dictionary cell parsing uses the package delimiter sets. An empty dictionary cell returns an empty dictionary, paired entries split on only the first separator, and a flat dictionary representation must contain an even number of values.
- Key/value pair detection applies to `KeyValuePair<,>`, `GameLovers.GameData.Pair<,>`, and generic value types with exactly two public fields named `Key`/`Value` or `Value1`/`Value2`.
- `XlsxReader` returns values only: numbers and dates as invariant text, time-only and elapsed-time cells as a duration, booleans as `TRUE`/`FALSE`, formulas as their cached value. Whether a number is a date comes from the cell's number format, never from its size, and numeric formats carrying a bare `m` unit suffix (such as `0.00 m`) stay numbers. A formula without a cached value and an error cell are errors.

## Importer invariants

- Concrete `ISpreadsheetImporter` implementations are discovered through `TypeCache`; no registration table is required.
- An importer writes the project's first asset of exactly its ScriptableObject type, found through `SpreadsheetImporterEditorUtils.FindAsset`, and creates one next to the CSV file when there is none.
- Use `ConfigsImporter<TConfig,TScriptableObject>` for one row per config entry, `SingleConfigImporter<TConfig,TScriptableObject>` for one config built from the whole sheet, and `SingleConfigSubListImporter<TConfig,TScriptableObject>` for Key/Value rows with nested row groups. Do not create a fourth base shape for a case one of these supports.
- `IScriptableObjectImporter` is the optional discovery surface used by the window's Select Asset action. Keep it separate from `ISpreadsheetImporter` so code-generating importers are not forced to own an asset type.
- A new source kind is a branch in `SpreadsheetImporterEditorUtils.Pull` that produces CSV text. Do not add a source interface until a consumer needs a source the package cannot own.

## Tests and verification

- Before changing anything under `Tests/`, read `Tests/AGENTS.md`.
- The automated suite covers the parser, the Excel reader, URL rewriting, `Run` results, command-line arguments, credential order, and the sign-in and key helpers. The live Google sign-in and Google's endpoints are not covered: a change there needs a real sign-in and a pull of a private sheet. Asset writes, the window, and downloads are not covered: changes there require a real `Import All` and `Pull And Import All` on the imported sample and inspection of the resulting assets.
- Changes to the window require a visual check in the Editor.
- Update `README.md`, `MIGRATION.md`, and the sample when importer setup or public parsing behavior changes; update this guide only for durable package invariants.
