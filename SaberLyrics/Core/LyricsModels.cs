using System.Collections.Generic;

namespace SaberLyrics.Core
{
    /// <summary>
    /// A timed piece of a lyric line: a word, a syllable, or (in CJK text) a single character.
    /// Character indices point into <see cref="LyricLine.Text"/>.
    /// </summary>
    public sealed class LyricSyllable
    {
        public int CharStart;
        public int CharEnd;
        public double Start;
        public double End = double.NaN;

        public LyricSyllable() { }

        public LyricSyllable(int charStart, int charEnd, double start, double end)
        {
            CharStart = charStart;
            CharEnd = charEnd;
            Start = start;
            End = end;
        }

        public double Duration => End - Start;

        public override string ToString() => $"[{CharStart}..{CharEnd}) {Start:0.00}-{End:0.00}";
    }

    public sealed class LyricLine
    {
        public string Text = string.Empty;
        public double Start;
        public double End = double.NaN;

        /// <summary>True when the end time came from the source (a blank LRC marker or an end_ms field).</summary>
        public bool HasExplicitEnd;

        /// <summary>Word or syllable timing that came from the source. Empty for line-synced lyrics.</summary>
        public List<LyricSyllable> Syllables = new List<LyricSyllable>();

        /// <summary>Word timing guessed from the line duration. Filled in by <see cref="LyricsProcessor"/>.</summary>
        public List<LyricSyllable> EstimatedSyllables = new List<LyricSyllable>();

        public bool HasWordTiming => Syllables.Count > 0;

        /// <summary>Background vocals sung with or right after this line; shown smaller underneath it.</summary>
        public LyricLine Background;

        /// <summary>2 for the second singer of a duet (drawn on the right), otherwise 0.</summary>
        public int Vocalist;

        /// <summary>Appends another background part ("Yes" ... "Yes") to this line's background vocals.</summary>
        public void AddBackground(LyricLine bg)
        {
            if (bg == null || string.IsNullOrEmpty(bg.Text)) return;
            if (Background == null)
            {
                Background = bg;
                return;
            }
            int shift = Background.Text.Length + 1;
            Background.Text = Background.Text + " " + bg.Text;
            foreach (var syl in bg.Syllables)
                Background.Syllables.Add(new LyricSyllable(syl.CharStart + shift, syl.CharEnd + shift, syl.Start, syl.End));
            if (bg.Start < Background.Start) Background.Start = bg.Start;
            if (!double.IsNaN(bg.End) && (double.IsNaN(Background.End) || bg.End > Background.End))
            {
                Background.End = bg.End;
                Background.HasExplicitEnd = bg.HasExplicitEnd;
            }
        }

        public override string ToString() => $"{Start:0.00}-{End:0.00} {Text}";
    }

    public sealed class Lyrics
    {
        public List<LyricLine> Lines = new List<LyricLine>();

        /// <summary>From the LRC [offset:] tag, in seconds. Positive values show lyrics earlier.</summary>
        public double OffsetSeconds;

        public string Title = string.Empty;
        public string Artist = string.Empty;
        public string Album = string.Empty;

        /// <summary>Track length in seconds when the source states it, otherwise 0.</summary>
        public double Duration;

        public bool Instrumental;

        /// <summary>Human readable origin, e.g. "LRCLIB #12345" or a file name.</summary>
        public string Source = string.Empty;

        /// <summary>The .lrc file that timing adjustments are written to (may not exist yet).</summary>
        public string SavePath;

        public bool HasWordTiming
        {
            get
            {
                foreach (var line in Lines)
                {
                    if (line.HasWordTiming) return true;
                }
                return false;
            }
        }
    }
}
