// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Text.Json;
using XEngine.Editor.Projects.Settings;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.LocalSql.Editor;

/// <summary>Project Settings page summarizing SQLite3 Multiple Ciphers native binary status.</summary>
[ProjectSettings("LocalSql", icon: "\uf1c0", order: 240, exportToBuild: false)]
public sealed class LocalSqlProjectSettings : ProjectSettingsBase
{
    public override void OnGUI(Paper paper, float width)
    {
        Origami.Header(paper, "lsql_ps_hdr", "Local SQL Storage (SQLite3 Multiple Ciphers)").Underline().Show();
        Origami.Label(paper, "lsql_ps_desc",
            "Cross-platform SQLite3 local storage with whole-database encryption (ChaCha20-Poly1305 default, zero OpenSSL dependency), .bytes template deployment, dual-track ORM, migrations, and typed KV.").Show();

        if (LocalSqlEditorUtil.TryLocatePackage(out string packageRoot))
        {
            string manifestPath = Path.Combine(packageRoot, "Native", "native-manifest.json");
            if (File.Exists(manifestPath))
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                    string mcVer = doc.RootElement.TryGetProperty("sqlite3mcVersion", out JsonElement mcEl) ? mcEl.GetString() ?? "?" : "?";
                    string sqlVer = doc.RootElement.TryGetProperty("sqliteVersion", out JsonElement sEl) ? sEl.GetString() ?? "?" : "?";
                    Origami.Label(paper, "lsql_ps_ver", $"Bundled Native Engine: SQLite3MC {mcVer} / SQLite {sqlVer}").Show();

                    if (doc.RootElement.TryGetProperty("platforms", out JsonElement platforms) && platforms.ValueKind == JsonValueKind.Object)
                    {
                        Origami.Header(paper, "lsql_ps_plat", "Verified Native Plugins").Underline().Show();
                        foreach (JsonProperty prop in platforms.EnumerateObject())
                        {
                            string libRel = prop.Value.TryGetProperty("library", out JsonElement libEl) ? libEl.GetString() ?? "" : "";
                            string expectedSha = prop.Value.TryGetProperty("sha256", out JsonElement shaEl) ? shaEl.GetString() ?? "" : "";
                            string abs = Path.Combine(packageRoot, libRel.Replace('/', Path.DirectorySeparatorChar));
                            string state = !File.Exists(abs)
                                ? "MISSING"
                                : string.Equals(LocalSqlEditorUtil.ComputeSha256(abs), expectedSha, StringComparison.OrdinalIgnoreCase)
                                    ? "OK"
                                    : "HASH MISMATCH";
                            Origami.Label(paper, "lsql_ps_p_" + prop.Name, $"{prop.Name}: {state} ({libRel})").Show();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Origami.Label(paper, "lsql_ps_err", "Manifest read error: " + ex.Message).Show();
                }
            }
            else
            {
                Origami.Label(paper, "lsql_ps_nomf", "Native/native-manifest.json not found.").Show();
            }
        }
        else
        {
            Origami.Label(paper, "lsql_ps_noroot", "Package root could not be located.").Show();
        }

        using (paper.Row("lsql_ps_tools").Height(32).ColBetween(6).Enter())
        {
            Origami.Button(paper, "lsql_ps_open", "Open Database Browser", () => LocalSqlEditorUtil.OpenBrowser()).Show();
        }
    }
}
