using System;
using System.Collections.Generic;
using System.Text;

namespace SaberLyrics.Core
{
    /// <summary>
    /// Reads Lyricsfile 1.0 documents (LRCLIB's YAML format with optional per-word timing).
    /// See https://lrclib.net/lyricsfile.
    /// </summary>
    public static class LyricsfileParser
    {
        public static bool LooksLikeLyricsfile(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.TrimStart('﻿', ' ', '\n', '\r', '\t');
            return t.StartsWith("version:") || t.Contains("\nlines:") || t.Contains("\nmetadata:");
        }

        /// <summary>Returns null when the document is not a usable Lyricsfile.</summary>
        public static Lyrics Parse(string yaml)
        {
            var root = MiniYaml.AsMap(MiniYaml.Parse(yaml));
            if (root == null) return null;

            string version = MiniYaml.GetString(root, "version");
            if (version != null && !version.StartsWith("1")) return null;

            var lyrics = new Lyrics();
            var meta = root.TryGetValue("metadata", out object m) ? MiniYaml.AsMap(m) : null;
            if (meta != null)
            {
                lyrics.Title = MiniYaml.GetString(meta, "title") ?? string.Empty;
                lyrics.Artist = MiniYaml.GetString(meta, "artist") ?? string.Empty;
                lyrics.Album = MiniYaml.GetString(meta, "album") ?? string.Empty;
                long? dur = MiniYaml.GetLong(meta, "duration_ms");
                if (dur.HasValue) lyrics.Duration = dur.Value / 1000.0;
                lyrics.Instrumental = MiniYaml.GetBool(meta, "instrumental");
            }

            var lines = root.TryGetValue("lines", out object l) ? MiniYaml.AsList(l) : null;
            if (lines == null) return lyrics;

            foreach (object o in lines)
            {
                var lm = MiniYaml.AsMap(o);
                if (lm == null) continue;
                long? startMs = MiniYaml.GetLong(lm, "start_ms");
                if (!startMs.HasValue) continue;

                var line = new LyricLine
                {
                    Text = (MiniYaml.GetString(lm, "text") ?? string.Empty).Trim(),
                    Start = startMs.Value / 1000.0,
                };
                long? endMs = MiniYaml.GetLong(lm, "end_ms");
                if (endMs.HasValue && endMs.Value >= startMs.Value)
                {
                    line.End = endMs.Value / 1000.0;
                    line.HasExplicitEnd = true;
                }

                var words = lm.TryGetValue("words", out object w) ? MiniYaml.AsList(w) : null;
                if (words != null && words.Count > 0) ApplyWords(line, words);
                lyrics.Lines.Add(line);
            }

            lyrics.Lines.Sort((a, b) => a.Start.CompareTo(b.Start));
            return lyrics;
        }

        private static void ApplyWords(LyricLine line, List<object> words)
        {
            var texts = new List<string>();
            var starts = new List<double>();
            var ends = new List<double>();
            foreach (object o in words)
            {
                var wm = MiniYaml.AsMap(o);
                if (wm == null) continue;
                long? s = MiniYaml.GetLong(wm, "start_ms");
                if (!s.HasValue) continue;
                long? e = MiniYaml.GetLong(wm, "end_ms");
                texts.Add(MiniYaml.GetString(wm, "text") ?? string.Empty);
                starts.Add(s.Value / 1000.0);
                ends.Add(e.HasValue && e.Value >= s.Value ? e.Value / 1000.0 : double.NaN);
            }
            SetWords(line, texts, starts, ends, line.Text);
        }

        /// <summary>
        /// Sets a line's word timing from word pieces. When the line's own text is known, the pieces are
        /// located inside it (some sources send words without their spaces); otherwise the pieces are joined.
        /// </summary>
        internal static void SetWords(LyricLine line, List<string> texts, List<double> starts, List<double> ends, string lineText = null)
        {
            if (texts.Count == 0) return;

            string reference = (lineText ?? string.Empty).Trim();
            if (reference.Length > 0 && TryAlign(reference, texts, out int[][] found))
            {
                line.Text = reference;
                line.Syllables.Clear();
                for (int i = 0; i < texts.Count; i++)
                {
                    if (found[i] == null) continue;
                    line.Syllables.Add(new LyricSyllable(found[i][0], found[i][1], starts[i], ends[i]));
                }
                line.Syllables.Sort((a, b) => a.Start.CompareTo(b.Start));
                return;
            }

            // No usable line text: join the pieces, adding spaces if the source left them out.
            bool anySpace = false, anyCjk = false;
            foreach (string t in texts)
            {
                if (t.Length > 0 && (char.IsWhiteSpace(t[0]) || char.IsWhiteSpace(t[t.Length - 1]))) anySpace = true;
                foreach (char c in t)
                {
                    if (TextUtil.IsCjkUnit(c) || TextUtil.IsHangulSyllable(c)) { anyCjk = true; break; }
                }
            }
            if (!anySpace && !anyCjk)
            {
                texts = new List<string>(texts);
                for (int i = 0; i < texts.Count - 1; i++) texts[i] = texts[i] + " ";
            }

            // Per the spec the words join into the line text; build our own text so ranges always line up.
            var sb = new StringBuilder();
            var ranges = new List<int[]>();
            for (int i = 0; i < texts.Count; i++)
            {
                int start = sb.Length;
                sb.Append(texts[i]);
                ranges.Add(new[] { start, sb.Length });
            }
            string full = sb.ToString();
            int lead = full.Length - full.TrimStart().Length;
            string trimmed = full.Trim();
            if (trimmed.Length == 0) return;

            line.Text = trimmed;
            line.Syllables.Clear();
            for (int i = 0; i < texts.Count; i++)
            {
                string t = texts[i];
                if (t.Trim().Length == 0) continue;
                int cs = ranges[i][0] - lead + (t.Length - t.TrimStart().Length);
                int ce = ranges[i][1] - lead - (t.Length - t.TrimEnd().Length);
                cs = Math.Max(0, Math.Min(cs, trimmed.Length));
                ce = Math.Max(cs, Math.Min(ce, trimmed.Length));
                line.Syllables.Add(new LyricSyllable(cs, ce, starts[i], ends[i]));
            }
            line.Syllables.Sort((a, b) => a.Start.CompareTo(b.Start));
        }

        private static string NormalizeQuotes(string s)
        {
            return s.Replace('\u2019', '\'').Replace('\u2018', '\'').Replace('\u201C', '"').Replace('\u201D', '"').Replace('\u00A0', ' ');
        }

        /// <summary>Finds each piece, in order, inside the reference text. Fails if too many are missing.</summary>
        private static bool TryAlign(string reference, List<string> texts, out int[][] found)
        {
            found = new int[texts.Count][];
            string hay = NormalizeQuotes(reference);
            int cursor = 0, needed = 0, hits = 0;
            for (int i = 0; i < texts.Count; i++)
            {
                string w = NormalizeQuotes(texts[i]).Trim();
                if (w.Length == 0) continue;
                needed++;
                int idx = hay.IndexOf(w, cursor, StringComparison.Ordinal);
                if (idx < 0) idx = hay.IndexOf(w, cursor, StringComparison.OrdinalIgnoreCase);
                if (idx < 0 || idx - cursor > 16) continue;
                found[i] = new[] { idx, idx + w.Length };
                cursor = idx + w.Length;
                hits++;
            }
            return needed > 0 && hits >= Math.Ceiling(needed * 0.8);
        }
    }
}
