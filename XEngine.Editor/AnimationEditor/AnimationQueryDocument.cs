using System;
using System.Collections.Generic;
using System.Text;

namespace XEngine.Editor.AnimationEditor;

/// <summary>Ordered UI state, distinct from the Animation filter's category lists.</summary>
internal sealed class AnimationQueryDocument
{
    internal sealed class Block
    {
        internal readonly long Id;
        internal readonly AnimationSearchQuery.TermKind Kind;
        internal string Value;
        internal bool Quoted, Enabled = true;
        internal Block(long id, AnimationSearchQuery.TermKind kind, string value, bool quoted)
        { Id = id; Kind = kind; Value = value; Quoted = quoted; }
    }

    internal readonly List<Block> Blocks = new();
    internal string Raw { get; private set; } = "";
    internal string Tail { get; private set; } = "";
    internal int Revision { get; private set; }
    private long _nextId;
    private static readonly char[] QuoteCharacters = { ' ', '/', '*' };

    internal void SetRaw(string raw, AnimationSearchQuery query)
    {
        if (Raw == raw) return;
        Raw = raw; Revision++; Blocks.Clear(); Tail = "";
        if (query.IsTruncated) { Tail = raw; return; }
        var terms = Parse(raw);
        if (HasOverflow(raw, terms)) { Tail = raw; return; }
        int tailStart = raw.Length;
        for (int i = terms.Count - 1; i >= 0; i--)
        {
            var term = terms[i];
            if ((term.Kind == AnimationSearchQuery.TermKind.Name && !term.Quoted) || !term.Complete
                || (!term.Quoted && term.Value.Length == 0)) tailStart = term.Start;
            else break;
        }
        for (int i = 0; i < terms.Count; i++)
        {
            var term = terms[i]; if (term.Start >= tailStart) break;
            Blocks.Add(new(++_nextId, term.Kind, term.Value, term.Quoted));
        }
        Tail = tailStart < raw.Length ? raw[tailStart..] : terms.Count == 0 ? raw : "";
    }

    // The installed generic QueryBuilder and the Animation consumer are separate parsers.
    // Quote scanning is bounded to this token; only the downstream filter keeps the a21 quirk.
    private static List<AnimationSearchQuery.Term> Parse(string raw)
    {
        var terms = new List<AnimationSearchQuery.Term>();
        for (int start = 0; start < raw.Length && terms.Count < AnimationSearchQuery.MaxTerms;)
        {
            while (start < raw.Length && char.IsWhiteSpace(raw[start])) start++;
            if (start == raw.Length) break;
            int end = start; bool quoted = false, inside = false;
            while (end < raw.Length)
            {
                char c = raw[end];
                if (c == '"') { quoted = true; inside = !inside; }
                if (!inside && char.IsWhiteSpace(c)) break;
                end++;
                // Preserve a single space after the assignment as one typed token.
                if (c == '=' && end < raw.Length && raw[end] == ' ') end++;
            }
            string token = raw[start..end];
            if (token.StartsWith("animation:", StringComparison.Ordinal)) token = token[10..];
            int offset = token.StartsWith("t=", StringComparison.OrdinalIgnoreCase) ? 2 : token.StartsWith("type=", StringComparison.OrdinalIgnoreCase) ? 5 : 0;
            var kind = AnimationSearchQuery.TermKind.Type;
            if (offset == 0)
            {
                offset = token.StartsWith("p=", StringComparison.Ordinal) ? 2 : token.StartsWith("property=", StringComparison.Ordinal) ? 9 : 0;
                kind = offset == 0 ? AnimationSearchQuery.TermKind.Name : AnimationSearchQuery.TermKind.Property;
            }
            string value = token[offset..]; if (offset > 0 && value.StartsWith(' ')) value = value[1..];
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
            terms.Add(new(kind, value, start, end - start, quoted, !inside)); start = end;
        }
        return terms;
    }

    private static bool HasOverflow(string raw, List<AnimationSearchQuery.Term> terms)
    {
        if (terms.Count < AnimationSearchQuery.MaxTerms) return false;
        int end = terms[^1].Start + terms[^1].Length;
        for (int i = end; i < raw.Length; i++) if (!char.IsWhiteSpace(raw[i])) return true;
        return false;
    }

    internal Block? Find(long id)
    {
        for (int i = 0; i < Blocks.Count; i++) if (Blocks[i].Id == id) return Blocks[i];
        return null;
    }

    internal bool Edit(long id, string value, int revision)
    {
        if (revision != Revision || Find(id) is not { } block || value.Length > AnimationSearchQuery.MaxLength) return false;
        if (block.Value == value) return false;
        string old = block.Value; block.Value = value;
        if (!Build()) { block.Value = old; return false; }
        return true;
    }

    internal bool Remove(long id, int revision)
    {
        if (revision != Revision || Find(id) is not { } block) return false;
        int index = Blocks.IndexOf(block); Blocks.RemoveAt(index);
        if (!Build()) { Blocks.Insert(index, block); return false; }
        return true;
    }

    internal bool SetEnabled(long id, bool enabled, int revision)
    {
        if (revision != Revision || Find(id) is not { } block || block.Enabled == enabled) return false;
        block.Enabled = enabled;
        if (!Build()) { block.Enabled = !enabled; return false; }
        return true;
    }

    internal bool Duplicate(long id, int revision)
    {
        if (revision != Revision || Find(id) is not { } source || Blocks.Count >= AnimationSearchQuery.MaxTerms) return false;
        var copy = new Block(++_nextId, source.Kind, source.Value, source.Quoted) { Enabled = source.Enabled };
        int index = Blocks.IndexOf(source) + 1; Blocks.Insert(index, copy);
        if (!Build()) { Blocks.RemoveAt(index); return false; }
        return true;
    }

    internal bool Insert(AnimationSearchQuery.TermKind kind, string value, int revision)
    {
        if (revision != Revision || value.Length > AnimationSearchQuery.MaxLength || Blocks.Count >= AnimationSearchQuery.MaxTerms) return false;
        var block = new Block(++_nextId, kind, value, kind == AnimationSearchQuery.TermKind.Name);
        Blocks.Add(block); if (!Build()) { Blocks.RemoveAt(Blocks.Count - 1); return false; }
        return true;
    }

    internal bool SetTail(string tail, int revision)
    {
        if (revision != Revision || Tail == tail || tail.Length > AnimationSearchQuery.MaxLength) return false;
        string old = Tail; Tail = tail; if (!Build()) { Tail = old; return false; }
        return true;
    }

    internal bool CommitTail(int revision)
    {
        if (revision != Revision || Tail.Length == 0) return false;
        var terms = Parse(Tail);
        if (terms.Count == 0 || HasOverflow(Tail, terms) || Blocks.Count + terms.Count > AnimationSearchQuery.MaxTerms) return false;
        for (int i = 0; i < terms.Count; i++)
            if (!terms[i].Complete || terms[i].Value.Length == 0) return false;
        int count = Blocks.Count; string old = Tail;
        for (int i = 0; i < terms.Count; i++)
        {
            var term = terms[i];
            Blocks.Add(new(++_nextId, term.Kind, term.Value, term.Kind == AnimationSearchQuery.TermKind.Name || term.Quoted));
        }
        Tail = "";
        if (Build()) return true;
        Blocks.RemoveRange(count, Blocks.Count - count); Tail = old; return false;
    }

    internal bool Clear(int revision)
    {
        if (revision != Revision || (Blocks.Count == 0 && Raw.Length == 0)) return false;
        Blocks.Clear(); Tail = Raw = ""; Revision++; return true;
    }

    private bool Build()
    {
        var text = new StringBuilder();
        for (int i = 0; i < Blocks.Count; i++)
        {
            var block = Blocks[i]; if (!block.Enabled) continue;
            if (text.Length > 0) text.Append(' ');
            if (block.Kind == AnimationSearchQuery.TermKind.Type) text.Append("t=");
            else if (block.Kind == AnimationSearchQuery.TermKind.Property) text.Append("p=");
            text.Append(Escape(block.Value, block.Kind == AnimationSearchQuery.TermKind.Name && block.Quoted));
            if (text.Length > AnimationSearchQuery.MaxLength) return false;
        }
        if (Tail.Length > 0) { if (text.Length > 0) text.Append(' '); text.Append(Tail); }
        if (text.Length > AnimationSearchQuery.MaxLength) return false;
        string raw = text.ToString().Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ');
        var terms = Parse(raw);
        if (HasOverflow(raw, terms) || new AnimationSearchQuery(raw).IsTruncated) return false;
        Raw = raw; Revision++; return true;
    }

    internal static string Escape(string value, bool quotes = false)
    {
        if (value.Length == 0) return "\"\"";
        if (value[0] == '"' || value[^1] == '"') return value;
        return quotes || value.IndexOfAny(QuoteCharacters) >= 0 ? "\"" + value + "\"" : value;
    }
}
