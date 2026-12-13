using System;
using System.Collections.Generic;

namespace SaberLyrics.Core
{
    /// <summary>A stretch of text that is sung as one unit when estimating word timing.</summary>
    public sealed class TextUnit
    {
        public int CharStart;
        public int CharEnd;
        public double Weight;
        public double PauseAfter;
    }

    /// <summary>
    /// Turns parsed lyrics into display-ready lyrics: resolves end markers, merges translation lines,
    /// infers line end times, fills missing word end times, and estimates word timing for line-synced lyrics.
    /// </summary>
    public static class LyricsProcessor
    {
        /// <summary>Average time per sung syllable used for estimates.</summary>
        public const double SecondsPerSyllable = 0.26;

        public static void Finalize(Lyrics lyrics, double songLength)
        {
            var src = new List<LyricLine>(lyrics.Lines);
            StableSortByStart(src);

            var result = new List<LyricLine>();
            foreach (var line in src)
            {
                if (TextUtil.IsBlankOrMarker(line.Text))
                {
                    if (result.Count > 0)
                    {
                        var prev = result[result.Count - 1];
                        if (!prev.HasExplicitEnd || double.IsNaN(prev.End) || prev.End > line.Start)
                        {
                            prev.End = Math.Max(prev.Start + 0.1, line.Start);
                            prev.HasExplicitEnd = true;
                        }
                    }
                    continue;
                }

                // Two lines with the same timestamp are usually original + translation: show them together.
                if (result.Count > 0)
                {
                    var prev = result[result.Count - 1];
                    if (Math.Abs(prev.Start - line.Start) < 0.005 && !prev.HasWordTiming && prev.Background == null && line.Background == null)
                    {
                        prev.Text = prev.Text + "\n" + line.Text;
                        if (line.HasExplicitEnd && (!prev.HasExplicitEnd || line.End > prev.End))
                        {
                            prev.End = line.End;
                            prev.HasExplicitEnd = true;
                        }
                        continue;
                    }
                }
                if (HasDetachedFirstWord(line)) line.Syllables.Clear(); // fall back to estimated words
                if (line.Background != null && HasDetachedFirstWord(line.Background)) line.Background.Syllables.Clear();
                line.Syllables.Sort((a, b) => a.Start.CompareTo(b.Start));
                result.Add(line);
            }
            StableSortByStart(result);

            for (int i = 0; i < result.Count; i++)
            {
                var line = result[i];
                double nextStart = i + 1 < result.Count ? result[i + 1].Start : double.NaN;
                var units = Segment(line.Text);
                double est = EstimateSungDuration(units);

                if (line.HasWordTiming)
                {
                    double lastStart = double.MinValue, lastEnd = double.NaN;
                    foreach (var s in line.Syllables)
                    {
                        lastStart = Math.Max(lastStart, s.Start);
                        if (!double.IsNaN(s.End)) lastEnd = double.IsNaN(lastEnd) ? s.End : Math.Max(lastEnd, s.End);
                    }
                    double sungUntil = double.IsNaN(lastEnd) ? lastStart + 0.5 : lastEnd;
                    est = Math.Max(est * 0.5, sungUntil - line.Start);
                }

                if (!line.HasExplicitEnd || double.IsNaN(line.End))
                {
                    line.HasExplicitEnd = false;
                    if (!double.IsNaN(nextStart))
                    {
                        double window = nextStart - line.Start;
                        // A huge gap with no end marker is most likely an instrumental break.
                        if (window > Math.Max(10.0, est * 3.0 + 4.0))
                            line.End = line.Start + Math.Min(window - 4.0, Math.Max(est * 1.5, 4.0));
                        else
                            line.End = nextStart;
                    }
                    else
                    {
                        double end = line.Start + Math.Max(est * 1.4, 3.0);
                        if (songLength > 0) end = Math.Min(end, Math.Max(songLength, line.Start + 1.0));
                        line.End = end;
                    }
                }
                if (line.End < line.Start + 0.1) line.End = line.Start + 0.1;

                FixSyllableEnds(line);
                line.EstimatedSyllables = Estimate(line, units, est);
                FinalizeBackground(line, nextStart);
            }

            lyrics.Lines = result;
        }

        /// <summary>
        /// Gives background vocals their own timing and keeps the main line in focus until they finish.
        /// </summary>
        private static void FinalizeBackground(LyricLine line, double nextStart)
        {
            var bg = line.Background;
            if (bg == null) return;
            bg.Syllables.Sort((a, b) => a.Start.CompareTo(b.Start));
            if (bg.Syllables.Count > 0 && bg.Syllables[0].Start < bg.Start) bg.Start = bg.Syllables[0].Start;

            var units = Segment(bg.Text);
            double est = EstimateSungDuration(units);
            if (double.IsNaN(bg.End) || bg.End <= bg.Start)
            {
                double lastWord = double.NaN;
                foreach (var syl in bg.Syllables)
                {
                    double e = double.IsNaN(syl.End) ? syl.Start + 0.4 : syl.End;
                    if (double.IsNaN(lastWord) || e > lastWord) lastWord = e;
                }
                bg.End = double.IsNaN(lastWord) ? bg.Start + Math.Max(est, 0.6) : lastWord;
                if (!double.IsNaN(nextStart) && bg.End > nextStart && nextStart > bg.Start) bg.End = nextStart;
                bg.HasExplicitEnd = false;
            }
            FixSyllableEnds(bg);
            bg.EstimatedSyllables = Estimate(bg, units, est);

            // The line stays active while its background vocals are sung (no dots in between).
            if (bg.End > line.End)
            {
                line.End = !double.IsNaN(nextStart) && nextStart > line.Start ? Math.Min(bg.End, nextStart) : bg.End;
            }
        }

        private static void StableSortByStart(List<LyricLine> lines)
        {
            var indexed = new List<KeyValuePair<int, LyricLine>>();
            for (int i = 0; i < lines.Count; i++) indexed.Add(new KeyValuePair<int, LyricLine>(i, lines[i]));
            indexed.Sort((a, b) =>
            {
                int c = a.Value.Start.CompareTo(b.Value.Start);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            lines.Clear();
            foreach (var kv in indexed) lines.Add(kv.Value);
        }

        /// <summary>
        /// The signature of broken word timing: the first word is pinned seconds before the rest of the
        /// line, which is crammed in afterwards ("How" at 10.4 s, "can you see..." from 17.3 s).
        /// </summary>
        public static bool HasDetachedFirstWord(LyricLine line)
        {
            var s = new List<LyricSyllable>(line.Syllables);
            if (s.Count < 3) return false;
            s.Sort((a, b) => a.Start.CompareTo(b.Start));
            var gaps = new List<double>();
            for (int i = 1; i < s.Count - 1; i++) gaps.Add(s[i + 1].Start - s[i].Start);
            gaps.Sort();
            double median = gaps[gaps.Count / 2];
            if (median <= 0) median = 0.3;
            return s[1].Start - s[0].Start > Math.Max(3.0, median * 10.0);
        }

        private static void FixSyllableEnds(LyricLine line)
        {
            var syl = line.Syllables;
            for (int k = 0; k < syl.Count; k++)
            {
                var s = syl[k];
                if (double.IsNaN(s.End))
                {
                    if (k + 1 < syl.Count)
                    {
                        double gap = syl[k + 1].Start - s.Start;
                        if (gap > 3.0)
                        {
                            int sylCount = Math.Max(1, TextUtil.CountSyllables(SafeSub(line.Text, s.CharStart, s.CharEnd)));
                            gap = Math.Min(gap, Math.Max(1.5, sylCount * 0.6));
                        }
                        s.End = s.Start + gap;
                    }
                    else
                    {
                        s.End = line.HasExplicitEnd ? Math.Max(line.End, s.Start) : Math.Min(line.End, s.Start + 1.0);
                    }
                }
                if (s.End < s.Start + 0.03) s.End = s.Start + 0.03;
            }
        }

        private static string SafeSub(string s, int start, int end)
        {
            start = Math.Max(0, Math.Min(start, s.Length));
            end = Math.Max(start, Math.Min(end, s.Length));
            return s.Substring(start, end - start);
        }

        public static double EstimateSungDuration(List<TextUnit> units)
        {
            if (units.Count == 0) return 0.5;
            double w = 0;
            for (int i = 0; i < units.Count; i++)
            {
                w += units[i].Weight;
                if (i < units.Count - 1) w += units[i].PauseAfter;
            }
            return w * SecondsPerSyllable + 0.3;
        }

        private static List<LyricSyllable> Estimate(LyricLine line, List<TextUnit> units, double est)
        {
            var list = new List<LyricSyllable>();
            if (units.Count == 0) return list;

            double usable = Math.Max(0.15, (line.End - line.Start) * 0.94);

            double total = 0;
            for (int i = 0; i < units.Count; i++)
            {
                total += units[i].Weight;
                if (i < units.Count - 1) total += units[i].PauseAfter;
            }
            total = Math.Max(total, 1e-6);

            // Sing at a natural pace; when the line has time to spare, the last word is held
            // (phrases usually stretch at the end) and the words before it slow down a little.
            double natural = total * SecondsPerSyllable;
            double per, hold = 0;
            if (natural >= usable)
            {
                per = usable / total;
            }
            else
            {
                double slack = usable - natural;
                hold = Math.Min(slack * 0.85, 3.5);
                per = SecondsPerSyllable + Math.Min((slack - hold) / total, SecondsPerSyllable * 0.6);
            }

            double t = line.Start;
            for (int i = 0; i < units.Count; i++)
            {
                var u = units[i];
                bool last = i == units.Count - 1;
                double d = u.Weight * per + (last ? hold : 0);
                list.Add(new LyricSyllable(u.CharStart, u.CharEnd, t, t + d));
                t += d + (last ? 0 : u.PauseAfter * per);
            }
            return list;
        }

        /// <summary>Splits a line into sung units: words for spaced scripts, single characters for Han/kana.</summary>
        public static List<TextUnit> Segment(string text)
        {
            var units = new List<TextUnit>();
            if (string.IsNullOrEmpty(text)) return units;

            int n = text.Length;
            int i = 0;
            while (i < n)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                TextUnit last = units.Count > 0 ? units[units.Count - 1] : null;
                bool attached = last != null && last.CharEnd == i;

                if (TextUtil.IsCjkUnit(c))
                {
                    if (attached && TextUtil.IsKanaExtender(c))
                    {
                        last.CharEnd = i + 1;
                        last.Weight += 0.4;
                    }
                    else
                    {
                        units.Add(new TextUnit { CharStart = i, CharEnd = i + 1, Weight = TextUtil.IsKanji(c) ? 1.3 : 1.0 });
                    }
                    i++;
                    continue;
                }

                if (attached && (char.IsPunctuation(c) || char.IsSymbol(c)))
                {
                    last.CharEnd = i + 1;
                    last.PauseAfter += PauseFor(c);
                    i++;
                    continue;
                }

                int j = i;
                while (j < n && !char.IsWhiteSpace(text[j]) && !TextUtil.IsCjkUnit(text[j])) j++;
                string word = text.Substring(i, j - i);
                double pause = 0;
                for (int k = word.Length - 1; k >= 0 && (char.IsPunctuation(word[k]) || char.IsSymbol(word[k])); k--)
                {
                    pause += PauseFor(word[k]);
                }
                units.Add(new TextUnit
                {
                    CharStart = i,
                    CharEnd = j,
                    Weight = Math.Max(1, TextUtil.CountSyllables(word)),
                    PauseAfter = pause,
                });
                i = j;
            }
            return units;
        }

        private static double PauseFor(char c)
        {
            switch (c)
            {
                case ',': case ';': case ':': case '、': case '，': case '；':
                    return 0.35;
                case '.': case '!': case '?': case '。': case '！': case '？': case '…':
                    return 0.6;
                default:
                    return 0;
            }
        }
    }
}
