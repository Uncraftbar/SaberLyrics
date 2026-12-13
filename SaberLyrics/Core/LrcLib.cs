using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace SaberLyrics.Core
{
    /// <summary>One lyrics record from the LRCLIB API.</summary>
    public sealed class LrcLibRecord
    {
        /// <summary>"lrclib" or "lastwave".</summary>
        public string Provider = "lrclib";

        /// <summary>Lyrics already parsed by the provider (LastWave sends structured lines).</summary>
        public Lyrics Preparsed;

        public string Key => Provider + ":" + Id;

        public long Id;
        public string TrackName = string.Empty;
        public string ArtistName = string.Empty;
        public string AlbumName = string.Empty;
        public double Duration;
        public bool Instrumental;
        public bool HasWordSync;
        public string PlainLyrics;
        public string SyncedLyrics;
        public string Lyricsfile;

        /// <summary>Set by the matcher when the word timing shows the broken-tool signature.</summary>
        public bool WordTimingSuspect;

        /// <summary>True when the lyrics mark background vocals or duet parts (richer, more Apple-like display).</summary>
        public bool HasVocalParts;

        private Lyrics _parsedLyricsfile;
        private bool _lyricsfileParsed;

        internal Lyrics ParsedLyricsfile()
        {
            if (Preparsed != null) return Preparsed;
            if (_lyricsfileParsed) return _parsedLyricsfile;
            _lyricsfileParsed = true;
            if (string.IsNullOrEmpty(Lyricsfile)) return null;
            try
            {
                _parsedLyricsfile = LyricsfileParser.Parse(Lyricsfile);
            }
            catch (Exception)
            {
                _parsedLyricsfile = null;
            }
            return _parsedLyricsfile;
        }

        /// <summary>True when any line's first word is pinned seconds before the rest of it.</summary>
        internal bool CheckWordTimingSuspect()
        {
            var l = HasWordSync ? ParsedLyricsfile() : null;
            if (l == null) return false;
            foreach (var line in l.Lines)
            {
                if (LyricsProcessor.HasDetachedFirstWord(line)) return true;
            }
            return false;
        }

        public bool HasSynced =>
            (Preparsed != null && Preparsed.Lines.Count > 0) ||
            !string.IsNullOrWhiteSpace(SyncedLyrics) ||
            (!string.IsNullOrEmpty(Lyricsfile) && Lyricsfile.Contains("start_ms"));

        public static LrcLibRecord FromJson(JToken t)
        {
            return new LrcLibRecord
            {
                Id = (long?)t["id"] ?? 0,
                TrackName = (string)t["trackName"] ?? (string)t["name"] ?? string.Empty,
                ArtistName = (string)t["artistName"] ?? string.Empty,
                AlbumName = (string)t["albumName"] ?? string.Empty,
                Duration = (double?)t["duration"] ?? 0,
                Instrumental = (bool?)t["instrumental"] ?? false,
                HasWordSync = (bool?)t["hasWordSync"] ?? false,
                PlainLyrics = (string)t["plainLyrics"],
                SyncedLyrics = (string)t["syncedLyrics"],
                Lyricsfile = (string)t["lyricsfile"],
            };
        }

        public static List<LrcLibRecord> ParseSearch(string json)
        {
            var list = new List<LrcLibRecord>();
            if (string.IsNullOrWhiteSpace(json)) return list;
            JToken root = JToken.Parse(json);
            if (root is JArray arr)
            {
                foreach (JToken t in arr) list.Add(FromJson(t));
            }
            else if (root is JObject obj && obj["id"] != null)
            {
                list.Add(FromJson(obj));
            }
            return list;
        }

        /// <summary>Best lyrics in this record: word-synced Lyricsfile first, then synced LRC.</summary>
        public Lyrics ToLyrics()
        {
            Lyrics result = null;
            if (Preparsed != null)
            {
                result = Clone(Preparsed);
                if (WordTimingSuspect)
                {
                    foreach (var line in result.Lines)
                    {
                        line.Syllables.Clear();
                        line.Background?.Syllables.Clear();
                    }
                }
            }
            else if (!string.IsNullOrEmpty(Lyricsfile) && (HasWordSync || string.IsNullOrWhiteSpace(SyncedLyrics)))
            {
                var parsed = ParsedLyricsfile();
                if (parsed != null && parsed.Lines.Count > 0)
                {
                    // Re-parse so the cached copy stays untouched by later processing.
                    result = LyricsfileParser.Parse(Lyricsfile);
                    if (WordTimingSuspect)
                    {
                        foreach (var line in result.Lines) line.Syllables.Clear();
                    }
                }
            }
            if (result == null && !string.IsNullOrWhiteSpace(SyncedLyrics))
            {
                result = LrcParser.Parse(SyncedLyrics);
            }
            if (result == null) result = new Lyrics();

            result.Title = TrackName;
            result.Artist = ArtistName;
            result.Album = AlbumName;
            if (Duration > 0) result.Duration = Duration;
            result.Instrumental = Instrumental;
            string provider = Provider == "lastwave" ? "LastWave" : "LRCLIB";
            result.Source = $"{provider} #{Id}" + (result.HasWordTiming ? " (word-synced)" : WordTimingSuspect ? " (line-synced; its word timing looked broken)" : " (line-synced)");
            return result;
        }

        private static Lyrics Clone(Lyrics src)
        {
            var copy = new Lyrics { OffsetSeconds = src.OffsetSeconds, Title = src.Title, Artist = src.Artist, Album = src.Album, Duration = src.Duration, Instrumental = src.Instrumental };
            foreach (var l in src.Lines)
            {
                copy.Lines.Add(CloneLine(l));
            }
            return copy;
        }

        private static LyricLine CloneLine(LyricLine l)
        {
            var nl = new LyricLine { Text = l.Text, Start = l.Start, End = l.End, HasExplicitEnd = l.HasExplicitEnd, Vocalist = l.Vocalist };
            foreach (var syl in l.Syllables) nl.Syllables.Add(new LyricSyllable(syl.CharStart, syl.CharEnd, syl.Start, syl.End));
            if (l.Background != null) nl.Background = CloneLine(l.Background);
            return nl;
        }

        /// <summary>Parses a LastWave /v1/lyrics response (https://clashgram.org/docs).</summary>
        public static LrcLibRecord FromLastWave(string json)
        {
            var o = JToken.Parse(json) as JObject;
            if (o == null || !(o["lines"] is JArray lines)) return null;
            var lyrics = new Lyrics();
            var main = new List<LyricLine>();
            var background = new List<LyricLine>();
            foreach (JToken lt in lines)
            {
                double? start = (double?)lt["start"];
                if (!start.HasValue) continue;
                bool isBg = (bool?)lt["isBg"] ?? false;
                var line = new LyricLine { Text = ((string)lt["text"] ?? string.Empty).Trim(), Start = start.Value / 1000.0 };
                if (string.Equals((string)lt["vocalist"], "v2", StringComparison.OrdinalIgnoreCase)) line.Vocalist = 2;
                double? end = (double?)lt["end"];
                if (end.HasValue && end.Value >= start.Value)
                {
                    line.End = end.Value / 1000.0;
                    line.HasExplicitEnd = true;
                }
                if (lt["words"] is JArray words && words.Count > 0)
                {
                    var texts = new List<string>();
                    var starts = new List<double>();
                    var ends = new List<double>();
                    foreach (JToken w in words)
                    {
                        double? ws = (double?)w["start"];
                        if (!ws.HasValue) continue;
                        double? we = (double?)w["end"];
                        texts.Add((string)w["text"] ?? string.Empty);
                        starts.Add(ws.Value / 1000.0);
                        ends.Add(we.HasValue && we.Value >= ws.Value ? we.Value / 1000.0 : double.NaN);
                    }
                    if (isBg)
                    {
                        StripWrappingParens(texts);
                        line.Text = StripWrappingParens(line.Text);
                    }
                    LyricsfileParser.SetWords(line, texts, starts, ends, line.Text);
                }
                else if (isBg)
                {
                    line.Text = StripWrappingParens(line.Text);
                }
                if (line.Text.Length == 0) continue;
                (isBg ? background : main).Add(line);
            }
            main.Sort((a, b) => a.Start.CompareTo(b.Start));
            background.Sort((a, b) => a.Start.CompareTo(b.Start));

            // Background vocals belong to the main line that is playing (or just played) when they start.
            foreach (var bg in background)
            {
                LyricLine owner = null;
                foreach (var m in main)
                {
                    if (m.Start <= bg.Start + 0.05) owner = m;
                    else break;
                }
                if (owner != null) owner.AddBackground(bg);
                else main.Add(bg);
            }
            main.Sort((a, b) => a.Start.CompareTo(b.Start));
            lyrics.Lines.AddRange(main);

            bool parts = false;
            foreach (var l in lyrics.Lines)
            {
                if (l.Background != null || l.Vocalist == 2) { parts = true; break; }
            }

            return new LrcLibRecord
            {
                HasVocalParts = parts,
                Provider = "lastwave",
                Id = (long?)o["id"] ?? 0,
                TrackName = (string)o["title"] ?? string.Empty,
                ArtistName = (string)o["artist"] ?? string.Empty,
                AlbumName = (string)o["album"] ?? string.Empty,
                Duration = ((double?)o["durationMs"] ?? 0) / 1000.0,
                HasWordSync = string.Equals((string)o["syncType"], "word", StringComparison.OrdinalIgnoreCase) && lyrics.HasWordTiming,
                Preparsed = lyrics,
            };
        }

        private static void StripWrappingParens(List<string> texts)
        {
            if (texts.Count == 0) return;
            string first = texts[0].TrimStart(), last = texts[texts.Count - 1].TrimEnd();
            if (!first.StartsWith("(") || !last.EndsWith(")")) return;
            texts[0] = first.Substring(1);
            int li = texts.Count - 1;
            texts[li] = texts[li].TrimEnd();
            texts[li] = texts[li].Substring(0, texts[li].Length - 1);
        }

        private static string StripWrappingParens(string text)
        {
            string t = text.Trim();
            return t.Length > 2 && t[0] == '(' && t[t.Length - 1] == ')' ? t.Substring(1, t.Length - 2).Trim() : t;
        }

        public static string LastWaveUrl(string title, string artist, double duration = 0)
        {
            string url = "https://clashgram.org/v1/lyrics?title=" + Uri.EscapeDataString(title ?? string.Empty) + "&artist=" + Uri.EscapeDataString(artist ?? string.Empty);
            if (duration > 0) url += "&duration=" + Math.Round(duration).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return url;
        }

        public override string ToString() => $"{(Provider == "lastwave" ? "LastWave" : "LRCLIB")} #{Id} {ArtistName} - {TrackName} [{AlbumName}] {Duration:0}s{(HasWordSync ? " words" : "")}{(Instrumental ? " instrumental" : "")}";
    }

    public sealed class LrcLibQuery
    {
        public string Track;
        public string Artist;
        public string Q;

        public string ToUrl()
        {
            const string api = "https://lrclib.net/api/search?";
            if (!string.IsNullOrEmpty(Q)) return api + "q=" + Uri.EscapeDataString(Q);
            string url = api + "track_name=" + Uri.EscapeDataString(Track ?? string.Empty);
            if (!string.IsNullOrEmpty(Artist)) url += "&artist_name=" + Uri.EscapeDataString(Artist);
            return url;
        }

        public override string ToString() => Q != null ? $"q=\"{Q}\"" : $"track=\"{Track}\" artist=\"{Artist}\"";
    }

    /// <summary>Builds LRCLIB searches for a Beat Saber level and picks the best matching record.</summary>
    public static class LrcLibMatcher
    {
        /// <summary>Records below this score are rejected outright.</summary>
        public const double MinAcceptScore = 60;

        /// <summary>A record this good stops further searching.</summary>
        public const double GoodEnoughScore = 150;

        public static List<LrcLibQuery> BuildQueries(string title, string subTitle, string artist)
        {
            var list = new List<LrcLibQuery>();
            var seen = new HashSet<string>();
            title = (title ?? string.Empty).Trim();
            artist = (artist ?? string.Empty).Trim();
            string clean = TextUtil.CleanTitle(title);
            string primary = TextUtil.PrimaryArtist(artist);

            void Add(string track, string art)
            {
                if (string.IsNullOrWhiteSpace(track)) return;
                string key = "t|" + track.ToLowerInvariant() + "|" + (art ?? string.Empty).ToLowerInvariant();
                if (seen.Add(key)) list.Add(new LrcLibQuery { Track = track, Artist = art });
            }

            void AddQ(string q)
            {
                q = (q ?? string.Empty).Trim();
                if (q.Length < 2) return;
                if (seen.Add("q|" + q.ToLowerInvariant())) list.Add(new LrcLibQuery { Q = q });
            }

            if (artist.Length > 0)
            {
                Add(title, artist);
                Add(clean, artist);
                Add(clean, primary);
                AddQ(clean + " " + primary);
            }
            else
            {
                AddQ(clean);
            }

            // Mappers sometimes put the real title in the subtitle ("Song [Artist Remix]" etc.).
            if (!string.IsNullOrWhiteSpace(subTitle) && artist.Length > 0)
            {
                string sub = TextUtil.CleanTitle(subTitle);
                if (sub.Length > 1 && !sub.StartsWith("feat", StringComparison.OrdinalIgnoreCase))
                    AddQ(clean + " " + sub);
            }
            return list;
        }

        public static double Score(LrcLibRecord r, string title, string artist, double duration)
        {
            if (!r.HasSynced && !r.Instrumental) return double.NegativeInfinity;

            double score = 0;
            double dd = double.NaN;
            if (duration > 0 && r.Duration > 0)
            {
                dd = Math.Abs(r.Duration - duration);
                // A few seconds off is usually a trimmed fade-out, not different timing; the consensus check
                // below catches real timing differences.
                if (dd <= 5) score += 100;
                else if (dd <= 8) score += 75;
                else if (dd <= 12) score += 35;
                else if (dd <= 25) score += 0;
                else score -= 40 + dd;
            }

            string nt = TextUtil.NormalizeForMatch(title);
            string nct = TextUtil.NormalizeForMatch(TextUtil.CleanTitle(title));
            string nrt = TextUtil.NormalizeForMatch(r.TrackName);
            string nrct = TextUtil.NormalizeForMatch(TextUtil.CleanTitle(r.TrackName));
            if (nrt.Length > 0 && (nrt == nt || nrct == nct)) score += 40;
            else if (nrct.Length > 0 && nct.Length > 0 && (nrct.Contains(nct) || nct.Contains(nrct))) score += 20;
            else if (TokenOverlap(nct, nrct) >= 0.6) score += 5;
            else score -= 80; // a different song, however well the length matches

            string na = TextUtil.NormalizeForMatch(artist);
            if (na.Length > 0)
            {
                string nra = TextUtil.NormalizeForMatch(r.ArtistName);
                string npa = TextUtil.NormalizeForMatch(TextUtil.PrimaryArtist(artist));
                string nrpa = TextUtil.NormalizeForMatch(TextUtil.PrimaryArtist(r.ArtistName));
                if (nra.Length > 0 && nra == na) score += 30;
                else if ((npa.Length > 0 && nra.Contains(npa)) || (nrpa.Length > 0 && na.Contains(nrpa))) score += 18;
                else score -= 25;
            }

            if (r.HasWordSync && !r.WordTimingSuspect) score += (!double.IsNaN(dd) && dd <= 8) ? 25 : 8;
            if (r.WordTimingSuspect) score -= 20;

            // Demos, live takes, remixes etc. are different recordings with different timing.
            if (VariantWords.IsMatch(r.TrackName ?? string.Empty) && !VariantWords.IsMatch(title ?? string.Empty)) score -= 60;
            if (r.HasSynced) score += 5;
            if (r.HasVocalParts && !r.WordTimingSuspect) score += 6;
            if (r.Instrumental) score -= 5;
            return score;
        }

        private static readonly System.Text.RegularExpressions.Regex VariantWords = new System.Text.RegularExpressions.Regex(
            @"\b(demo|live|acoustic|session|remix|mix|instrumental|karaoke|cover|sped up|slowed|nightcore|piano version|orchestral|unplugged|reprise|8d|extended)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static double TokenOverlap(string a, string b)
        {
            if (a.Length == 0 || b.Length == 0) return 0;
            var ta = new HashSet<string>(a.Split(' '));
            var tb = new HashSet<string>(b.Split(' '));
            int common = 0;
            foreach (string t in ta)
            {
                if (tb.Contains(t)) common++;
            }
            return common / (double)Math.Max(ta.Count, tb.Count);
        }

        /// <summary>
        /// Picks the best record. Besides title, artist and length, each candidate's line timing is
        /// compared with the consensus of the other candidates: LRCLIB often holds several syncs of the
        /// same song, and a badly timed one can otherwise win on length alone.
        /// </summary>
        public static LrcLibRecord Pick(IEnumerable<LrcLibRecord> records, string title, string artist, double duration, out double bestScore)
        {
            return Pick(records, title, artist, duration, out bestScore, out _);
        }

        public static LrcLibRecord Pick(IEnumerable<LrcLibRecord> records, string title, string artist, double duration, out double bestScore, out double timingDeviation)
        {
            var list = new List<LrcLibRecord>(records);
            var scores = new double[list.Count];
            var deviations = new double[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                // Only inspect word timing of records that could plausibly win.
                if (r.HasWordSync && Score(r, title, artist, duration) >= MinAcceptScore - 60) r.WordTimingSuspect = r.CheckWordTimingSuspect();
                scores[i] = Score(r, title, artist, duration);
                deviations[i] = double.NaN;
            }

            ApplyConsensus(list, scores, deviations);

            LrcLibRecord best = null;
            bestScore = double.NegativeInfinity;
            timingDeviation = double.NaN;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                double s = scores[i];
                bool better = s > bestScore;
                if (!better && s == bestScore && best != null)
                    better = r.HasVocalParts != best.HasVocalParts ? r.HasVocalParts : r.Id < best.Id;
                if (better)
                {
                    bestScore = s;
                    best = r;
                    timingDeviation = deviations[i];
                }
            }
            return bestScore >= MinAcceptScore ? best : null;
        }

        /// <summary>How far (median, seconds) a sync may stray from the consensus before it loses points.</summary>
        public const double TimingTolerance = 0.25;

        private static void ApplyConsensus(List<LrcLibRecord> list, double[] scores, double[] deviations)
        {
            var anchors = new List<KeyValuePair<string, double>>[list.Count];
            int usable = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (scores[i] < MinAcceptScore - 60 || list[i].Instrumental || !list[i].HasSynced) continue;
                anchors[i] = Anchors(list[i]);
                if (anchors[i] != null && anchors[i].Count >= 4) usable++;
            }
            if (usable < 3) return;

            var times = new Dictionary<string, List<double>>();
            foreach (var a in anchors)
            {
                if (a == null) continue;
                foreach (var kv in a)
                {
                    if (!times.TryGetValue(kv.Key, out var l)) times[kv.Key] = l = new List<double>();
                    l.Add(kv.Value);
                }
            }
            var consensus = new Dictionary<string, double>();
            foreach (var kv in times)
            {
                if (kv.Value.Count >= 3) consensus[kv.Key] = Median(kv.Value);
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (anchors[i] == null) continue;
                var devs = new List<double>();
                foreach (var kv in anchors[i])
                {
                    if (consensus.TryGetValue(kv.Key, out double c)) devs.Add(Math.Abs(kv.Value - c));
                }
                if (devs.Count < 4) continue;
                double dev = Median(devs);
                deviations[i] = dev;
                scores[i] -= Math.Min(3.0, Math.Max(0.0, dev - TimingTolerance)) * 30.0;
            }
        }

        /// <summary>Line start times keyed by normalized text plus occurrence ("chorus line#2").</summary>
        private static List<KeyValuePair<string, double>> Anchors(LrcLibRecord r)
        {
            Lyrics lyrics = r.Preparsed;
            try
            {
                if (lyrics == null && !string.IsNullOrWhiteSpace(r.SyncedLyrics)) lyrics = LrcParser.Parse(r.SyncedLyrics);
                else if (lyrics == null && !string.IsNullOrEmpty(r.Lyricsfile)) lyrics = LyricsfileParser.Parse(r.Lyricsfile);
            }
            catch (Exception)
            {
                return null;
            }
            if (lyrics == null) return null;

            var seen = new Dictionary<string, int>();
            var result = new List<KeyValuePair<string, double>>();
            foreach (var line in lyrics.Lines)
            {
                string norm = TextUtil.NormalizeForMatch(line.Text);
                if (norm.Length < 4) continue;
                seen.TryGetValue(norm, out int n);
                seen[norm] = n + 1;
                result.Add(new KeyValuePair<string, double>(norm + "#" + n, line.Start));
            }
            return result;
        }

        private static double Median(List<double> values)
        {
            var v = new List<double>(values);
            v.Sort();
            int n = v.Count;
            if (n == 0) return double.NaN;
            return n % 2 == 1 ? v[n / 2] : (v[n / 2 - 1] + v[n / 2]) * 0.5;
        }
    }
}
