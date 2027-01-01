// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Runtime;
using Projects = XEngine.Editor.Projects;

namespace XEngine.LocalSql.Editor;

/// <summary>Shared package discovery, asset creation, export, and manifest verification helpers.</summary>
internal static class LocalSqlEditorUtil
{
    public static void OpenBrowser(string? initialPath = null)
    {
        EditorApplication? app = EditorApplication.Instance;
        if (app == null) return;
        app.OpenPanel(typeof(LocalSqlBrowserWindow));
        if (!string.IsNullOrWhiteSpace(initialPath) &&
            app.FindOpenPanel(typeof(LocalSqlBrowserWindow)) is LocalSqlBrowserWindow win)
        {
            win.LoadPath(initialPath);
        }
    }

    public static string? CreateEmptyDatabaseAsset(string relativeDir, string baseName, SqlEncryptionOptions? encryption = null)
    {
        Projects.Project? project = Projects.Project.Current;
        if (project == null)
            return null;

        string cleanDir = string.IsNullOrWhiteSpace(relativeDir)
            ? "Databases"
            : relativeDir.Replace('\\', '/').Trim().Trim('/');
        if (cleanDir.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            cleanDir = cleanDir.Substring("Assets/".Length);

        string absDir = Path.Combine(project.AssetsPath, cleanDir);
        Directory.CreateDirectory(absDir);

        string safeName = SanitizeFileName(baseName);
        string candidate = safeName;
        int suffix = 1;
        while (File.Exists(Path.Combine(absDir, candidate + ".bytes")))
            candidate = $"{safeName}_{suffix++}";

        string fullPath = Path.Combine(absDir, candidate + ".bytes");
        using (LocalDatabase db = LocalDatabase.Open(fullPath, new LocalDatabaseOptions
        {
            EnableWal = false,
            Encryption = encryption,
        }))
        {
            db.UserVersion = 1;
            db.Execute("CREATE TABLE IF NOT EXISTS _xengine_meta (key TEXT PRIMARY KEY, value TEXT);");
            db.Execute("INSERT OR REPLACE INTO _xengine_meta (key, value) VALUES ('created_utc', ?);", DateTime.UtcNow.ToString("O"));
        }

        EditorAssetBackend.Instance?.RefreshAll();
        return fullPath;
    }

    public static string ExportTableToCsv(SqlResultTable table)
    {
        var sb = new StringBuilder();
        for (int c = 0; c < table.ColumnCount; c++)
        {
            if (c > 0) sb.Append(',');
            sb.Append(EscapeCsv(table.Columns[c]));
        }
        sb.AppendLine();

        for (int r = 0; r < table.RowCount; r++)
        {
            SqlRow row = table.Rows[r];
            for (int c = 0; c < table.ColumnCount; c++)
            {
                if (c > 0) sb.Append(',');
                SqlValue val = row[c];
                sb.Append(val.IsNull ? string.Empty : EscapeCsv(val.AsString()));
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string ExportTableToJson(SqlResultTable table)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartArray();
            for (int r = 0; r < table.RowCount; r++)
            {
                SqlRow row = table.Rows[r];
                writer.WriteStartObject();
                for (int c = 0; c < table.ColumnCount; c++)
                {
                    string col = table.Columns[c];
                    SqlValue val = row[c];
                    switch (val.Kind)
                    {
                        case SqlValueKind.Null:
                            writer.WriteNull(col);
                            break;
                        case SqlValueKind.Integer:
                            writer.WriteNumber(col, val.AsInt64());
                            break;
                        case SqlValueKind.Real:
                            writer.WriteNumber(col, val.AsDouble());
                            break;
                        case SqlValueKind.Blob:
                            byte[]? bytes = val.AsBytes();
                            writer.WriteString(col, bytes == null ? string.Empty : Convert.ToBase64String(bytes));
                            break;
                        default:
                            writer.WriteString(col, val.AsString());
                            break;
                    }
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static bool TryLocatePackage(out string packageRoot, List<string>? errors = null)
    {
        packageRoot = string.Empty;
        var candidateRoots = new List<string>();

        Projects.Project? project = Projects.Project.Current;
        if (project != null)
        {
            string dir = Path.GetFullPath(project.RootPath);
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
            {
                candidateRoots.Add(dir);
                dir = Path.GetDirectoryName(dir)!;
            }
        }

        string? asmDir = Path.GetDirectoryName(typeof(LocalSqlEditorUtil).Assembly.Location);
        for (string? d = asmDir; !string.IsNullOrEmpty(d) && d.Length > 3; d = Path.GetDirectoryName(d))
            candidateRoots.Add(d);

        for (int i = 0; i < candidateRoots.Count; i++)
        {
            string candidate = Path.Combine(candidateRoots[i], "Packages", "com.xengine.localsql");
            if (Directory.Exists(candidate))
            {
                packageRoot = candidate;
                return true;
            }
        }

        errors?.Add("com.xengine.localsql package root not found near project or editor.");
        return false;
    }

    public static string ComputeSha256(string filePath)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(filePath))).ToLowerInvariant();

    public static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "NewDatabase";

        Span<char> buffer = stackalloc char[Math.Min(name.Length, 128)];
        int w = 0;
        for (int i = 0; i < name.Length && w < buffer.Length; i++)
        {
            char c = name[i];
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
                buffer[w++] = c;
            else if (char.IsWhiteSpace(c))
                buffer[w++] = '_';
        }
        return w == 0 ? "NewDatabase" : new string(buffer.Slice(0, w));
    }

    private static string EscapeCsv(string value)
    {
        if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
            return value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
