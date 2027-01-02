// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XEngine.Ai.Host.ConfigExport;

internal sealed record ConfigValidationError(string Table, int Row, string Field, string Message)
{
    public override string ToString()
        => $"[{Table}] Row {Row}, Field '{Field}': {Message}";
}

internal sealed class ConfigExportException : Exception
{
    public IReadOnlyList<ConfigValidationError> Errors { get; }

    public ConfigExportException(IReadOnlyList<ConfigValidationError> errors)
        : base(FormatMessage(errors))
    {
        Errors = errors;
    }

    private static string FormatMessage(IReadOnlyList<ConfigValidationError> errors)
    {
        var sb = new StringBuilder();
        sb.Append($"Config export validation failed with {errors.Count} error(s):");
        for (int i = 0; i < errors.Count; i++)
        {
            sb.Append('\n');
            sb.Append("  - ");
            sb.Append(errors[i]);
        }
        return sb.ToString();
    }
}

internal sealed record ConfigExportOptions(
    string InputPath,
    string CodeOutputDir,
    string DataOutputDir,
    string Namespace = "Game.Config",
    string DatabaseClass = "GameConfigDatabase",
    bool CheckOnly = false);

internal sealed record ConfigExportResult(
    int TableCount,
    int RecordCount,
    bool CheckOnly,
    IReadOnlyList<string> CodeFiles,
    IReadOnlyList<string> DataFiles,
    IReadOnlyList<string> DriftedFiles);

/// <summary>
/// Deterministic Luban-compatible Excel configuration exporter.
/// Parses <c>##var</c>/<c>##type</c>/<c>##comment</c> headers, validates primary keys, field types,
/// and cross-table references (reporting table name, 1-based Excel row, and field name), and emits
/// byte-for-byte reproducible C# types plus JSON data files.
/// </summary>
internal static class ConfigTableExporter
{
    private static readonly Regex IdentifierPattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonWriterOptions JsonOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private enum FieldKind
    {
        Int,
        Long,
        Float,
        Double,
        Bool,
        String,
    }

    private sealed class FieldDef
    {
        public required int ColumnIndex { get; init; }
        public required string Name { get; init; }
        public required FieldKind Kind { get; init; }
        public required bool IsArray { get; init; }
        public required bool IsKey { get; init; }
        public required string? RefTable { get; init; }
        public required bool RefOptional { get; init; }
        public required string Comment { get; init; }

        public string CSharpType => IsArray ? ElementCSharpType + "[]" : ElementCSharpType;
        public string ElementCSharpType => Kind switch
        {
            FieldKind.Int => "int",
            FieldKind.Long => "long",
            FieldKind.Float => "float",
            FieldKind.Double => "double",
            FieldKind.Bool => "bool",
            _ => "string",
        };
    }

    private sealed class ParsedRow
    {
        public required int RowNumber { get; init; }
        public required object?[] Values { get; init; }
    }

    private sealed class ParsedTable
    {
        public required string Name { get; init; }
        public required List<FieldDef> Fields { get; init; }
        public required int KeyFieldIndex { get; init; }
        public required List<ParsedRow> Rows { get; init; }
        public FieldDef KeyField => Fields[KeyFieldIndex];
    }

    public static ConfigExportResult Export(ConfigExportOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.InputPath))
            throw new ArgumentException("Input path cannot be empty.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.CodeOutputDir))
            throw new ArgumentException("Code output directory cannot be empty.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.DataOutputDir))
            throw new ArgumentException("Data output directory cannot be empty.", nameof(options));
        if (!IdentifierPattern.IsMatch(options.DatabaseClass))
            throw new ArgumentException($"Invalid database class name '{options.DatabaseClass}'.", nameof(options));

        List<string> workbooks = ResolveWorkbooks(options.InputPath);
        var errors = new List<ConfigValidationError>();
        var tablesByName = new Dictionary<string, ParsedTable>(StringComparer.Ordinal);

        for (int w = 0; w < workbooks.Count; w++)
        {
            IReadOnlyList<XlsxSheet> sheets = XlsxWorkbook.ReadWorkbook(workbooks[w]);
            for (int s = 0; s < sheets.Count; s++)
            {
                XlsxSheet sheet = sheets[s];
                if (sheet.Name.StartsWith('#') || sheet.Name.StartsWith('_'))
                    continue;

                ParsedTable? parsed = ParseSheet(sheet, errors);
                if (parsed == null)
                    continue;

                if (tablesByName.ContainsKey(parsed.Name))
                {
                    errors.Add(new ConfigValidationError(parsed.Name, 1, "<sheet>",
                        $"Duplicate table name '{parsed.Name}' found across worksheets/workbooks."));
                    continue;
                }
                tablesByName[parsed.Name] = parsed;
            }
        }

        // Cross-table reference validation runs after every table's primary key set is collected.
        ValidateReferences(tablesByName, errors);

        if (errors.Count > 0)
            throw new ConfigExportException(errors);

        var orderedTables = new List<ParsedTable>(tablesByName.Values);
        orderedTables.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        for (int i = 0; i < orderedTables.Count; i++)
            SortRowsByKey(orderedTables[i]);

        var codeOutputs = new List<(string Path, string Content)>();
        var dataOutputs = new List<(string Path, string Content)>();
        int totalRecords = 0;

        for (int i = 0; i < orderedTables.Count; i++)
        {
            ParsedTable table = orderedTables[i];
            totalRecords += table.Rows.Count;
            string codePath = Path.Combine(options.CodeOutputDir, table.Name + "Config.g.cs");
            codeOutputs.Add((codePath, EmitTableCode(table, options.Namespace, options.DatabaseClass)));

            string dataPath = Path.Combine(options.DataOutputDir, table.Name + ".json");
            dataOutputs.Add((dataPath, EmitTableJson(table)));
        }

        codeOutputs.Add((
            Path.Combine(options.CodeOutputDir, options.DatabaseClass + ".g.cs"),
            EmitDatabaseCode(orderedTables, options.Namespace, options.DatabaseClass)));

        var drifted = new List<string>();
        var codePaths = new List<string>(codeOutputs.Count);
        var dataPaths = new List<string>(dataOutputs.Count);

        foreach ((string path, string content) in codeOutputs)
        {
            codePaths.Add(Path.GetFullPath(path));
            ApplyOrCheck(path, content, options.CheckOnly, drifted);
        }
        foreach ((string path, string content) in dataOutputs)
        {
            dataPaths.Add(Path.GetFullPath(path));
            ApplyOrCheck(path, content, options.CheckOnly, drifted);
        }

        if (options.CheckOnly && drifted.Count > 0)
        {
            var driftErrors = new List<ConfigValidationError>(drifted.Count);
            for (int i = 0; i < drifted.Count; i++)
                driftErrors.Add(new ConfigValidationError("<check>", 0, drifted[i], "Generated file differs from Excel source."));
            throw new ConfigExportException(driftErrors);
        }

        return new ConfigExportResult(orderedTables.Count, totalRecords, options.CheckOnly, codePaths, dataPaths, drifted);
    }

    /// <summary>Creates a sample Item + Drop workbook demonstrating Luban-style headers, keys, and cross-table references.</summary>
    public static void WriteSampleWorkbook(string outputPath)
    {
        string[][] itemRows =
        [
            ["##var", "Id", "Name", "Price", "Stackable", "Weight", "DropId", "Tags"],
            ["##type", "int#key", "string", "int", "bool", "float", "int#ref?=Drop", "string[]"],
            ["##comment", "Item unique ID", "Localized display name", "Shop price", "Can stack in inventory", "Unit weight", "Optional drop group triggered on use", "Category tags"],
            ["", "1001", "Health Potion", "50", "true", "0.25", "2001", "consumable,heal"],
            ["", "1002", "Iron Sword", "180", "false", "3.5", "0", "weapon,melee"],
            ["##", "1999", "Commented Out Sample", "0", "false", "0", "0", ""],
            ["", "1003", "Starter Chest", "300", "false", "5.0", "2001", "bundle,reward"],
        ];

        string[][] dropRows =
        [
            ["##var", "Id", "Name", "ItemIds", "Weights"],
            ["##type", "int#key", "string", "int[]#ref=Item", "int[]"],
            ["##comment", "Drop group ID", "Drop table name", "Referenced item IDs", "Relative drop weights"],
            ["", "2001", "Starter Pack", "1001,1002", "70,30"],
            ["", "2002", "Bonus Box", "1001,1003", "80,20"],
        ];

        XlsxWorkbook.WriteWorkbook(outputPath, [("Item", itemRows), ("Drop", dropRows)]);
    }

    private static List<string> ResolveWorkbooks(string inputPath)
    {
        if (File.Exists(inputPath))
            return [Path.GetFullPath(inputPath)];

        if (!Directory.Exists(inputPath))
            throw new FileNotFoundException($"Config input path not found: '{inputPath}'.", inputPath);

        var files = new List<string>();
        foreach (string file in Directory.GetFiles(inputPath, "*.xlsx", SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(file);
            if (name.StartsWith("~$", StringComparison.Ordinal))
                continue;
            files.Add(Path.GetFullPath(file));
        }
        files.Sort(StringComparer.Ordinal);
        if (files.Count == 0)
            throw new FileNotFoundException($"No .xlsx workbooks found in '{inputPath}'.", inputPath);
        return files;
    }

    private static ParsedTable? ParseSheet(XlsxSheet sheet, List<ConfigValidationError> errors)
    {
        string tableName = sheet.Name.Trim();
        if (!IdentifierPattern.IsMatch(tableName))
        {
            errors.Add(new ConfigValidationError(tableName, 1, "<sheet>",
                $"Invalid table name '{tableName}'. Use a valid C# identifier."));
            return null;
        }

        XlsxRow? varRow = null;
        XlsxRow? typeRow = null;
        XlsxRow? commentRow = null;
        bool hasMarkerCol = false;
        int headerEndRow = 0;

        for (int i = 0; i < sheet.Rows.Count; i++)
        {
            XlsxRow row = sheet.Rows[i];
            string marker = row.GetCell(0).Trim();
            if (marker.Equals("##var", StringComparison.OrdinalIgnoreCase))
            {
                varRow = row;
                hasMarkerCol = true;
                headerEndRow = Math.Max(headerEndRow, row.RowNumber);
            }
            else if (marker.Equals("##type", StringComparison.OrdinalIgnoreCase))
            {
                typeRow = row;
                hasMarkerCol = true;
                headerEndRow = Math.Max(headerEndRow, row.RowNumber);
            }
            else if (marker.Equals("##comment", StringComparison.OrdinalIgnoreCase))
            {
                commentRow = row;
                hasMarkerCol = true;
                headerEndRow = Math.Max(headerEndRow, row.RowNumber);
            }
        }

        if (varRow == null || typeRow == null)
        {
            errors.Add(new ConfigValidationError(tableName, 1, "<header>",
                "Missing required '##var' and/or '##type' header rows."));
            return null;
        }

        int maxCol = 0;
        foreach (int c in varRow.Cells.Keys) maxCol = Math.Max(maxCol, c);
        foreach (int c in typeRow.Cells.Keys) maxCol = Math.Max(maxCol, c);

        int startCol = hasMarkerCol ? 1 : 0;
        var fields = new List<FieldDef>();
        var seenFieldNames = new HashSet<string>(StringComparer.Ordinal);
        int keyFieldIndex = -1;

        for (int col = startCol; col <= maxCol; col++)
        {
            string rawName = varRow.GetCell(col).Trim();
            if (rawName.Length == 0 || rawName.StartsWith("##", StringComparison.Ordinal))
                continue;

            if (!IdentifierPattern.IsMatch(rawName))
            {
                errors.Add(new ConfigValidationError(tableName, varRow.RowNumber, rawName,
                    $"Invalid field name '{rawName}'. Use a valid C# identifier."));
                continue;
            }
            if (!seenFieldNames.Add(rawName))
            {
                errors.Add(new ConfigValidationError(tableName, varRow.RowNumber, rawName,
                    $"Duplicate field name '{rawName}'."));
                continue;
            }

            string rawType = typeRow.GetCell(col).Trim();
            if (!TryParseTypeSpec(rawType, out FieldKind kind, out bool isArray, out bool isKey,
                    out string? refTable, out bool refOptional, out string? typeErr))
            {
                errors.Add(new ConfigValidationError(tableName, typeRow.RowNumber, rawName, typeErr!));
                continue;
            }

            if (isKey)
            {
                if (isArray || kind is FieldKind.Float or FieldKind.Double or FieldKind.Bool)
                {
                    errors.Add(new ConfigValidationError(tableName, typeRow.RowNumber, rawName,
                        $"Primary key field '{rawName}' must be int, long, or string (got '{rawType}')."));
                    continue;
                }
                if (keyFieldIndex >= 0)
                {
                    errors.Add(new ConfigValidationError(tableName, typeRow.RowNumber, rawName,
                        $"Multiple primary keys defined ('{fields[keyFieldIndex].Name}' and '{rawName}')."));
                    continue;
                }
                keyFieldIndex = fields.Count;
            }

            string comment = commentRow?.GetCell(col).Trim() ?? string.Empty;
            fields.Add(new FieldDef
            {
                ColumnIndex = col,
                Name = rawName,
                Kind = kind,
                IsArray = isArray,
                IsKey = isKey,
                RefTable = refTable,
                RefOptional = refOptional,
                Comment = comment,
            });
        }

        if (fields.Count == 0)
        {
            errors.Add(new ConfigValidationError(tableName, varRow.RowNumber, "<header>",
                "No valid columns found in sheet."));
            return null;
        }

        if (keyFieldIndex < 0)
            keyFieldIndex = 0;

        FieldDef keyField = fields[keyFieldIndex];
        if (keyField.IsArray || keyField.Kind is FieldKind.Float or FieldKind.Double or FieldKind.Bool)
        {
            errors.Add(new ConfigValidationError(tableName, typeRow.RowNumber, keyField.Name,
                $"Primary key field '{keyField.Name}' must be int, long, or string."));
            return null;
        }

        var rows = new List<ParsedRow>();
        var keyRows = new Dictionary<object, int>();

        for (int i = 0; i < sheet.Rows.Count; i++)
        {
            XlsxRow row = sheet.Rows[i];
            if (row.RowNumber <= headerEndRow)
                continue;
            if (hasMarkerCol && row.GetCell(0).Trim().StartsWith("##", StringComparison.Ordinal))
                continue;

            bool hasData = false;
            for (int f = 0; f < fields.Count; f++)
            {
                if (row.GetCell(fields[f].ColumnIndex).Trim().Length > 0)
                {
                    hasData = true;
                    break;
                }
            }
            if (!hasData)
                continue;

            var values = new object?[fields.Count];
            bool rowValid = true;

            for (int f = 0; f < fields.Count; f++)
            {
                FieldDef field = fields[f];
                string rawVal = row.GetCell(field.ColumnIndex);
                if (f == keyFieldIndex && string.IsNullOrWhiteSpace(rawVal))
                {
                    errors.Add(new ConfigValidationError(tableName, row.RowNumber, field.Name,
                        "Primary key value cannot be empty."));
                    rowValid = false;
                    continue;
                }

                if (!TryParseValue(rawVal, field, out object? parsedVal, out string? parseErr))
                {
                    errors.Add(new ConfigValidationError(tableName, row.RowNumber, field.Name, parseErr!));
                    rowValid = false;
                    continue;
                }

                values[f] = parsedVal;
            }

            if (rowValid)
            {
                object pk = values[keyFieldIndex]!;
                if (keyRows.TryGetValue(pk, out int firstRow))
                {
                    errors.Add(new ConfigValidationError(tableName, row.RowNumber, keyField.Name,
                        $"Duplicate primary key '{pk}' (first defined at row {firstRow})."));
                }
                else
                {
                    keyRows[pk] = row.RowNumber;
                    rows.Add(new ParsedRow { RowNumber = row.RowNumber, Values = values });
                }
            }
        }

        return new ParsedTable
        {
            Name = tableName,
            Fields = fields,
            KeyFieldIndex = keyFieldIndex,
            Rows = rows,
        };
    }

    private static bool TryParseTypeSpec(
        string rawType,
        out FieldKind kind,
        out bool isArray,
        out bool isKey,
        out string? refTable,
        out bool refOptional,
        out string? error)
    {
        kind = FieldKind.String;
        isArray = false;
        isKey = false;
        refTable = null;
        refOptional = false;
        error = null;

        if (string.IsNullOrWhiteSpace(rawType))
        {
            error = "Field type cannot be empty.";
            return false;
        }

        string[] parts = rawType.Split('#', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string baseType = parts[0].ToLowerInvariant();
        if (baseType.EndsWith("[]", StringComparison.Ordinal))
        {
            isArray = true;
            baseType = baseType[..^2];
        }

        switch (baseType)
        {
            case "int": case "int32": kind = FieldKind.Int; break;
            case "long": case "int64": kind = FieldKind.Long; break;
            case "float": case "single": kind = FieldKind.Float; break;
            case "double": kind = FieldKind.Double; break;
            case "bool": case "boolean": kind = FieldKind.Bool; break;
            case "string": kind = FieldKind.String; break;
            default:
                error = $"Unsupported field type '{rawType}'. Supported: int, long, float, double, bool, string, and [] arrays.";
                return false;
        }

        for (int i = 1; i < parts.Length; i++)
        {
            string mod = parts[i];
            if (mod.Equals("key", StringComparison.OrdinalIgnoreCase))
            {
                isKey = true;
            }
            else if (mod.StartsWith("ref?=", StringComparison.OrdinalIgnoreCase))
            {
                refOptional = true;
                refTable = mod[5..].Trim();
            }
            else if (mod.StartsWith("ref=", StringComparison.OrdinalIgnoreCase))
            {
                refOptional = false;
                refTable = mod[4..].Trim();
            }
            else
            {
                error = $"Unsupported type modifier '#{mod}' in '{rawType}'. Supported: #key, #ref=Table, #ref?=Table.";
                return false;
            }

            if (refTable != null && !IdentifierPattern.IsMatch(refTable))
            {
                error = $"Invalid reference target table '{refTable}' in '{rawType}'.";
                return false;
            }
        }

        return true;
    }

    private static bool TryParseValue(string raw, FieldDef field, out object? value, out string? error)
    {
        error = null;
        string trimmed = raw.Trim();

        if (field.IsArray)
        {
            if (trimmed.Length == 0)
            {
                value = CreateEmptyArray(field.Kind);
                return true;
            }

            string[] tokens = trimmed.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return TryParseArray(tokens, field.Kind, out value, out error);
        }

        return TryParseScalar(trimmed, field.Kind, out value, out error);
    }

    private static bool TryParseArray(string[] tokens, FieldKind kind, out object? value, out string? error)
    {
        error = null;
        switch (kind)
        {
            case FieldKind.Int:
                var ints = new int[tokens.Length];
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (!int.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out ints[i]))
                    {
                        value = null;
                        error = $"Invalid int array element '{tokens[i]}'.";
                        return false;
                    }
                }
                value = ints;
                return true;
            case FieldKind.Long:
                var longs = new long[tokens.Length];
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (!long.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out longs[i]))
                    {
                        value = null;
                        error = $"Invalid long array element '{tokens[i]}'.";
                        return false;
                    }
                }
                value = longs;
                return true;
            case FieldKind.Float:
                var floats = new float[tokens.Length];
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (!float.TryParse(tokens[i], NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out floats[i])
                        || !float.IsFinite(floats[i]))
                    {
                        value = null;
                        error = $"Invalid float array element '{tokens[i]}'.";
                        return false;
                    }
                }
                value = floats;
                return true;
            case FieldKind.Double:
                var doubles = new double[tokens.Length];
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (!double.TryParse(tokens[i], NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out doubles[i])
                        || !double.IsFinite(doubles[i]))
                    {
                        value = null;
                        error = $"Invalid double array element '{tokens[i]}'.";
                        return false;
                    }
                }
                value = doubles;
                return true;
            case FieldKind.Bool:
                var bools = new bool[tokens.Length];
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (!TryParseBool(tokens[i], out bools[i]))
                    {
                        value = null;
                        error = $"Invalid bool array element '{tokens[i]}'.";
                        return false;
                    }
                }
                value = bools;
                return true;
            default:
                value = tokens;
                return true;
        }
    }

    private static bool TryParseScalar(string trimmed, FieldKind kind, out object? value, out string? error)
    {
        error = null;
        switch (kind)
        {
            case FieldKind.Int:
                if (trimmed.Length == 0) { value = 0; return true; }
                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iv))
                {
                    value = iv;
                    return true;
                }
                value = null;
                error = $"Invalid int value '{trimmed}'.";
                return false;
            case FieldKind.Long:
                if (trimmed.Length == 0) { value = 0L; return true; }
                if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lv))
                {
                    value = lv;
                    return true;
                }
                value = null;
                error = $"Invalid long value '{trimmed}'.";
                return false;
            case FieldKind.Float:
                if (trimmed.Length == 0) { value = 0f; return true; }
                if (float.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out float fv)
                    && float.IsFinite(fv))
                {
                    value = fv;
                    return true;
                }
                value = null;
                error = $"Invalid float value '{trimmed}'.";
                return false;
            case FieldKind.Double:
                if (trimmed.Length == 0) { value = 0d; return true; }
                if (double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out double dv)
                    && double.IsFinite(dv))
                {
                    value = dv;
                    return true;
                }
                value = null;
                error = $"Invalid double value '{trimmed}'.";
                return false;
            case FieldKind.Bool:
                if (trimmed.Length == 0) { value = false; return true; }
                if (TryParseBool(trimmed, out bool bv))
                {
                    value = bv;
                    return true;
                }
                value = null;
                error = $"Invalid bool value '{trimmed}'. Use true/false or 1/0.";
                return false;
            default:
                value = trimmed;
                return true;
        }
    }

    private static bool TryParseBool(string text, out bool result)
    {
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1")
        {
            result = true;
            return true;
        }
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase) || text == "0")
        {
            result = false;
            return true;
        }
        result = false;
        return false;
    }

    private static object CreateEmptyArray(FieldKind kind) => kind switch
    {
        FieldKind.Int => Array.Empty<int>(),
        FieldKind.Long => Array.Empty<long>(),
        FieldKind.Float => Array.Empty<float>(),
        FieldKind.Double => Array.Empty<double>(),
        FieldKind.Bool => Array.Empty<bool>(),
        _ => Array.Empty<string>(),
    };

    private static void ValidateReferences(Dictionary<string, ParsedTable> tables, List<ConfigValidationError> errors)
    {
        var keySets = new Dictionary<string, HashSet<string>>(tables.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, ParsedTable> kv in tables)
        {
            ParsedTable table = kv.Value;
            var keys = new HashSet<string>(table.Rows.Count, StringComparer.Ordinal);
            for (int r = 0; r < table.Rows.Count; r++)
                keys.Add(FormatKey(table.Rows[r].Values[table.KeyFieldIndex]!));
            keySets[kv.Key] = keys;
        }

        foreach (ParsedTable table in tables.Values)
        {
            for (int f = 0; f < table.Fields.Count; f++)
            {
                FieldDef field = table.Fields[f];
                if (field.RefTable == null) continue;

                if (!tables.TryGetValue(field.RefTable, out ParsedTable? targetTable))
                {
                    errors.Add(new ConfigValidationError(table.Name, 2, field.Name,
                        $"Reference target table '{field.RefTable}' does not exist."));
                    continue;
                }

                if (field.Kind != targetTable.KeyField.Kind)
                {
                    errors.Add(new ConfigValidationError(table.Name, 2, field.Name,
                        $"Reference field '{field.Name}' type '{field.ElementCSharpType}' does not match '{targetTable.Name}.{targetTable.KeyField.Name}' type '{targetTable.KeyField.ElementCSharpType}'."));
                    continue;
                }

                HashSet<string> validKeys = keySets[field.RefTable];
                for (int r = 0; r < table.Rows.Count; r++)
                {
                    ParsedRow row = table.Rows[r];
                    object val = row.Values[f]!;
                    if (field.IsArray)
                    {
                        foreach (string keyText in EnumerateArrayKeys(val))
                        {
                            if (field.RefOptional && IsEmptyRef(keyText, field.Kind))
                                continue;
                            if (!validKeys.Contains(keyText))
                            {
                                errors.Add(new ConfigValidationError(table.Name, row.RowNumber, field.Name,
                                    $"Invalid reference '{keyText}' -> {targetTable.Name}.{targetTable.KeyField.Name}."));
                            }
                        }
                    }
                    else
                    {
                        string keyText = FormatKey(val);
                        if (field.RefOptional && IsEmptyRef(keyText, field.Kind))
                            continue;
                        if (!validKeys.Contains(keyText))
                        {
                            errors.Add(new ConfigValidationError(table.Name, row.RowNumber, field.Name,
                                $"Invalid reference '{keyText}' -> {targetTable.Name}.{targetTable.KeyField.Name}."));
                        }
                    }
                }
            }
        }
    }

    private static bool IsEmptyRef(string keyText, FieldKind kind)
        => kind == FieldKind.String ? keyText.Length == 0 : keyText == "0";

    private static string FormatKey(object key) => key switch
    {
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        string s => s,
        _ => Convert.ToString(key, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private static IEnumerable<string> EnumerateArrayKeys(object arrayVal)
    {
        switch (arrayVal)
        {
            case int[] ia:
                for (int i = 0; i < ia.Length; i++) yield return ia[i].ToString(CultureInfo.InvariantCulture);
                break;
            case long[] la:
                for (int i = 0; i < la.Length; i++) yield return la[i].ToString(CultureInfo.InvariantCulture);
                break;
            case string[] sa:
                for (int i = 0; i < sa.Length; i++) yield return sa[i];
                break;
        }
    }

    private static void SortRowsByKey(ParsedTable table)
    {
        int keyIdx = table.KeyFieldIndex;
        FieldKind kind = table.KeyField.Kind;
        table.Rows.Sort((a, b) => kind switch
        {
            FieldKind.Int => ((int)a.Values[keyIdx]!).CompareTo((int)b.Values[keyIdx]!),
            FieldKind.Long => ((long)a.Values[keyIdx]!).CompareTo((long)b.Values[keyIdx]!),
            _ => string.CompareOrdinal((string)a.Values[keyIdx]!, (string)b.Values[keyIdx]!),
        });
    }

    private static string EmitTableJson(ParsedTable table)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, JsonOptions))
        {
            writer.WriteStartArray();
            for (int r = 0; r < table.Rows.Count; r++)
            {
                ParsedRow row = table.Rows[r];
                writer.WriteStartObject();
                for (int f = 0; f < table.Fields.Count; f++)
                {
                    FieldDef field = table.Fields[f];
                    writer.WritePropertyName(field.Name);
                    WriteJsonValue(writer, field, row.Values[f]!);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Utf8NoBom.GetString(ms.ToArray()).Replace("\r\n", "\n") + "\n";
    }

    private static void WriteJsonValue(Utf8JsonWriter writer, FieldDef field, object value)
    {
        if (field.IsArray)
        {
            writer.WriteStartArray();
            switch (value)
            {
                case int[] ia:
                    for (int i = 0; i < ia.Length; i++) writer.WriteNumberValue(ia[i]);
                    break;
                case long[] la:
                    for (int i = 0; i < la.Length; i++) writer.WriteNumberValue(la[i]);
                    break;
                case float[] fa:
                    for (int i = 0; i < fa.Length; i++) writer.WriteNumberValue(fa[i]);
                    break;
                case double[] da:
                    for (int i = 0; i < da.Length; i++) writer.WriteNumberValue(da[i]);
                    break;
                case bool[] ba:
                    for (int i = 0; i < ba.Length; i++) writer.WriteBooleanValue(ba[i]);
                    break;
                case string[] sa:
                    for (int i = 0; i < sa.Length; i++) writer.WriteStringValue(sa[i]);
                    break;
            }
            writer.WriteEndArray();
            return;
        }

        switch (value)
        {
            case int i: writer.WriteNumberValue(i); break;
            case long l: writer.WriteNumberValue(l); break;
            case float f: writer.WriteNumberValue(f); break;
            case double d: writer.WriteNumberValue(d); break;
            case bool b: writer.WriteBooleanValue(b); break;
            default: writer.WriteStringValue((string)value); break;
        }
    }

    private static string EmitTableCode(ParsedTable table, string ns, string dbClass)
    {
        string className = table.Name + "Config";
        string keyType = table.KeyField.CSharpType;
        string keyProp = table.KeyField.Name;

        var sb = new StringBuilder();
        sb.Append("// <auto-generated />\n");
        sb.Append("#nullable enable\n\n");
        sb.Append("using System;\n");
        sb.Append("using System.Collections.Generic;\n");
        sb.Append("using System.Text.Json;\n");
        sb.Append("using XEngine.Runtime.ConfigTables;\n\n");
        sb.Append($"namespace {ns};\n\n");
        sb.Append($"public sealed class {className} : IConfigRecord<{keyType}>\n");
        sb.Append("{\n");

        for (int i = 0; i < table.Fields.Count; i++)
        {
            FieldDef field = table.Fields[i];
            if (!string.IsNullOrEmpty(field.Comment))
                sb.Append($"    /// <summary>{EscapeXml(field.Comment)}</summary>\n");
            sb.Append($"    public {field.CSharpType} {field.Name} {{ get; init; }}{DefaultInitializer(field)}\n");
        }

        if (!string.Equals(keyProp, "Id", StringComparison.Ordinal))
            sb.Append($"\n    {keyType} IConfigRecord<{keyType}>.Id => {keyProp};\n");

        // Typed cross-table reference helpers
        for (int i = 0; i < table.Fields.Count; i++)
        {
            FieldDef field = table.Fields[i];
            if (field.RefTable == null) continue;
            string targetClass = field.RefTable + "Config";
            string targetProp = field.RefTable;
            if (field.IsArray)
            {
                sb.Append($"\n    public List<{targetClass}> Resolve{field.Name}({dbClass} db)\n");
                sb.Append("    {\n");
                sb.Append($"        var result = new List<{targetClass}>({field.Name}.Length);\n");
                sb.Append($"        for (int i = 0; i < {field.Name}.Length; i++)\n");
                sb.Append("        {\n");
                if (field.RefOptional)
                {
                    string emptyCond = field.Kind == FieldKind.String ? $"{field.Name}[i].Length == 0" : $"{field.Name}[i] == 0";
                    sb.Append($"            if ({emptyCond}) continue;\n");
                }
                sb.Append($"            result.Add(db.{targetProp}.Get({field.Name}[i]));\n");
                sb.Append("        }\n");
                sb.Append("        return result;\n");
                sb.Append("    }\n");
            }
            else if (field.RefOptional)
            {
                string emptyCond = field.Kind == FieldKind.String ? $"{field.Name}.Length == 0" : $"{field.Name} == 0";
                sb.Append($"\n    public {targetClass}? Resolve{field.Name}({dbClass} db)\n");
                sb.Append($"        => {emptyCond} ? null : db.{targetProp}.TryGet({field.Name}, out {targetClass}? value) ? value : null;\n");
            }
            else
            {
                sb.Append($"\n    public {targetClass} Get{field.Name}({dbClass} db)\n");
                sb.Append($"        => db.{targetProp}.Get({field.Name});\n");
            }
        }

        sb.Append($"\n    public static {className} FromJson(JsonElement obj)\n");
        sb.Append($"        => new {className}\n");
        sb.Append("        {\n");
        for (int i = 0; i < table.Fields.Count; i++)
        {
            FieldDef field = table.Fields[i];
            string readerCall = JsonReaderCall(field);
            sb.Append($"            {field.Name} = {readerCall},\n");
        }
        sb.Append("        };\n");
        sb.Append("}\n");

        return sb.ToString();
    }

    private static string EmitDatabaseCode(List<ParsedTable> tables, string ns, string dbClass)
    {
        var sb = new StringBuilder();
        sb.Append("// <auto-generated />\n");
        sb.Append("#nullable enable\n\n");
        sb.Append("using System;\n");
        sb.Append("using System.IO;\n");
        sb.Append("using System.Text.Json;\n");
        sb.Append("using XEngine.Runtime.ConfigTables;\n");
        sb.Append("using XEngine.Runtime.Resources;\n\n");
        sb.Append($"namespace {ns};\n\n");
        sb.Append($"public sealed class {dbClass}\n");
        sb.Append("{\n");

        for (int i = 0; i < tables.Count; i++)
        {
            ParsedTable t = tables[i];
            sb.Append($"    public ConfigTable<{t.KeyField.CSharpType}, {t.Name}Config> {t.Name} {{ get; }}\n");
        }

        sb.Append($"\n    public {dbClass}(\n");
        for (int i = 0; i < tables.Count; i++)
        {
            ParsedTable t = tables[i];
            string comma = i + 1 < tables.Count ? "," : ")";
            sb.Append($"        ConfigTable<{t.KeyField.CSharpType}, {t.Name}Config> {LowerFirst(t.Name)}{comma}\n");
        }
        sb.Append("    {\n");
        for (int i = 0; i < tables.Count; i++)
        {
            ParsedTable t = tables[i];
            sb.Append($"        {t.Name} = {LowerFirst(t.Name)};\n");
        }
        sb.Append("    }\n");

        sb.Append($"\n    public static {dbClass} LoadFromJson(Func<string, string> readTableJson)\n");
        sb.Append("    {\n");
        sb.Append("        ArgumentNullException.ThrowIfNull(readTableJson);\n");
        sb.Append($"        return new {dbClass}(\n");
        for (int i = 0; i < tables.Count; i++)
        {
            ParsedTable t = tables[i];
            string comma = i + 1 < tables.Count ? "," : ");";
            sb.Append($"            ParseTable<{t.KeyField.CSharpType}, {t.Name}Config>(\"{t.Name}\", readTableJson(\"{t.Name}\"), {t.Name}Config.FromJson){comma}\n");
        }
        sb.Append("    }\n");

        sb.Append($"\n    public static {dbClass} LoadFromTextAssets(Func<string, TextAsset?> loadAsset)\n");
        sb.Append("    {\n");
        sb.Append("        ArgumentNullException.ThrowIfNull(loadAsset);\n");
        sb.Append("        return LoadFromJson(tableName => ConfigTableJson.ReadText(loadAsset(tableName), tableName));\n");
        sb.Append("    }\n");

        sb.Append($"\n    public static {dbClass} LoadFromDirectory(string directoryPath)\n");
        sb.Append("        => LoadFromJson(tableName => File.ReadAllText(Path.Combine(directoryPath, tableName + \".json\")));\n");

        sb.Append("\n    private static ConfigTable<TKey, TRecord> ParseTable<TKey, TRecord>(\n");
        sb.Append("        string tableName, string json, Func<JsonElement, TRecord> factory)\n");
        sb.Append("        where TKey : notnull\n");
        sb.Append("        where TRecord : class, IConfigRecord<TKey>\n");
        sb.Append("    {\n");
        sb.Append("        using JsonDocument doc = ConfigTableJson.ParseDocument(json, tableName);\n");
        sb.Append("        JsonElement root = doc.RootElement;\n");
        sb.Append("        var rows = new TRecord[root.GetArrayLength()];\n");
        sb.Append("        int i = 0;\n");
        sb.Append("        foreach (JsonElement element in root.EnumerateArray())\n");
        sb.Append("            rows[i++] = factory(element);\n");
        sb.Append("        return new ConfigTable<TKey, TRecord>(tableName, rows);\n");
        sb.Append("    }\n");
        sb.Append("}\n");

        return sb.ToString();
    }

    private static string DefaultInitializer(FieldDef field)
        => field.IsArray ? $" = Array.Empty<{field.ElementCSharpType}>();"
            : field.Kind == FieldKind.String ? " = string.Empty;"
            : string.Empty;

    private static string JsonReaderCall(FieldDef field)
    {
        string method = (field.Kind, field.IsArray) switch
        {
            (FieldKind.Int, false) => "GetInt32",
            (FieldKind.Long, false) => "GetInt64",
            (FieldKind.Float, false) => "GetSingle",
            (FieldKind.Double, false) => "GetDouble",
            (FieldKind.Bool, false) => "GetBoolean",
            (FieldKind.String, false) => "GetString",
            (FieldKind.Int, true) => "GetInt32Array",
            (FieldKind.Long, true) => "GetInt64Array",
            (FieldKind.Float, true) => "GetSingleArray",
            (FieldKind.Double, true) => "GetDoubleArray",
            (FieldKind.Bool, true) => "GetBooleanArray",
            _ => "GetStringArray",
        };
        return $"ConfigTableJson.{method}(obj, \"{field.Name}\")";
    }

    private static string EscapeXml(string text)
        => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string LowerFirst(string name)
        => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private static void ApplyOrCheck(string path, string content, bool checkOnly, List<string> drifted)
    {
        string full = Path.GetFullPath(path);
        byte[] expected = Utf8NoBom.GetBytes(content);
        if (File.Exists(full))
        {
            byte[] existing = File.ReadAllBytes(full);
            if (existing.AsSpan().SequenceEqual(expected))
                return;
        }

        if (checkOnly)
        {
            drifted.Add(full);
            return;
        }

        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllBytes(full, expected);
    }
}
