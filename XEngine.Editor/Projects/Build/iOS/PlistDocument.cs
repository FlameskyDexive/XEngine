// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace XEngine.Editor.Build.iOS;

/// <summary>Base element in an Apple XML Property List (<c>Info.plist</c>, <c>PrivacyInfo.xcprivacy</c>).</summary>
public abstract class PlistElement
{
    public string AsString() => this is PlistElementString s ? s.Value : string.Empty;
    public int AsInteger() => this is PlistElementInteger i ? i.Value : 0;
    public bool AsBoolean() => this is PlistElementBoolean b && b.Value;
    public PlistElementDict? AsDict() => this as PlistElementDict;
    public PlistElementArray? AsArray() => this as PlistElementArray;
}

public sealed class PlistElementString : PlistElement
{
    public string Value { get; set; }
    public PlistElementString(string value) => Value = value ?? string.Empty;
}

public sealed class PlistElementInteger : PlistElement
{
    public int Value { get; set; }
    public PlistElementInteger(int value) => Value = value;
}

public sealed class PlistElementBoolean : PlistElement
{
    public bool Value { get; set; }
    public PlistElementBoolean(bool value) => Value = value;
}

public sealed class PlistElementArray : PlistElement
{
    public List<PlistElement> Values { get; } = new();

    public void AddString(string val) => Values.Add(new PlistElementString(val));
    public void AddInteger(int val) => Values.Add(new PlistElementInteger(val));
    public void AddBoolean(bool val) => Values.Add(new PlistElementBoolean(val));
    public PlistElementDict AddDict() { var d = new PlistElementDict(); Values.Add(d); return d; }
    public PlistElementArray AddArray() { var a = new PlistElementArray(); Values.Add(a); return a; }
}

public sealed class PlistElementDict : PlistElement
{
    public Dictionary<string, PlistElement> Values { get; } = new(StringComparer.Ordinal);

    public PlistElement? this[string key]
    {
        get => Values.TryGetValue(key, out var v) ? v : null;
        set
        {
            if (value == null) Values.Remove(key);
            else Values[key] = value;
        }
    }

    public void SetString(string key, string val) => Values[key] = new PlistElementString(val);
    public void SetInteger(string key, int val) => Values[key] = new PlistElementInteger(val);
    public void SetBoolean(string key, bool val) => Values[key] = new PlistElementBoolean(val);
    public PlistElementDict CreateDict(string key) { var d = new PlistElementDict(); Values[key] = d; return d; }
    public PlistElementArray CreateArray(string key) { var a = new PlistElementArray(); Values[key] = a; return a; }
}

/// <summary>
/// Pure-C# Apple XML Property List (<c>.plist</c> / <c>.xcprivacy</c>) document model for
/// <see cref="IPostGenerateIosProject"/> callbacks.
/// </summary>
public sealed class PlistDocument
{
    public PlistElementDict Root { get; private set; } = new();

    public void ReadFromFile(string path) => ReadFromString(File.ReadAllText(path));

    public void ReadFromString(string xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
        using var sr = new StringReader(xml);
        using var xr = XmlReader.Create(sr, settings);
        XDocument doc = XDocument.Load(xr);
        XElement? dictEl = doc.Root?.Element("dict");
        Root = dictEl != null ? ReadDict(dictEl) : new PlistElementDict();
    }

    public void WriteToFile(string path) => File.WriteAllText(path, WriteToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    public string WriteToString()
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">");
        sb.AppendLine("<plist version=\"1.0\">");
        WriteElement(sb, Root, indent: 0);
        sb.AppendLine("</plist>");
        return sb.ToString();
    }

    private static PlistElementDict ReadDict(XElement el)
    {
        var dict = new PlistElementDict();
        var children = new List<XElement>(el.Elements());
        for (int i = 0; i + 1 < children.Count; i += 2)
        {
            if (children[i].Name.LocalName != "key") continue;
            string key = children[i].Value;
            PlistElement? val = ReadElement(children[i + 1]);
            if (val != null) dict.Values[key] = val;
        }
        return dict;
    }

    private static PlistElement? ReadElement(XElement el) => el.Name.LocalName switch
    {
        "string" => new PlistElementString(el.Value),
        "integer" => new PlistElementInteger(int.TryParse(el.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0),
        "true" => new PlistElementBoolean(true),
        "false" => new PlistElementBoolean(false),
        "dict" => ReadDict(el),
        "array" => ReadArray(el),
        _ => null,
    };

    private static PlistElementArray ReadArray(XElement el)
    {
        var arr = new PlistElementArray();
        foreach (XElement child in el.Elements())
        {
            PlistElement? elem = ReadElement(child);
            if (elem != null) arr.Values.Add(elem);
        }
        return arr;
    }

    private static void WriteElement(StringBuilder sb, PlistElement element, int indent)
    {
        string pad = new string(' ', indent * 2);
        switch (element)
        {
            case PlistElementString s:
                sb.Append(pad).Append("<string>").Append(EscapeXml(s.Value)).AppendLine("</string>");
                break;
            case PlistElementInteger i:
                sb.Append(pad).Append("<integer>").Append(i.Value.ToString(CultureInfo.InvariantCulture)).AppendLine("</integer>");
                break;
            case PlistElementBoolean b:
                sb.Append(pad).AppendLine(b.Value ? "<true/>" : "<false/>");
                break;
            case PlistElementDict d:
                sb.Append(pad).AppendLine("<dict>");
                foreach (var kv in d.Values)
                {
                    sb.Append(pad).Append("  <key>").Append(EscapeXml(kv.Key)).AppendLine("</key>");
                    WriteElement(sb, kv.Value, indent + 1);
                }
                sb.Append(pad).AppendLine("</dict>");
                break;
            case PlistElementArray a:
                sb.Append(pad).AppendLine("<array>");
                for (int idx = 0; idx < a.Values.Count; idx++)
                    WriteElement(sb, a.Values[idx], indent + 1);
                sb.Append(pad).AppendLine("</array>");
                break;
        }
    }

    private static string EscapeXml(string s) => s
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;");
}
