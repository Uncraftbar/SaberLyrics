using System.Collections.Generic;

namespace SaberLyrics.Core
{
    /// <summary>One entry in the scrolling list: a lyric line or an instrumental break (the three dots).</summary>
    public sealed class TimelineItem
    {
        /// <summary>Index into <see cref="Lyrics.Lines"/>, or -1 for an interlude.</summary>
        public int LineIndex = -1;
        public double Start;
        public double End;

        public bool IsInterlude => LineIndex < 0;

        public override string ToString() => IsInterlude ? $"[dots {Start:0.00}-{End:0.00}]" : $"[line {LineIndex} {Start:0.00}-{End:0.00}]";
    }

    public sealed class Timeline
    {
        public readonly List<TimelineItem> Items = new List<TimelineItem>();
        public readonly Lyrics Lyrics;

        /// <summary>Shortest instrumental break that gets the dots.</summary>
        public const double MinInterlude = 3.5;

        /// <summary>The intro needs to be at least this long before the first line to show dots.</summary>
        public const double MinIntro = 4.0;

        public Timeline(Lyrics lyrics, bool interludes)
        {
            Lyrics = lyrics;
            var lines = lyrics.Lines;
            if (lines.Count == 0) return;

            if (interludes && lines[0].Start >= MinIntro)
            {
                Items.Add(new TimelineItem { Start = 0, End = lines[0].Start });
            }

            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                Items.Add(new TimelineItem { LineIndex = i, Start = line.Start, End = line.End });

                if (i + 1 < lines.Count && interludes)
                {
                    double gapStart = line.End;
                    double gapEnd = lines[i + 1].Start;
                    if (gapEnd - gapStart >= MinInterlude)
                    {
                        Items.Add(new TimelineItem { Start = gapStart, End = gapEnd });
                    }
                }
            }
        }

        public double LastEnd
        {
            get
            {
                if (Items.Count == 0) return 0;
                double end = 0;
                foreach (var item in Items)
                {
                    if (item.End > end) end = item.End;
                }
                return end;
            }
        }

        /// <summary>Index of the item that should sit in the focus slot at time <paramref name="t"/>.</summary>
        public int FindFocus(double t)
        {
            if (Items.Count == 0) return -1;
            int lo = 0, hi = Items.Count - 1, found = 0;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (Items[mid].Start <= t)
                {
                    found = mid;
                    lo = mid + 1;
                }
                else hi = mid - 1;
            }
            return found;
        }

        /// <summary>
        /// Distance from the focus item counted in lyric lines (interludes don't count).
        /// The focus item is 0, the next line is 1, the previous line is -1.
        /// </summary>
        public int LineRank(int focus, int index)
        {
            if (index == focus) return 0;
            int rank = 0;
            if (index > focus)
            {
                for (int i = focus + 1; i <= index; i++)
                {
                    if (!Items[i].IsInterlude) rank++;
                }
                return Items[index].IsInterlude ? rank + 1 : rank;
            }
            for (int i = focus - 1; i >= index; i--)
            {
                if (!Items[i].IsInterlude || i == index) rank--;
            }
            return rank;
        }
    }
}
