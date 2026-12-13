using System.Globalization;
using System.Text.RegularExpressions;

namespace SaberLyrics.Core
{
    /// <summary>SRT subtitles, the format used by older Beat Saber lyric mods (lyrics.srt in the map folder).</summary>
    public static class SrtParser
    {
        private static readonly Regex TimeLine = new Regex(@"(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})\s*-->\s*(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})", RegexOptions.Compiled);
        private static readonly Regex Tags = new Regex(@"<[^>]+>|\{[^}]+\}", RegexOptions.Compiled);

        public static Lyrics Parse(string text)
        {
            var lyrics = new Lyrics();
            if (string.IsNullOrEmpty(text)) return lyrics;

            string[] blocks = Regex.Split(text.Replace("\r\n", "\n").Replace('\r', '\n').Trim(), @"\n\s*\n");
            foreach (string block in blocks)
            {
                string[] rows = block.Split('\n');
                for (int i = 0; i < rows.Length; i++)
                {
                    Match m = TimeLine.Match(rows[i]);
                    if (!m.Success) continue;

                    double start = Seconds(m, 1);
                    double end = Seconds(m, 5);
                    var parts = new System.Collections.Generic.List<string>();
                    for (int j = i + 1; j < rows.Length; j++)
                    {
                        string t = Tags.Replace(rows[j], "").Trim();
                        if (t.Length > 0) parts.Add(t);
                    }
                    string lineText = string.Join(" ", parts.ToArray());
                    if (lineText.Length > 0)
                    {
                        lyrics.Lines.Add(new LyricLine { Text = lineText, Start = start, End = end, HasExplicitEnd = end > start });
                    }
                    break;
                }
            }
            lyrics.Lines.Sort((a, b) => a.Start.CompareTo(b.Start));
            return lyrics;
        }

        private static double Seconds(Match m, int g)
        {
            double h = double.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
            double mi = double.Parse(m.Groups[g + 1].Value, CultureInfo.InvariantCulture);
            double s = double.Parse(m.Groups[g + 2].Value, CultureInfo.InvariantCulture);
            string fs = m.Groups[g + 3].Value;
            double f = double.Parse(fs, CultureInfo.InvariantCulture) / System.Math.Pow(10, fs.Length);
            return h * 3600 + mi * 60 + s + f;
        }
    }
}
