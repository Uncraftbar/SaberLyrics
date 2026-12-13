using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SaberLyrics.Core
{
    /// <summary>
    /// Writes lyrics as (enhanced) LRC so fetched lyrics are saved in a format people can open and fix by hand.
    /// Word timing is kept as inline &lt;mm:ss.xx&gt; tags; known line ends become blank timestamped lines.
    /// </summary>
    public static class LrcWriter
    {
        public const string NotFoundTag = "saberlyrics-notfound";
        public const string InstrumentalTag = "saberlyrics-instrumental";

        public static string Write(Lyrics lyrics, string note)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(lyrics.Title)) sb.Append("[ti:").Append(lyrics.Title).Append("]\n");
            if (!string.IsNullOrEmpty(lyrics.Artist)) sb.Append("[ar:").Append(lyrics.Artist).Append("]\n");
            if (!string.IsNullOrEmpty(lyrics.Album)) sb.Append("[al:").Append(lyrics.Album).Append("]\n");
            if (lyrics.Duration > 0) sb.Append("[length:").Append(TextUtil.FormatTimestamp(lyrics.Duration).Substring(0, 5)).Append("]\n");
            int offsetMs = (int)Math.Round(lyrics.OffsetSeconds * 1000.0);
            sb.Append("[offset:").Append(offsetMs >= 0 ? "+" : "").Append(offsetMs.ToString(CultureInfo.InvariantCulture)).Append("]\n");
            sb.Append("[re:SaberLyrics]\n");
            if (!string.IsNullOrEmpty(note)) sb.Append("[#:").Append(note.Replace("]", ")")).Append("]\n");
            sb.Append("[#:Edit freely. [offset:+500] shows lyrics 0.5 s earlier, [offset:-500] later. Delete this file to fetch again.]\n");

            var lines = lyrics.Lines;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                string ts = "[" + TextUtil.FormatTimestamp(line.Start) + "]";

                string voice = line.Vocalist == 2 ? "v2:" : "";
                if (line.HasWordTiming)
                {
                    sb.Append(ts).Append(voice).Append(WordTagged(line)).Append('\n');
                }
                else
                {
                    foreach (string part in line.Text.Split('\n'))
                    {
                        sb.Append(ts).Append(voice).Append(part).Append('\n');
                    }
                }

                // Background vocals ride along on a [bg:...] row right below their line.
                var bg = line.Background;
                if (bg != null && bg.Text.Length > 0)
                {
                    string body = bg.HasWordTiming
                        ? WordTagged(bg)
                        : "<" + TextUtil.FormatTimestamp(bg.Start) + ">" + bg.Text.Replace('\n', ' ') + (double.IsNaN(bg.End) ? "" : "<" + TextUtil.FormatTimestamp(bg.End) + ">");
                    sb.Append("[bg:").Append(body).Append("]\n");
                }

                if (line.HasExplicitEnd && !double.IsNaN(line.End))
                {
                    double nextStart = i + 1 < lines.Count ? lines[i + 1].Start : double.PositiveInfinity;
                    if (nextStart - line.End >= 0.3)
                    {
                        sb.Append('[').Append(TextUtil.FormatTimestamp(line.End)).Append("]\n");
                    }
                }
            }
            return sb.ToString();
        }

        private static string WordTagged(LyricLine line)
        {
            var syl = new List<LyricSyllable>(line.Syllables);
            syl.Sort((a, b) => a.CharStart.CompareTo(b.CharStart));
            string text = line.Text.Replace('\n', ' ');
            var sb = new StringBuilder();
            int cursor = 0;
            foreach (var s in syl)
            {
                int cs = Math.Max(cursor, Math.Min(s.CharStart, text.Length));
                int ce = Math.Max(cs, Math.Min(s.CharEnd, text.Length));
                if (cs > cursor) sb.Append(text, cursor, cs - cursor);
                sb.Append('<').Append(TextUtil.FormatTimestamp(s.Start)).Append('>');
                sb.Append(text, cs, ce - cs);
                cursor = ce;
            }
            if (cursor < text.Length) sb.Append(text, cursor, text.Length - cursor);

            double lastEnd = double.NaN;
            foreach (var s in syl)
            {
                if (!double.IsNaN(s.End) && (double.IsNaN(lastEnd) || s.End > lastEnd)) lastEnd = s.End;
            }
            if (!double.IsNaN(lastEnd)) sb.Append('<').Append(TextUtil.FormatTimestamp(lastEnd)).Append('>');
            return sb.ToString();
        }

        private static readonly System.Text.RegularExpressions.Regex OffsetTag =
            new System.Text.RegularExpressions.Regex(@"^\s*\[offset:[^\]]*\][^\S\n]*$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>Sets the [offset:] tag of an LRC document (positive = lyrics earlier), adding it if missing.</summary>
        public static string SetOffset(string lrc, int offsetMs)
        {
            string tag = "[offset:" + (offsetMs >= 0 ? "+" : "") + offsetMs.ToString(CultureInfo.InvariantCulture) + "]";
            if (OffsetTag.IsMatch(lrc)) return OffsetTag.Replace(lrc, tag, 1);
            return tag + "\n" + lrc;
        }

        public static string NotFoundStub(string title, string artist, string reason)
        {
            var sb = new StringBuilder();
            sb.Append("[ti:").Append(title).Append("]\n");
            sb.Append("[ar:").Append(artist).Append("]\n");
            sb.Append("[re:SaberLyrics]\n");
            sb.Append('[').Append(NotFoundTag).Append(':').Append(DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append("]\n");
            sb.Append("[#:").Append(reason.Replace("]", ")")).Append("]\n");
            sb.Append("[#:Paste synced LRC lyrics below (lines like [00:12.34]Some words) and SaberLyrics will use them.]\n");
            sb.Append("[#:Leave this file as it is and SaberLyrics will search LRCLIB again in a week.]\n");
            return sb.ToString();
        }

        public static string InstrumentalStub(string title, string artist, string source)
        {
            return "[ti:" + title + "]\n[ar:" + artist + "]\n[re:SaberLyrics]\n[" + InstrumentalTag + ":yes]\n[#:" + source + " lists this song as instrumental. Paste LRC lyrics here to override.]\n";
        }
    }
}
