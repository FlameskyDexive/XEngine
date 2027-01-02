// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Vector;

namespace XEngine.Scribe
{
    /// <summary>Strong text base direction hint.</summary>
    public enum TextDirection : byte
    {
        Auto = 0,
        LeftToRight = 1,
        RightToLeft = 2,
    }

    /// <summary>
    /// Lightweight, zero-dependency Arabic contextual shaper and UAX #9-aligned BiDi line reorderer.
    /// Pure LTR strings fast-path with zero heap allocations.
    /// </summary>
    public static class BidiText
    {
        private enum BidiClass : byte
        {
            Neutral = 0,
            LeftToRight = 1,
            RightToLeft = 2,
            EuropeanNumber = 3,
            ArabicNumber = 4,
            Whitespace = 5,
        }

        // Arabic Presentation Forms-B table for U+0621..U+064A:
        // (Isolated, Final, Initial, Medial). Zero means form does not exist (non-joining on that side).
        private readonly struct ArabicForm
        {
            public readonly char Isolated;
            public readonly char Final;
            public readonly char Initial;
            public readonly char Medial;
            public bool ConnectsPrev => Final != 0;
            public bool ConnectsNext => Initial != 0;

            public ArabicForm(char isolated, char final = '\0', char initial = '\0', char medial = '\0')
            {
                Isolated = isolated;
                Final = final;
                Initial = initial;
                Medial = medial;
            }
        }

        // Index = ch - 0x0621 (length 42: U+0621..U+064A)
        private static readonly ArabicForm[] s_arabicForms =
        [
            new('\uFE80'),                                     // 0621 HAMZA
            new('\uFE81', '\uFE82'),                           // 0622 ALEF WITH MADDA ABOVE
            new('\uFE83', '\uFE84'),                           // 0623 ALEF WITH HAMZA ABOVE
            new('\uFE85', '\uFE86'),                           // 0624 WAW WITH HAMZA ABOVE
            new('\uFE87', '\uFE88'),                           // 0625 ALEF WITH HAMZA BELOW
            new('\uFE89', '\uFE8A', '\uFE8B', '\uFE8C'),       // 0626 YEH WITH HAMZA ABOVE
            new('\uFE8D', '\uFE8E'),                           // 0627 ALEF
            new('\uFE8F', '\uFE90', '\uFE91', '\uFE92'),       // 0628 BEH
            new('\uFE93', '\uFE94'),                           // 0629 TEH MARBUTA
            new('\uFE95', '\uFE96', '\uFE97', '\uFE98'),       // 062A TEH
            new('\uFE99', '\uFE9A', '\uFE9B', '\uFE9C'),       // 062B THEH
            new('\uFE9D', '\uFE9E', '\uFE9F', '\uFEA0'),       // 062C JEEM
            new('\uFEA1', '\uFEA2', '\uFEA3', '\uFEA4'),       // 062D HAH
            new('\uFEA5', '\uFEA6', '\uFEA7', '\uFEA8'),       // 062E KHAH
            new('\uFEA9', '\uFEAA'),                           // 062F DAL
            new('\uFEAB', '\uFEAC'),                           // 0630 THAL
            new('\uFEAD', '\uFEAE'),                           // 0631 REH
            new('\uFEAF', '\uFEB0'),                           // 0632 ZAIN
            new('\uFEB1', '\uFEB2', '\uFEB3', '\uFEB4'),       // 0633 SEEN
            new('\uFEB5', '\uFEB6', '\uFEB7', '\uFEB8'),       // 0634 SHEEN
            new('\uFEB9', '\uFEBA', '\uFEBB', '\uFEBC'),       // 0635 SAD
            new('\uFEBD', '\uFEBE', '\uFEBF', '\uFEC0'),       // 0636 DAD
            new('\uFEC1', '\uFEC2', '\uFEC3', '\uFEC4'),       // 0637 TAH
            new('\uFEC5', '\uFEC6', '\uFEC7', '\uFEC8'),       // 0638 ZAH
            new('\uFEC9', '\uFECA', '\uFECB', '\uFECC'),       // 0639 AIN
            new('\uFECD', '\uFECE', '\uFECF', '\uFED0'),       // 063A GHAIN
            new('\0'), new('\0'), new('\0'), new('\0'), new('\0'), // 063B..063F (non-Arabic)
            new('\u0640', '\u0640', '\u0640', '\u0640'),       // 0640 TATWEEL
            new('\uFED1', '\uFED2', '\uFED3', '\uFED4'),       // 0641 FEH
            new('\uFED5', '\uFED6', '\uFED7', '\uFED8'),       // 0642 QAF
            new('\uFED9', '\uFEDA', '\uFEDB', '\uFEDC'),       // 0643 KAF
            new('\uFEDD', '\uFEDE', '\uFEDF', '\uFEE0'),       // 0644 LAM
            new('\uFEE1', '\uFEE2', '\uFEE3', '\uFEE4'),       // 0645 MEEM
            new('\uFEE5', '\uFEE6', '\uFEE7', '\uFEE8'),       // 0646 NOON
            new('\uFEE9', '\uFEEA', '\uFEEB', '\uFEEC'),       // 0647 HEH
            new('\uFEED', '\uFEEE'),                           // 0648 WAW
            new('\uFEEF', '\uFEF0'),                           // 0649 ALEF MAKSURA
            new('\uFEF1', '\uFEF2', '\uFEF3', '\uFEF4'),       // 064A YEH
        ];

        /// <summary>Returns true for right-to-left BCP-47 locale tags (e.g. ar, ar-SA, he, fa, ur).</summary>
        public static bool IsRtlLocale(string locale)
        {
            if (string.IsNullOrEmpty(locale)) return false;
            int sep = locale.IndexOfAny(['-', '_']);
            ReadOnlySpan<char> lang = sep > 0 ? locale.AsSpan(0, sep) : locale.AsSpan();
            return lang.Equals("ar", StringComparison.OrdinalIgnoreCase)
                || lang.Equals("he", StringComparison.OrdinalIgnoreCase)
                || lang.Equals("iw", StringComparison.OrdinalIgnoreCase)
                || lang.Equals("fa", StringComparison.OrdinalIgnoreCase)
                || lang.Equals("ur", StringComparison.OrdinalIgnoreCase)
                || lang.Equals("ps", StringComparison.OrdinalIgnoreCase)
                || lang.Equals("dv", StringComparison.OrdinalIgnoreCase)
                || lang.Equals("yi", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Returns true if <paramref name="text"/> contains any strong RTL character (Hebrew/Arabic).</summary>
        public static bool ContainsRtl(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (IsRtlChar(text[i]))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Shapes raw Arabic characters (<c>U+0621..U+064A</c>) into contextual presentation forms
        /// (including Lam-Alef ligatures). Returns the original string instance when no shaping is needed.
        /// </summary>
        public static string ShapeArabic(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            bool hasShapeable = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= '\u0621' && c <= '\u064A') { hasShapeable = true; break; }
            }
            if (!hasShapeable) return text;

            var output = new char[text.Length];
            int outLen = 0;
            int len = text.Length;

            for (int i = 0; i < len; i++)
            {
                char ch = text[i];
                if (ch < '\u0621' || ch > '\u064A')
                {
                    output[outLen++] = ch;
                    continue;
                }

                ArabicForm form = s_arabicForms[ch - '\u0621'];
                if (form.Isolated == 0)
                {
                    output[outLen++] = ch;
                    continue;
                }

                bool joinPrev = i > 0 && PrevCanJoinNext(text, i);

                // Lam-Alef ligatures (U+0644 + U+0622/0623/0625/0627)
                if (ch == '\u0644' && i + 1 < len)
                {
                    char next = text[i + 1];
                    char lig = next switch
                    {
                        '\u0622' => joinPrev ? '\uFEF6' : '\uFEF5',
                        '\u0623' => joinPrev ? '\uFEF8' : '\uFEF7',
                        '\u0625' => joinPrev ? '\uFEFA' : '\uFEF9',
                        '\u0627' => joinPrev ? '\uFEFC' : '\uFEFB',
                        _ => '\0',
                    };
                    if (lig != '\0')
                    {
                        output[outLen++] = lig;
                        i++;
                        continue;
                    }
                }

                bool joinNext = i + 1 < len && NextCanJoinPrev(text, i);

                if (joinPrev && joinNext && form.Medial != 0)
                    output[outLen++] = form.Medial;
                else if (joinPrev && form.Final != 0)
                    output[outLen++] = form.Final;
                else if (joinNext && form.Initial != 0)
                    output[outLen++] = form.Initial;
                else
                    output[outLen++] = form.Isolated;
            }

            return new string(output, 0, outLen);
        }

        /// <summary>
        /// Reorders a single logical line into visual left-to-right display order.
        /// Keeps embedded numbers (<c>0-9</c>, Arabic-Indic digits) and Latin/English runs LTR inside RTL lines.
        /// </summary>
        public static string ReorderVisualLine(string logicalLine, bool baseRtl)
        {
            if (string.IsNullOrEmpty(logicalLine)) return logicalLine;
            if (!baseRtl && !ContainsRtl(logicalLine)) return logicalLine;

            int len = logicalLine.Length;
            byte[] levels = ResolveEmbeddingLevels(logicalLine, baseRtl);
            char[] result = new char[len];
            for (int i = 0; i < len; i++)
            {
                char ch = logicalLine[i];
                result[i] = (levels[i] & 1) == 1 ? MirrorBracket(ch) : ch;
            }

            ReorderByLevels(result, levels);
            return new string(result);
        }

        /// <summary>
        /// Visually reorders already-laid-out glyphs on a single line according to resolved BiDi levels,
        /// rewriting each glyph's horizontal <see cref="GlyphInstance.Position"/> while keeping logical
        /// <see cref="GlyphInstance.CharIndex"/> intact.
        /// </summary>
        internal static void ReorderLineGlyphs(List<GlyphInstance> glyphs, bool baseRtl, FontSystem fontSystem)
        {
            int count = glyphs.Count;
            if (count <= 1) return;

            bool anyRtl = baseRtl;
            if (!anyRtl)
            {
                for (int i = 0; i < count; i++)
                {
                    if (IsRtlChar(glyphs[i].Character))
                    {
                        anyRtl = true;
                        break;
                    }
                }
            }
            if (!anyRtl) return;

            // Compute line visual pen origin and per-glyph pen offset (matching TextLayout.GlyphOffsetX).
            float[] offsetX = new float[count];
            for (int i = 0; i < count; i++)
            {
                GlyphInstance gi = glyphs[i];
                if (fontSystem != null && gi.Glyph != null)
                {
                    var gm = fontSystem.GetGlyphMetricsByIndex(gi.Glyph.Font, gi.Glyph.GlyphIndex, gi.PixelSize);
                    offsetX[i] = gm?.OffsetX ?? 0f;
                }
            }

            // Expand inter-glyph horizontal gaps (e.g. spaces skipped by TextLayout) into explicit
            // whitespace tokens so reversing an RTL word sequence keeps spaces between the right words.
            var tokenChars = new List<char>(count * 2);
            var tokenGlyphIndex = new List<int>(count * 2);
            var tokenGapWidth = new List<float>(count * 2);

            float basePenX = glyphs[0].Position.X - offsetX[0];
            for (int i = 0; i < count; i++)
            {
                tokenChars.Add(glyphs[i].Character);
                tokenGlyphIndex.Add(i);
                tokenGapWidth.Add(0f);

                if (i + 1 < count)
                {
                    float endX = (glyphs[i].Position.X - offsetX[i]) + glyphs[i].AdvanceWidth;
                    float nextStartX = glyphs[i + 1].Position.X - offsetX[i + 1];
                    float gap = nextStartX - endX;
                    if (gap > 0.001f)
                    {
                        tokenChars.Add(' ');
                        tokenGlyphIndex.Add(-1);
                        tokenGapWidth.Add(gap);
                    }
                }
            }

            int tokCount = tokenChars.Count;
            char[] charBuf = new char[tokCount];
            for (int i = 0; i < tokCount; i++)
                charBuf[i] = tokenChars[i];

            byte[] levels = ResolveEmbeddingLevels(charBuf, baseRtl);
            int[] order = new int[tokCount];
            for (int i = 0; i < tokCount; i++) order[i] = i;

            ReorderByLevels(order, levels);

            float penX = basePenX;
            var reordered = new GlyphInstance[count];
            int writeIdx = 0;
            for (int i = 0; i < tokCount; i++)
            {
                int tok = order[i];
                int gIdx = tokenGlyphIndex[tok];
                if (gIdx < 0)
                {
                    penX += tokenGapWidth[tok];
                    continue;
                }

                GlyphInstance gi = glyphs[gIdx];
                gi.Position = new Float2(penX + offsetX[gIdx], gi.Position.Y);
                reordered[writeIdx++] = gi;
                penX += gi.AdvanceWidth;
            }

            for (int i = 0; i < count; i++)
                glyphs[i] = reordered[i];
        }

        private static byte[] ResolveEmbeddingLevels(ReadOnlySpan<char> text, bool baseRtl)
        {
            int len = text.Length;
            BidiClass[] classes = new BidiClass[len];
            for (int i = 0; i < len; i++)
                classes[i] = Classify(text[i]);

            byte baseLevel = baseRtl ? (byte)1 : (byte)0;
            byte ltrLevel = baseRtl ? (byte)2 : (byte)0;
            byte[] levels = new byte[len];

            // Resolve neutrals between runs using the adjacent strong/number classes and base direction.
            BidiClass prevClass = baseRtl ? BidiClass.RightToLeft : BidiClass.LeftToRight;
            for (int i = 0; i < len; i++)
            {
                BidiClass c = classes[i];
                if (c == BidiClass.LeftToRight)
                {
                    prevClass = c;
                    levels[i] = ltrLevel;
                }
                else if (c == BidiClass.RightToLeft)
                {
                    prevClass = c;
                    levels[i] = 1;
                }
                else if (c == BidiClass.EuropeanNumber || c == BidiClass.ArabicNumber)
                {
                    // Numbers run left-to-right even inside RTL paragraphs (level 2 when base is RTL
                    // or when following an RTL strong run in an LTR paragraph).
                    levels[i] = baseRtl ? (byte)2 : (prevClass == BidiClass.RightToLeft ? (byte)2 : (byte)0);
                    prevClass = c;
                }
                else
                {
                    // Look ahead to the next strong/number class to resolve neutral punctuation and spaces cleanly.
                    BidiClass nextClass = baseRtl ? BidiClass.RightToLeft : BidiClass.LeftToRight;
                    for (int j = i + 1; j < len; j++)
                    {
                        BidiClass nc = classes[j];
                        if (nc == BidiClass.LeftToRight || nc == BidiClass.RightToLeft || nc == BidiClass.EuropeanNumber || nc == BidiClass.ArabicNumber)
                        {
                            nextClass = nc;
                            break;
                        }
                    }

                    bool isBracket = IsPairedBracket(text[i]);
                    bool prevIsBracket = i > 0 && IsPairedBracket(text[i - 1]);
                    bool nextIsBracket = i + 1 < len && IsPairedBracket(text[i + 1]);
                    bool prevLtrNum = prevClass == BidiClass.LeftToRight || prevClass == BidiClass.EuropeanNumber || prevClass == BidiClass.ArabicNumber;
                    bool nextLtrNum = nextClass == BidiClass.LeftToRight || nextClass == BidiClass.EuropeanNumber || nextClass == BidiClass.ArabicNumber;
                    bool prevNum = prevClass == BidiClass.EuropeanNumber || prevClass == BidiClass.ArabicNumber;
                    bool nextNum = nextClass == BidiClass.EuropeanNumber || nextClass == BidiClass.ArabicNumber;

                    if (prevClass == BidiClass.LeftToRight && nextClass == BidiClass.LeftToRight)
                        levels[i] = ltrLevel;
                    else if (prevClass == BidiClass.RightToLeft && nextClass == BidiClass.RightToLeft)
                        levels[i] = 1;
                    else if (!isBracket && prevNum && nextNum)
                        levels[i] = baseRtl ? (byte)2 : (prevClass == BidiClass.EuropeanNumber && nextClass == BidiClass.EuropeanNumber ? (byte)0 : baseLevel);
                    else if (c == BidiClass.Whitespace && !prevIsBracket && !nextIsBracket && prevLtrNum && nextLtrNum)
                        levels[i] = ltrLevel;
                    else if (!baseRtl && prevLtrNum && nextLtrNum)
                        levels[i] = 0;
                    else
                        levels[i] = baseLevel;
                }
            }

            return levels;
        }

        private static bool IsPairedBracket(char ch)
            => ch is '(' or ')' or '[' or ']' or '{' or '}' or '<' or '>';

        private static void ReorderByLevels<T>(T[] items, byte[] levels)
        {
            int maxLevel = 0;
            int minOdd = 255;
            for (int i = 0; i < levels.Length; i++)
            {
                if (levels[i] > maxLevel) maxLevel = levels[i];
                if ((levels[i] & 1) == 1 && levels[i] < minOdd) minOdd = levels[i];
            }
            if (maxLevel == 0) return;

            for (int level = maxLevel; level >= minOdd; level--)
            {
                int i = 0;
                while (i < levels.Length)
                {
                    if (levels[i] < level) { i++; continue; }
                    int start = i;
                    while (i < levels.Length && levels[i] >= level) i++;
                    Array.Reverse(items, start, i - start);
                }
            }
        }

        private static BidiClass Classify(char ch)
        {
            if (ch == ' ' || ch == '\t') return BidiClass.Whitespace;
            if (ch >= '0' && ch <= '9') return BidiClass.EuropeanNumber;
            if ((ch >= '\u0660' && ch <= '\u0669') || (ch >= '\u06F0' && ch <= '\u06F9')) return BidiClass.ArabicNumber;
            if (IsRtlChar(ch)) return BidiClass.RightToLeft;
            if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')
                || (ch >= '\u00C0' && ch <= '\u024F')
                || (ch >= '\u0370' && ch <= '\u052F')
                || (ch >= '\u3040' && ch <= '\u9FFF')
                || (ch >= '\uAC00' && ch <= '\uD7AF'))
                return BidiClass.LeftToRight;
            return BidiClass.Neutral;
        }

        private static bool IsRtlChar(char ch)
            => (ch >= '\u0590' && ch <= '\u05FF')   // Hebrew
            || (ch >= '\u0600' && ch <= '\u06FF')   // Arabic
            || (ch >= '\u0750' && ch <= '\u077F')   // Arabic Supplement
            || (ch >= '\u08A0' && ch <= '\u08FF')   // Arabic Extended-A
            || (ch >= '\uFB1D' && ch <= '\uFDFF')   // Hebrew/Arabic Presentation Forms-A
            || (ch >= '\uFE70' && ch <= '\uFEFF');  // Arabic Presentation Forms-B

        private static bool PrevCanJoinNext(string text, int index)
        {
            for (int i = index - 1; i >= 0; i--)
            {
                char p = text[i];
                if (IsArabicDiacritic(p)) continue;
                if (p < '\u0621' || p > '\u064A') return false;
                return s_arabicForms[p - '\u0621'].ConnectsNext;
            }
            return false;
        }

        private static bool NextCanJoinPrev(string text, int index)
        {
            for (int i = index + 1; i < text.Length; i++)
            {
                char n = text[i];
                if (IsArabicDiacritic(n)) continue;
                if (n < '\u0621' || n > '\u064A') return false;
                return s_arabicForms[n - '\u0621'].ConnectsPrev;
            }
            return false;
        }

        private static bool IsArabicDiacritic(char ch)
            => (ch >= '\u064B' && ch <= '\u065F') || ch == '\u0670';

        private static char MirrorBracket(char ch) => ch switch
        {
            '(' => ')',
            ')' => '(',
            '[' => ']',
            ']' => '[',
            '{' => '}',
            '}' => '{',
            '<' => '>',
            '>' => '<',
            _ => ch,
        };
    }
}
