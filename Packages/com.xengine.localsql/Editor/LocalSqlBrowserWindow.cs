// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.LocalSql.Editor;

/// <summary>
/// Native OrigamiUI workbench for inspecting plaintext or encrypted SQLite3MultipleCiphers databases,
/// browsing schemas and paginated rows, running SQL/FTS5 queries, converting plaintext to encrypted,
/// rotating keys, and exporting CSV/JSON.
/// </summary>
public sealed class LocalSqlBrowserWindow : DockPanel, IScriptReloadCleanup
{
    private const int PageSize = 50;

    private string _dbPath = string.Empty;
    private string _passphrase = string.Empty;
    private string _exportPath = string.Empty;
    private string _exportPassphrase = string.Empty;
    private string _sqlQuery = "SELECT * FROM sqlite_master;";
    private string _statusMessage = "Enter a database path (.db / .bytes) and click Open.";
    private int _cipherIndex = 3; // SqlCipherAlgorithm.ChaCha20
    private int _activeTab;       // 0 = Rows, 1 = Schema, 2 = SQL Console, 3 = Security & Tools
    private int _pageIndex;

    private LocalDatabase? _db;
    private readonly List<string> _tables = new();
    private string _selectedTable = string.Empty;
    private SqlResultTable? _currentTableData;
    private SqlResultTable? _schemaData;
    private SqlResultTable? _consoleResult;
    private string _lastElapsedText = string.Empty;

    private static readonly SqlCipherAlgorithm[] s_ciphers =
    {
        SqlCipherAlgorithm.Default,
        SqlCipherAlgorithm.Aes128Cbc,
        SqlCipherAlgorithm.Aes256Cbc,
        SqlCipherAlgorithm.ChaCha20,
        SqlCipherAlgorithm.SqlCipher,
        SqlCipherAlgorithm.Ascon128,
        SqlCipherAlgorithm.Aegis,
        SqlCipherAlgorithm.Aes256Gcm,
    };

    public override string Title => "LocalSql Browser";

    public void LoadPath(string path)
    {
        _dbPath = path ?? string.Empty;
        if (File.Exists(_dbPath))
            TryOpenDatabase();
    }

    public void OnScriptReloadCleanup()
    {
        CloseDatabase();
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        using (paper.Column("lsql_win_root").Size(width, height).Padding(10, 10, 10, 10).RowBetween(8).Enter())
        {
            DrawConnectionBar(paper);
            DrawTabBar(paper);

            Origami.Label(paper, "lsql_win_status", _statusMessage).Show();

            switch (_activeTab)
            {
                case 0:
                    DrawRowsTab(paper);
                    break;
                case 1:
                    DrawSchemaTab(paper);
                    break;
                case 2:
                    DrawConsoleTab(paper);
                    break;
                default:
                    DrawSecurityTab(paper);
                    break;
            }
        }
    }

    private void DrawConnectionBar(Paper paper)
    {
        using (paper.Row("lsql_conn_row1").Height(32).ColBetween(6).Enter())
        {
            Origami.Label(paper, "lsql_path_lbl", "DB Path:").Show();
            Origami.TextField(paper, "lsql_path_in", _dbPath, v => _dbPath = v ?? string.Empty).Show();
            Origami.Button(paper, "lsql_btn_open", "Open", TryOpenDatabase).Show();
            Origami.Button(paper, "lsql_btn_close", "Close", CloseDatabase).Show();
        }
        using (paper.Row("lsql_conn_row2").Height(32).ColBetween(6).Enter())
        {
            Origami.Label(paper, "lsql_pw_lbl", "Passphrase:").Show();
            Origami.TextField(paper, "lsql_pw_in", _passphrase, v => _passphrase = v ?? string.Empty).Show();
            Origami.Button(paper, "lsql_btn_cipher", $"Cipher: {s_ciphers[_cipherIndex]}", () =>
            {
                _cipherIndex = (_cipherIndex + 1) % s_ciphers.Length;
            }).Show();
            Origami.Button(paper, "lsql_btn_refresh", "Refresh", RefreshTables).Show();
        }
    }

    private void DrawTabBar(Paper paper)
    {
        using (paper.Row("lsql_tabs").Height(32).ColBetween(6).Enter())
        {
            Origami.Button(paper, "lsql_t0", _activeTab == 0 ? "[Rows]" : "Rows", () => _activeTab = 0).Show();
            Origami.Button(paper, "lsql_t1", _activeTab == 1 ? "[Schema]" : "Schema", () =>
            {
                _activeTab = 1;
                LoadSelectedSchema();
            }).Show();
            Origami.Button(paper, "lsql_t2", _activeTab == 2 ? "[SQL Console]" : "SQL Console", () => _activeTab = 2).Show();
            Origami.Button(paper, "lsql_t3", _activeTab == 3 ? "[Security & Tools]" : "Security & Tools", () => _activeTab = 3).Show();
        }
    }

    private void DrawRowsTab(Paper paper)
    {
        if (_db == null || !_db.IsOpen)
        {
            Origami.Label(paper, "lsql_rows_closed", "No database open.").Show();
            return;
        }

        using (paper.Row("lsql_tbl_bar").Height(32).ColBetween(4).Enter())
        {
            Origami.Label(paper, "lsql_tbl_lbl", $"Tables ({_tables.Count}):").Show();
            int showCount = Math.Min(_tables.Count, 8);
            for (int i = 0; i < showCount; i++)
            {
                string tableName = _tables[i];
                bool selected = string.Equals(_selectedTable, tableName, StringComparison.OrdinalIgnoreCase);
                Origami.Button(paper, $"lsql_tbl_{i}", selected ? $"[{tableName}]" : tableName, () =>
                {
                    _selectedTable = tableName;
                    _pageIndex = 0;
                    LoadSelectedTableRows();
                }).Show();
            }
        }

        using (paper.Row("lsql_page_bar").Height(30).ColBetween(6).Enter())
        {
            Origami.Button(paper, "lsql_prev", "< Prev", () =>
            {
                if (_pageIndex > 0)
                {
                    _pageIndex--;
                    LoadSelectedTableRows();
                }
            }).Show();
            Origami.Label(paper, "lsql_pg_lbl", $"Page {_pageIndex + 1} (page size {PageSize})").Show();
            Origami.Button(paper, "lsql_next", "Next >", () =>
            {
                if (_currentTableData != null && _currentTableData.RowCount == PageSize)
                {
                    _pageIndex++;
                    LoadSelectedTableRows();
                }
            }).Show();
        }

        DrawResultPreview(paper, "lsql_rows_grid", _currentTableData);
    }

    private void DrawSchemaTab(Paper paper)
    {
        if (_db == null || !_db.IsOpen)
        {
            Origami.Label(paper, "lsql_sch_closed", "No database open.").Show();
            return;
        }
        Origami.Header(paper, "lsql_sch_hdr", $"Schema: {_selectedTable} (user_version={_db.UserVersion})").Underline().Show();
        DrawResultPreview(paper, "lsql_sch_grid", _schemaData);
    }

    private void DrawConsoleTab(Paper paper)
    {
        if (_db == null || !_db.IsOpen)
        {
            Origami.Label(paper, "lsql_con_closed", "No database open.").Show();
            return;
        }
        using (paper.Row("lsql_con_bar").Height(32).ColBetween(6).Enter())
        {
            Origami.TextField(paper, "lsql_sql_in", _sqlQuery, v => _sqlQuery = v ?? string.Empty).Show();
            Origami.Button(paper, "lsql_sql_run", "Execute", RunConsoleSql).Show();
        }
        if (!string.IsNullOrEmpty(_lastElapsedText))
            Origami.Label(paper, "lsql_sql_time", _lastElapsedText).Show();

        DrawResultPreview(paper, "lsql_con_grid", _consoleResult);
    }

    private void DrawSecurityTab(Paper paper)
    {
        if (_db == null || !_db.IsOpen)
        {
            Origami.Label(paper, "lsql_sec_closed", "Open a database to manage encryption and maintenance.").Show();
            return;
        }

        Origami.Header(paper, "lsql_sec_hdr", "Whole-Database Encryption & Maintenance").Underline().Show();
        Origami.Label(paper, "lsql_sec_ver", $"Engine: SQLite {_db.LibraryVersion} / {_db.CipherVersion}").Show();

        using (paper.Row("lsql_sec_exp1").Height(32).ColBetween(6).Enter())
        {
            Origami.Label(paper, "lsql_exp_lbl", "Target Path:").Show();
            Origami.TextField(paper, "lsql_exp_in", _exportPath, v => _exportPath = v ?? string.Empty).Show();
        }
        using (paper.Row("lsql_sec_exp2").Height(32).ColBetween(6).Enter())
        {
            Origami.Label(paper, "lsql_epw_lbl", "New Passphrase:").Show();
            Origami.TextField(paper, "lsql_epw_in", _exportPassphrase, v => _exportPassphrase = v ?? string.Empty).Show();
        }

        using (paper.Row("lsql_sec_btns").Height(32).ColBetween(6).Enter())
        {
            Origami.Button(paper, "lsql_btn_export_enc", "Export Encrypted Copy", () =>
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(_exportPath))
                    {
                        Toasts.Warning("LocalSql", "Specify a target path.");
                        return;
                    }
                    SqlEncryptionOptions? enc = string.IsNullOrEmpty(_exportPassphrase)
                        ? null
                        : new SqlEncryptionOptions { Passphrase = _exportPassphrase, Algorithm = s_ciphers[_cipherIndex] };
                    _db.ExportEncrypted(_exportPath, enc);
                    _statusMessage = $"Exported to {_exportPath}";
                    Toasts.Success("LocalSql", "Database exported.");
                }
                catch (Exception ex)
                {
                    _statusMessage = "Export failed: " + ex.Message;
                    Toasts.Error("LocalSql", ex.Message);
                }
            }).Show();

            Origami.Button(paper, "lsql_btn_rekey", "Rekey Current DB", () =>
            {
                try
                {
                    SqlEncryptionOptions? next = string.IsNullOrEmpty(_exportPassphrase)
                        ? null
                        : new SqlEncryptionOptions { Passphrase = _exportPassphrase, Algorithm = s_ciphers[_cipherIndex] };
                    _db.Rekey(next);
                    _passphrase = _exportPassphrase;
                    _statusMessage = next == null ? "Database decrypted to plaintext." : $"Database rekeyed with {next.Algorithm}.";
                    Toasts.Success("LocalSql", _statusMessage);
                }
                catch (Exception ex)
                {
                    _statusMessage = "Rekey failed: " + ex.Message;
                    Toasts.Error("LocalSql", ex.Message);
                }
            }).Show();

            Origami.Button(paper, "lsql_btn_vacuum", "VACUUM", () =>
            {
                try
                {
                    _db.Vacuum();
                    _statusMessage = "VACUUM completed.";
                }
                catch (Exception ex) { _statusMessage = "VACUUM failed: " + ex.Message; }
            }).Show();

            Origami.Button(paper, "lsql_btn_ic", "Integrity Check", () =>
            {
                bool ok = _db.IntegrityCheck(out string details);
                _statusMessage = ok ? "Integrity check: OK" : "Integrity check FAILED: " + details;
            }).Show();
        }

        if (_currentTableData != null && !string.IsNullOrEmpty(_selectedTable))
        {
            using (paper.Row("lsql_data_exp").Height(32).ColBetween(6).Enter())
            {
                Origami.Button(paper, "lsql_csv", "Export Selected Table CSV", () => WriteTableExport(".csv", LocalSqlEditorUtil.ExportTableToCsv(_currentTableData))).Show();
                Origami.Button(paper, "lsql_json", "Export Selected Table JSON", () => WriteTableExport(".json", LocalSqlEditorUtil.ExportTableToJson(_currentTableData))).Show();
            }
        }
    }

    private void WriteTableExport(string ext, string content)
    {
        try
        {
            string baseDir = Path.GetDirectoryName(_dbPath) ?? ".";
            string outPath = Path.Combine(baseDir, $"{_selectedTable}_export{ext}");
            File.WriteAllText(outPath, content);
            _statusMessage = $"Wrote {outPath}";
            Toasts.Success("LocalSql", $"Exported {Path.GetFileName(outPath)}");
        }
        catch (Exception ex)
        {
            _statusMessage = "Export error: " + ex.Message;
        }
    }

    private static void DrawResultPreview(Paper paper, string idPrefix, SqlResultTable? table)
    {
        if (table == null)
        {
            Origami.Label(paper, idPrefix + "_empty", "(no results)").Show();
            return;
        }

        var headerSb = new System.Text.StringBuilder();
        for (int c = 0; c < table.ColumnCount; c++)
        {
            if (c > 0) headerSb.Append(" | ");
            headerSb.Append(table.Columns[c]);
        }
        Origami.Header(paper, idPrefix + "_hdr", headerSb.ToString()).Underline().Show();

        int maxRows = Math.Min(table.RowCount, 30);
        for (int r = 0; r < maxRows; r++)
        {
            SqlRow row = table.Rows[r];
            var sb = new System.Text.StringBuilder();
            for (int c = 0; c < table.ColumnCount; c++)
            {
                if (c > 0) sb.Append(" | ");
                SqlValue val = row[c];
                string text = val.IsNull ? "NULL" : (val.Kind == SqlValueKind.Blob ? $"<BLOB {val.AsBytes()?.Length ?? 0}B>" : val.AsString());
                if (text.Length > 64) text = text.Substring(0, 61) + "...";
                sb.Append(text);
            }
            Origami.Label(paper, $"{idPrefix}_r{r}", sb.ToString()).Show();
        }
    }

    private void TryOpenDatabase()
    {
        CloseDatabase();
        if (string.IsNullOrWhiteSpace(_dbPath))
        {
            _statusMessage = "Please enter a database file path.";
            return;
        }

        try
        {
            SqlEncryptionOptions? enc = string.IsNullOrEmpty(_passphrase)
                ? null
                : new SqlEncryptionOptions { Passphrase = _passphrase, Algorithm = s_ciphers[_cipherIndex] };

            _db = LocalDatabase.Open(_dbPath, new LocalDatabaseOptions
            {
                EnableWal = false,
                Encryption = enc,
            });
            _statusMessage = $"Opened {_dbPath} (SQLite {_db.LibraryVersion})";
            RefreshTables();
        }
        catch (Exception ex)
        {
            _statusMessage = "Open failed: " + ex.Message;
            Toasts.Error("LocalSql", ex.Message);
        }
    }

    private void CloseDatabase()
    {
        _db?.Dispose();
        _db = null;
        _tables.Clear();
        _selectedTable = string.Empty;
        _currentTableData = null;
        _schemaData = null;
        _consoleResult = null;
    }

    private void RefreshTables()
    {
        _tables.Clear();
        if (_db == null || !_db.IsOpen)
            return;

        List<string> found = _db.GetTableNames();
        for (int i = 0; i < found.Count; i++)
            _tables.Add(found[i]);

        if (_tables.Count > 0 && (string.IsNullOrEmpty(_selectedTable) || !_tables.Contains(_selectedTable)))
        {
            _selectedTable = _tables[0];
            _pageIndex = 0;
        }
        LoadSelectedTableRows();
        LoadSelectedSchema();
    }

    private void LoadSelectedTableRows()
    {
        if (_db == null || !_db.IsOpen || string.IsNullOrEmpty(_selectedTable))
        {
            _currentTableData = null;
            return;
        }
        try
        {
            int offset = _pageIndex * PageSize;
            _currentTableData = _db.QueryTable($"SELECT * FROM {LocalDatabase.QuoteIdentifier(_selectedTable)} LIMIT {PageSize} OFFSET {offset};");
        }
        catch (Exception ex)
        {
            _statusMessage = "Failed to load table rows: " + ex.Message;
            _currentTableData = null;
        }
    }

    private void LoadSelectedSchema()
    {
        if (_db == null || !_db.IsOpen || string.IsNullOrEmpty(_selectedTable))
        {
            _schemaData = null;
            return;
        }
        try
        {
            _schemaData = _db.QueryTable($"PRAGMA table_info({LocalDatabase.QuoteIdentifier(_selectedTable)});");
        }
        catch (Exception ex)
        {
            _statusMessage = "Failed to inspect schema: " + ex.Message;
            _schemaData = null;
        }
    }

    private void RunConsoleSql()
    {
        if (_db == null || !_db.IsOpen)
            return;

        var sw = Stopwatch.StartNew();
        try
        {
            string trimmed = _sqlQuery.TrimStart();
            bool returnsRows = trimmed.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("WITH", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("EXPLAIN", StringComparison.OrdinalIgnoreCase);

            if (returnsRows)
            {
                _consoleResult = _db.QueryTable(_sqlQuery);
                sw.Stop();
                _lastElapsedText = $"{_consoleResult.RowCount} row(s) in {sw.Elapsed.TotalMilliseconds:F2} ms";
            }
            else
            {
                SqlExecutionResult res = _db.Execute(_sqlQuery);
                sw.Stop();
                _consoleResult = null;
                _lastElapsedText = $"Affected {res.AffectedRows} row(s) in {sw.Elapsed.TotalMilliseconds:F2} ms";
                RefreshTables();
            }
            _statusMessage = "Query succeeded.";
        }
        catch (Exception ex)
        {
            sw.Stop();
            _statusMessage = "SQL error: " + ex.Message;
            _lastElapsedText = $"Failed in {sw.Elapsed.TotalMilliseconds:F2} ms";
        }
    }
}
