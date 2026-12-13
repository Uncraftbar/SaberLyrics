using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SaberLyrics.Core
{
    /// <summary>
    /// A small YAML reader covering what Lyricsfile documents use: block mappings and sequences,
    /// plain / single-quoted / double-quoted scalars, literal and folded block scalars, comments,
    /// and empty flow collections. Scalars come back as strings (plain null/~ as C# null),
    /// mappings as Dictionary&lt;string, object&gt;, sequences as List&lt;object&gt;.
    /// </summary>
    public sealed class MiniYaml
    {
        private readonly List<string> _lines;
        private int _pos;

        private MiniYaml(string text)
        {
            _lines = new List<string>(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
            // Drop a leading BOM, document markers and directives.
            if (_lines.Count > 0 && _lines[0].Length > 0 && _lines[0][0] == '﻿') _lines[0] = _lines[0].Substring(1);
        }

        public static object Parse(string text)
        {
            if (text == null) return null;
            var p = new MiniYaml(text);
            p.SkipPreamble();
            return p.ParseNode(0);
        }

        private void SkipPreamble()
        {
            while (_pos < _lines.Count)
            {
                string t = _lines[_pos].Trim();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith("%") || t == "---") { _pos++; continue; }
                if (t.StartsWith("--- "))
                {
                    _lines[_pos] = _lines[_pos].Substring(_lines[_pos].IndexOf("---", StringComparison.Ordinal) + 4);
                }
                break;
            }
        }

        private static int Indent(string line)
        {
            int i = 0;
            while (i < line.Length && line[i] == ' ') i++;
            return i;
        }

        private static bool IsBlankOrComment(string line)
        {
            string t = line.TrimStart();
            return t.Length == 0 || t[0] == '#';
        }

        private void SkipBlank()
        {
            while (_pos < _lines.Count && IsBlankOrComment(_lines[_pos]))
            {
                if (_lines[_pos].Trim() == "...") { _pos = _lines.Count; return; }
                _pos++;
            }
        }

        private static bool IsSequenceEntry(string content)
        {
            return content == "-" || content.StartsWith("- ");
        }

        private object ParseNode(int minIndent)
        {
            SkipBlank();
            if (_pos >= _lines.Count) return null;
            string line = _lines[_pos];
            int ind = Indent(line);
            if (ind < minIndent) return null;
            string content = line.Substring(ind);

            if (IsSequenceEntry(content)) return ParseSequence(ind);
            if (FindKeySeparator(content) >= 0) return ParseMapping(ind);

            // A bare scalar node (rare at block level).
            _pos++;
            return ParseScalarText(content, ind - 1);
        }

        private List<object> ParseSequence(int ind)
        {
            var list = new List<object>();
            while (true)
            {
                SkipBlank();
                if (_pos >= _lines.Count) break;
                string line = _lines[_pos];
                int i = Indent(line);
                if (i != ind) break;
                string content = line.Substring(i);
                if (!IsSequenceEntry(content)) break;

                string rest = content.Length > 1 ? content.Substring(2) : string.Empty;
                int restOffset = rest.Length - rest.TrimStart().Length;
                rest = rest.TrimStart();
                if (rest.Length == 0 || rest[0] == '#')
                {
                    _pos++;
                    list.Add(ParseNode(ind + 1));
                    continue;
                }

                // Treat the text after "- " as a line of its own at the column where it starts.
                int col = ind + 2 + restOffset;
                _lines[_pos] = new string(' ', col) + rest;
                list.Add(ParseNode(col));
            }
            return list;
        }

        private Dictionary<string, object> ParseMapping(int ind)
        {
            var map = new Dictionary<string, object>();
            while (true)
            {
                SkipBlank();
                if (_pos >= _lines.Count) break;
                string line = _lines[_pos];
                int i = Indent(line);
                if (i != ind) break;
                string content = line.Substring(i);
                if (IsSequenceEntry(content)) break;

                int sep = FindKeySeparator(content);
                if (sep < 0) break;
                string key = UnquoteKey(content.Substring(0, sep).Trim());
                string rest = StripComment(content.Substring(sep + 1)).Trim();
                _pos++;

                object value;
                if (rest.Length == 0)
                {
                    SkipBlank();
                    if (_pos < _lines.Count)
                    {
                        int ni = Indent(_lines[_pos]);
                        string nc = _lines[_pos].Substring(ni);
                        if (ni > ind) value = ParseNode(ind + 1);
                        else if (ni == ind && IsSequenceEntry(nc)) value = ParseSequence(ind);
                        else value = null;
                    }
                    else value = null;
                }
                else if (rest[0] == '|' || rest[0] == '>')
                {
                    value = ParseBlockScalar(rest, ind);
                }
                else
                {
                    value = ParseScalarText(rest, ind);
                }
                map[key] = value;
            }
            return map;
        }

        /// <summary>Index of the ':' that ends a mapping key, ignoring colons inside quotes.</summary>
        private static int FindKeySeparator(string content)
        {
            if (content.Length == 0) return -1;
            char q = content[0];
            int start = 0;
            if (q == '"' || q == '\'')
            {
                int close = FindClosingQuote(content, 0);
                if (close < 0) return -1;
                start = close + 1;
            }
            for (int i = start; i < content.Length; i++)
            {
                char c = content[i];
                if (c == '#' && i > 0 && content[i - 1] == ' ') return -1;
                if (c == ':' && (i + 1 == content.Length || content[i + 1] == ' ' || content[i + 1] == '\t')) return i;
            }
            return -1;
        }

        private static int FindClosingQuote(string s, int openIndex)
        {
            char q = s[openIndex];
            for (int i = openIndex + 1; i < s.Length; i++)
            {
                if (q == '\'' && s[i] == '\'')
                {
                    if (i + 1 < s.Length && s[i + 1] == '\'') { i++; continue; }
                    return i;
                }
                if (q == '"')
                {
                    if (s[i] == '\\') { i++; continue; }
                    if (s[i] == '"') return i;
                }
            }
            return -1;
        }

        private static string UnquoteKey(string key)
        {
            if (key.Length >= 2 && (key[0] == '"' || key[0] == '\'') && key[key.Length - 1] == key[0])
            {
                return key[0] == '"' ? UnescapeDouble(key.Substring(1, key.Length - 2)) : key.Substring(1, key.Length - 2).Replace("''", "'");
            }
            return key;
        }

        private static string StripComment(string s)
        {
            // Only for unquoted text; quoted scalars are handled before this matters.
            bool inSingle = false, inDouble = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\'' && !inDouble) inSingle = !inSingle;
                else if (c == '"' && !inSingle && (i == 0 || s[i - 1] != '\\')) inDouble = !inDouble;
                else if (c == '#' && !inSingle && !inDouble && (i == 0 || s[i - 1] == ' ' || s[i - 1] == '\t')) return s.Substring(0, i);
            }
            return s;
        }

        /// <summary>Parses an inline scalar that may continue on following, more indented lines.</summary>
        private string ParseScalarText(string first, int parentIndent)
        {
            string text = first.Trim();
            if (text.Length == 0) return null;

            if (text[0] == '"' || text[0] == '\'')
            {
                char q = text[0];
                var sb = new StringBuilder(text);
                while (FindClosingQuote(sb.ToString(), 0) < 0 && _pos < _lines.Count)
                {
                    string next = _lines[_pos++].Trim();
                    if (next.Length == 0) sb.Append('\n');
                    else
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append(' ');
                        sb.Append(next);
                    }
                }
                string all = sb.ToString();
                int close = FindClosingQuote(all, 0);
                string inner = close > 0 ? all.Substring(1, close - 1) : all.Substring(1);
                return q == '"' ? UnescapeDouble(inner) : inner.Replace("''", "'");
            }

            if (text == "[]" || text == "{}") return string.Empty;
            text = StripComment(text).Trim();

            // Plain multi-line scalar: continuation lines are indented deeper than the parent key.
            var plain = new StringBuilder(text);
            while (_pos < _lines.Count)
            {
                string next = _lines[_pos];
                if (next.Trim().Length == 0) break;
                int ni = Indent(next);
                if (ni <= parentIndent) break;
                string nc = next.Substring(ni);
                if (IsSequenceEntry(nc) || FindKeySeparator(nc) >= 0 || nc.StartsWith("#")) break;
                plain.Append(' ').Append(StripComment(nc).Trim());
                _pos++;
            }
            string result = plain.ToString();
            if (result == "~" || result == "null" || result == "Null" || result == "NULL") return null;
            return result;
        }

        private string ParseBlockScalar(string header, int parentIndent)
        {
            bool folded = header[0] == '>';
            char chomp = 'c';
            int explicitIndent = 0;
            for (int i = 1; i < header.Length; i++)
            {
                char c = header[i];
                if (c == '-') chomp = 's';
                else if (c == '+') chomp = 'k';
                else if (char.IsDigit(c)) explicitIndent = c - '0';
                else if (c == '#' || c == ' ') break;
            }

            int contentIndent = -1;
            if (explicitIndent > 0) contentIndent = parentIndent + explicitIndent;
            var rows = new List<string>();
            while (_pos < _lines.Count)
            {
                string line = _lines[_pos];
                if (line.Trim().Length == 0)
                {
                    rows.Add(string.Empty);
                    _pos++;
                    continue;
                }
                int ind = Indent(line);
                if (contentIndent < 0)
                {
                    if (ind <= parentIndent) break;
                    contentIndent = ind;
                }
                if (ind < contentIndent) break;
                rows.Add(line.Substring(contentIndent));
                _pos++;
            }

            // Trailing blank rows belong to chomping, not content.
            int trailing = 0;
            while (rows.Count > 0 && rows[rows.Count - 1].Length == 0)
            {
                rows.RemoveAt(rows.Count - 1);
                trailing++;
            }

            string body;
            if (!folded)
            {
                body = string.Join("\n", rows.ToArray());
            }
            else
            {
                var sb = new StringBuilder();
                for (int i = 0; i < rows.Count; i++)
                {
                    string r = rows[i];
                    if (i > 0)
                    {
                        string prev = rows[i - 1];
                        bool prevMore = prev.StartsWith(" ") || prev.StartsWith("\t");
                        bool curMore = r.StartsWith(" ") || r.StartsWith("\t");
                        if (r.Length == 0 || prev.Length == 0 || prevMore || curMore) sb.Append('\n');
                        else sb.Append(' ');
                    }
                    sb.Append(r);
                }
                body = sb.ToString();
            }

            if (chomp == 'c') return rows.Count > 0 ? body + "\n" : string.Empty;
            if (chomp == 'k') return body + new string('\n', trailing + (rows.Count > 0 ? 1 : 0));
            return body;
        }

        private static string UnescapeDouble(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length)
                {
                    sb.Append(c);
                    continue;
                }
                char n = s[++i];
                switch (n)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case '0': sb.Append('\0'); break;
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case ' ': sb.Append(' '); break;
                    case 'N': sb.Append('\u0085'); break;
                    case '_': sb.Append(' '); break;
                    case 'x': sb.Append(ReadHex(s, ref i, 2)); break;
                    case 'u': sb.Append(ReadHex(s, ref i, 4)); break;
                    case 'U': sb.Append(ReadHex(s, ref i, 8)); break;
                    default: sb.Append('\\').Append(n); break;
                }
            }
            return sb.ToString();
        }

        private static string ReadHex(string s, ref int i, int digits)
        {
            if (s.Length - (i + 1) < digits) return string.Empty;
            string hex = s.Substring(i + 1, digits);
            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code)) return string.Empty;
            i += digits;
            // Lone surrogates from "🎵"-style escapes pair up once both are appended.
            if (code >= 0xD800 && code <= 0xDFFF) return ((char)code).ToString();
            if (code < 0 || code > 0x10FFFF) return string.Empty;
            return char.ConvertFromUtf32(code);
        }

        // ---- helpers for consumers ----

        public static Dictionary<string, object> AsMap(object o) => o as Dictionary<string, object>;

        public static List<object> AsList(object o) => o as List<object>;

        public static string GetString(Dictionary<string, object> map, string key)
        {
            if (map == null || !map.TryGetValue(key, out object v)) return null;
            return v as string;
        }

        public static long? GetLong(Dictionary<string, object> map, string key)
        {
            string s = GetString(map, key);
            if (s == null) return null;
            if (long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return l;
            if (double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return (long)Math.Round(d);
            return null;
        }

        public static bool GetBool(Dictionary<string, object> map, string key, bool fallback = false)
        {
            string s = GetString(map, key);
            if (s == null) return fallback;
            s = s.Trim().ToLowerInvariant();
            if (s == "true" || s == "yes" || s == "on") return true;
            if (s == "false" || s == "no" || s == "off") return false;
            return fallback;
        }
    }
}
