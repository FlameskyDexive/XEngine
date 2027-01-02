// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace XEngine.Ai.Host.ConfigExport;

internal sealed record XlsxRow(int RowNumber, Dictionary<int, string> Cells)
{
    public string GetCell(int colIndex)
        => Cells.TryGetValue(colIndex, out string? value) ? value : string.Empty;
}

internal sealed record XlsxSheet(string Name, IReadOnlyList<XlsxRow> Rows);

/// <summary>
/// Minimal zero-dependency OpenXML (.xlsx) reader and writer built strictly on BCL ZipArchive + XDocument.
/// </summary>
internal static class XlsxWorkbook
{
    private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static IReadOnlyList<XlsxSheet> ReadWorkbook(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Excel workbook not found: '{path}'.", path);

        using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        List<string> sharedStrings = ReadSharedStrings(zip);
        Dictionary<string, string> relTargets = ReadRelationships(zip, "xl/_rels/workbook.xml.rels");

        XDocument wbDoc = LoadXml(zip, "xl/workbook.xml")
            ?? throw new InvalidDataException($"Invalid .xlsx archive (missing xl/workbook.xml): '{path}'.");

        var sheets = new List<XlsxSheet>();
        foreach (XElement sheetEl in wbDoc.Descendants(MainNs + "sheet"))
        {
            string name = (string?)sheetEl.Attribute("name") ?? string.Empty;
            string? rId = (string?)sheetEl.Attribute(RelNs + "id");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(rId))
                continue;
            if (!relTargets.TryGetValue(rId, out string? target))
                continue;

            string entryPath = NormalizeZipPath("xl", target);
            XDocument? sheetDoc = LoadXml(zip, entryPath);
            if (sheetDoc == null)
                continue;

            sheets.Add(new XlsxSheet(name, ParseSheetRows(sheetDoc, sharedStrings)));
        }

        return sheets;
    }

    /// <summary>Writes a deterministic OpenXML .xlsx workbook using inline strings (no shared-string table needed).</summary>
    public static void WriteWorkbook(string path, IReadOnlyList<(string Name, string[][] Rows)> sheets)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXmlEntry(zip, "[Content_Types].xml", BuildContentTypes(sheets.Count));
            WriteXmlEntry(zip, "_rels/.rels", BuildRootRels());
            WriteXmlEntry(zip, "xl/workbook.xml", BuildWorkbookXml(sheets));
            WriteXmlEntry(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRels(sheets.Count));

            for (int i = 0; i < sheets.Count; i++)
                WriteXmlEntry(zip, $"xl/worksheets/sheet{i + 1}.xml", BuildSheetXml(sheets[i].Rows));
        }

        File.WriteAllBytes(path, ms.ToArray());
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var result = new List<string>();
        XDocument? doc = LoadXml(zip, "xl/sharedStrings.xml");
        if (doc == null)
            return result;

        foreach (XElement si in doc.Descendants(MainNs + "si"))
        {
            var sb = new StringBuilder();
            foreach (XElement t in si.Descendants(MainNs + "t"))
                sb.Append(t.Value);
            result.Add(sb.ToString());
        }
        return result;
    }

    private static Dictionary<string, string> ReadRelationships(ZipArchive zip, string relsPath)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        XDocument? doc = LoadXml(zip, relsPath);
        if (doc == null)
            return map;

        foreach (XElement rel in doc.Descendants(PkgRelNs + "Relationship"))
        {
            string? id = (string?)rel.Attribute("Id");
            string? target = (string?)rel.Attribute("Target");
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                map[id] = target;
        }
        return map;
    }

    private static List<XlsxRow> ParseSheetRows(XDocument sheetDoc, List<string> sharedStrings)
    {
        var rows = new List<XlsxRow>();
        int fallbackRow = 0;

        foreach (XElement rowEl in sheetDoc.Descendants(MainNs + "row"))
        {
            fallbackRow++;
            string? rowAttr = (string?)rowEl.Attribute("r");
            int rowNumber = int.TryParse(rowAttr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedRow)
                ? parsedRow
                : fallbackRow;
            fallbackRow = rowNumber;

            var cells = new Dictionary<int, string>();
            int nextCol = 0;
            bool anyNonEmpty = false;

            foreach (XElement c in rowEl.Elements(MainNs + "c"))
            {
                string? refAttr = (string?)c.Attribute("r");
                int colIndex = !string.IsNullOrEmpty(refAttr) ? ParseColumnIndex(refAttr) : nextCol;
                nextCol = colIndex + 1;

                string value = ReadCellValue(c, sharedStrings);
                if (value.Length > 0)
                {
                    cells[colIndex] = value;
                    anyNonEmpty = true;
                }
            }

            if (anyNonEmpty)
                rows.Add(new XlsxRow(rowNumber, cells));
        }

        return rows;
    }

    private static string ReadCellValue(XElement cell, List<string> sharedStrings)
    {
        string type = (string?)cell.Attribute("t") ?? string.Empty;
        if (type == "inlineStr")
        {
            XElement? isEl = cell.Element(MainNs + "is");
            if (isEl == null) return string.Empty;
            var sb = new StringBuilder();
            foreach (XElement t in isEl.Descendants(MainNs + "t"))
                sb.Append(t.Value);
            return sb.ToString();
        }

        XElement? v = cell.Element(MainNs + "v");
        if (v == null)
            return string.Empty;

        string raw = v.Value;
        return type switch
        {
            "s" => int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                   && idx >= 0 && idx < sharedStrings.Count
                ? sharedStrings[idx]
                : string.Empty,
            "b" => raw == "1" ? "true" : "false",
            _ => raw,
        };
    }

    private static int ParseColumnIndex(string cellRef)
    {
        int col = 0;
        for (int i = 0; i < cellRef.Length; i++)
        {
            char ch = cellRef[i];
            if (ch >= 'A' && ch <= 'Z')
                col = col * 26 + (ch - 'A' + 1);
            else if (ch >= 'a' && ch <= 'z')
                col = col * 26 + (ch - 'a' + 1);
            else
                break;
        }
        return Math.Max(0, col - 1);
    }

    private static string FormatColumnName(int colIndex)
    {
        int n = colIndex + 1;
        var chars = new Stack<char>();
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            chars.Push((char)('A' + rem));
            n = (n - 1) / 26;
        }
        return new string(chars.ToArray());
    }

    private static string NormalizeZipPath(string baseDir, string target)
    {
        string normalized = target.Replace('\\', '/');
        if (normalized.StartsWith('/'))
            return normalized.TrimStart('/');
        return baseDir.TrimEnd('/') + "/" + normalized;
    }

    private static XDocument? LoadXml(ZipArchive zip, string entryPath)
    {
        ZipArchiveEntry? entry = zip.GetEntry(entryPath);
        if (entry == null)
        {
            foreach (ZipArchiveEntry candidate in zip.Entries)
            {
                if (string.Equals(candidate.FullName.Replace('\\', '/'), entryPath, StringComparison.OrdinalIgnoreCase))
                {
                    entry = candidate;
                    break;
                }
            }
        }
        if (entry == null)
            return null;

        using Stream stream = entry.Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static void WriteXmlEntry(ZipArchive zip, string entryName, XDocument doc)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using Stream stream = entry.Open();
        var settings = new XmlWriterSettings
        {
            Encoding = Utf8NoBom,
            Indent = false,
            OmitXmlDeclaration = false,
            NewLineChars = "\n",
        };
        using var writer = XmlWriter.Create(stream, settings);
        doc.Save(writer);
    }

    private static XDocument BuildContentTypes(int sheetCount)
    {
        var types = new XElement(ContentTypesNs + "Types",
            new XElement(ContentTypesNs + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ContentTypesNs + "Default", new XAttribute("Extension", "xml"),
                new XAttribute("ContentType", "application/xml")),
            new XElement(ContentTypesNs + "Override", new XAttribute("PartName", "/xl/workbook.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")));

        for (int i = 1; i <= sheetCount; i++)
        {
            types.Add(new XElement(ContentTypesNs + "Override",
                new XAttribute("PartName", $"/xl/worksheets/sheet{i}.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
        }

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), types);
    }

    private static XDocument BuildRootRels()
        => new(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(PkgRelNs + "Relationships",
                new XElement(PkgRelNs + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "xl/workbook.xml"))));

    private static XDocument BuildWorkbookXml(IReadOnlyList<(string Name, string[][] Rows)> sheets)
    {
        var sheetsEl = new XElement(MainNs + "sheets");
        for (int i = 0; i < sheets.Count; i++)
        {
            sheetsEl.Add(new XElement(MainNs + "sheet",
                new XAttribute("name", sheets[i].Name),
                new XAttribute("sheetId", (i + 1).ToString(CultureInfo.InvariantCulture)),
                new XAttribute(RelNs + "id", $"rId{i + 1}")));
        }

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(MainNs + "workbook",
                new XAttribute(XNamespace.Xmlns + "r", RelNs.NamespaceName),
                sheetsEl));
    }

    private static XDocument BuildWorkbookRels(int sheetCount)
    {
        var rels = new XElement(PkgRelNs + "Relationships");
        for (int i = 1; i <= sheetCount; i++)
        {
            rels.Add(new XElement(PkgRelNs + "Relationship",
                new XAttribute("Id", $"rId{i}"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", $"worksheets/sheet{i}.xml")));
        }
        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), rels);
    }

    private static XDocument BuildSheetXml(string[][] rows)
    {
        var sheetData = new XElement(MainNs + "sheetData");
        for (int r = 0; r < rows.Length; r++)
        {
            string[] rowVals = rows[r];
            var rowEl = new XElement(MainNs + "row",
                new XAttribute("r", (r + 1).ToString(CultureInfo.InvariantCulture)));
            for (int c = 0; c < rowVals.Length; c++)
            {
                string cellText = rowVals[c] ?? string.Empty;
                if (cellText.Length == 0) continue;
                string cellRef = FormatColumnName(c) + (r + 1).ToString(CultureInfo.InvariantCulture);
                rowEl.Add(new XElement(MainNs + "c",
                    new XAttribute("r", cellRef),
                    new XAttribute("t", "inlineStr"),
                    new XElement(MainNs + "is",
                        new XElement(MainNs + "t",
                            new XAttribute(XNamespace.Xml + "space", "preserve"),
                            cellText))));
            }
            sheetData.Add(rowEl);
        }

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(MainNs + "worksheet", sheetData));
    }
}
