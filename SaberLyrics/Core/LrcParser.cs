using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SaberLyrics.Core
{
    /// <summary>
    /// Parses LRC lyrics, including the "enhanced" variant with inline word timestamps:
    /// <c>[00:12.30]&lt;00:12.30&gt;Hello &lt;00:12.80&gt;world&lt;00:13.40&gt;</c>.
    /// Blank timestamped lines and "♪"-only lines are kept as end markers; <see cref="LyricsProcessor"/> resolves them.
    /// </summary>
    public static class LrcParser
    {
        private static readonly Regex TimeTag = new Regex(@"\G\s*\[(\d{1,3}):(\d{1,2})(?:[.:,](\d{1,3}))?\]", RegexOptions.Compiled);
        private static readonly Regex MetaTag = new Regex(@"^\s*\[([A-Za-z#]+)\s*:(.*)\]\s*$", RegexOptions.Compiled);
        private static readonly Regex BgTag = new Regex(@"^\s*\[bg:(.*)\]\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex VoicePrefix = new Regex(@"^\s*v([12]):\s*", RegexOptions.Compiled);
        private static readonly Regex WordTag = new Regex(@"<(\d{1,3}):(\d{1,2})(?:[.:,](\d{1,3}))?>", RegexOptions.Compiled);

        public static bool LooksLikeLrc(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return Regex.IsMatch(text, @"^\s*\[\d{1,3}:\d{1,2}([.:,]\d{1,3})?\]", RegexOptions.Multiline);
        }

        public static Lyrics Parse(string text)
        {
            var lyrics = new Lyrics();
            if (string.IsNullOrEmpty(text)) return lyrics;

            var raw = new List<KeyValuePair<double, string>>();
            var bgRows = new Dictionary<int, List<string>>();
            var lastRow = new List<int>();
            string[] rows = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string row in rows)
            {
                if (row.Length == 0) continue;

                Match bgMatch = BgTag.Match(row);
                if (bgMatch.Success)
                {
                    foreach (int idx in lastRow)
                    {
                        if (!bgRows.TryGetValue(idx, out var list)) bgRows[idx] = list = new List<string>();
                        list.Add(bgMatch.Groups[1].Value);
                    }
                    continue;
                }

                var times = new List<double>();
                int pos = 0;
                while (true)
                {
                    Match m = TimeTag.Match(row, pos);
                    if (!m.Success) break;
                    times.Add(ToSeconds(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value));
                    pos = m.Index + m.Length;
                }

                if (times.Count == 0)
                {
                    Match meta = MetaTag.Match(row);
                    if (meta.Success) ApplyMeta(lyrics, meta.Groups[1].Value, meta.Groups[2].Value.Trim());
                    continue;
                }

                string body = row.Substring(pos);
                lastRow.Clear();
                foreach (double t in times)
                {
                    lastRow.Add(raw.Count);
                    raw.Add(new KeyValuePair<double, string>(t, body));
                }
            }

            // Stable sort by time (lines that share a timestamp keep file order).
            var indexed = new List<KeyValuePair<int, KeyValuePair<double, string>>>();
            for (int i = 0; i < raw.Count; i++) indexed.Add(new KeyValuePair<int, KeyValuePair<double, string>>(i, raw[i]));
            indexed.Sort((a, b) =>
            {
                int c = a.Value.Key.CompareTo(b.Value.Key);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });

            foreach (var item in indexed)
            {
                var line = ParseLineBody(item.Value.Key, item.Value.Value);
                if (bgRows.TryGetValue(item.Key, out var bgs))
                {
                    foreach (string b in bgs)
                    {
                        var bg = ParseLineBody(line.Start, b);
                        if (bg.Syllables.Count > 0)
                        {
                            bg.Start = bg.Syllables[0].Start;
                            // A lone timed segment with a closing tag is line-timed background text.
                            if (bg.Syllables.Count == 1 && bg.Syllables[0].CharStart == 0 && bg.Syllables[0].CharEnd == bg.Text.Length && !double.IsNaN(bg.Syllables[0].End))
                            {
                                bg.End = bg.Syllables[0].End;
                                bg.HasExplicitEnd = true;
                                bg.Syllables.Clear();
                            }
                        }
                        line.AddBackground(bg);
                    }
                }
                lyrics.Lines.Add(line);
            }
            return lyrics;
        }

        private static void ApplyMeta(Lyrics lyrics, string key, string value)
        {
            switch (key.ToLowerInvariant())
            {
                case "ti": lyrics.Title = value; break;
                case "ar": lyrics.Artist = value; break;
                case "al": lyrics.Album = value; break;
                case "offset":
                    if (int.TryParse(value.Replace("+", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
                        lyrics.OffsetSeconds = ms / 1000.0;
                    break;
                case "length":
                    Match m = Regex.Match(value, @"(\d+):(\d{1,2})(?:[.:](\d{1,3}))?");
                    if (m.Success) lyrics.Duration = ToSeconds(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
                    break;
            }
        }

        private static LyricLine ParseLineBody(double lineStart, string body)
        {
            var line = new LyricLine { Start = lineStart };
            Match voice = VoicePrefix.Match(body);
            if (voice.Success)
            {
                line.Vocalist = voice.Groups[1].Value == "2" ? 2 : 0;
                body = body.Substring(voice.Length);
            }
            MatchCollection tags = WordTag.Matches(body);
            if (tags.Count == 0)
            {
                line.Text = body.Trim();
                return line;
            }

            // Split the body into (text, startTime) segments around the word tags.
            var segTexts = new List<string>();
            var segStarts = new List<double>();
            double trailingEnd = double.NaN;
            double current = lineStart;
            int idx = 0;
            foreach (Match tag in tags)
            {
                if (tag.Index > idx)
                {
                    segTexts.Add(body.Substring(idx, tag.Index - idx));
                    segStarts.Add(current);
                }
                current = ToSeconds(tag.Groups[1].Value, tag.Groups[2].Value, tag.Groups[3].Value);
                idx = tag.Index + tag.Length;
            }
            if (idx < body.Length)
            {
                segTexts.Add(body.Substring(idx));
                segStarts.Add(current);
            }
            else
            {
                trailingEnd = current;
            }

            // Rebuild the display text, trimmed, and map each non-blank segment onto its character range.
            var sb = new StringBuilder();
            var ranges = new List<int[]>();
            for (int i = 0; i < segTexts.Count; i++)
            {
                int s = sb.Length;
                sb.Append(segTexts[i]);
                ranges.Add(new[] { s, sb.Length });
            }
            string full = sb.ToString();
            int lead = full.Length - full.TrimStart().Length;
            string trimmed = full.Trim();
            line.Text = trimmed;

            LyricSyllable prev = null;
            for (int i = 0; i < segTexts.Count; i++)
            {
                string seg = segTexts[i];
                if (seg.Trim().Length == 0)
                {
                    // A timed gap (e.g. "<00:01.40> <00:01.50>"): it closes the previous syllable.
                    if (prev != null && double.IsNaN(prev.End)) prev.End = segStarts[i];
                    continue;
                }

                int start = ranges[i][0] - lead;
                int end = ranges[i][1] - lead;
                int segLead = seg.Length - seg.TrimStart().Length;
                int segTrail = seg.Length - seg.TrimEnd().Length;
                start += segLead;
                end -= segTrail;
                start = Math.Max(0, Math.Min(start, trimmed.Length));
                end = Math.Max(start, Math.Min(end, trimmed.Length));

                if (prev != null && double.IsNaN(prev.End)) prev.End = segStarts[i];
                var syl = new LyricSyllable(start, end, segStarts[i], double.NaN);
                line.Syllables.Add(syl);
                prev = syl;
            }
            if (prev != null && double.IsNaN(prev.End) && !double.IsNaN(trailingEnd)) prev.End = trailingEnd;

            // A line made of a single untimed segment is just line-synced text.
            if (line.Syllables.Count == 1 && segStarts.Count == 1 && Math.Abs(line.Syllables[0].Start - lineStart) < 1e-6 && double.IsNaN(line.Syllables[0].End))
            {
                line.Syllables.Clear();
            }
            return line;
        }

        internal static double ToSeconds(string min, string sec, string frac)
        {
            double m = double.Parse(min, CultureInfo.InvariantCulture);
            double s = double.Parse(sec, CultureInfo.InvariantCulture);
            double f = 0;
            if (!string.IsNullOrEmpty(frac))
            {
                f = double.Parse(frac, CultureInfo.InvariantCulture) / Math.Pow(10, frac.Length);
            }
            return m * 60.0 + s + f;
        }
    }
}
