using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using SaberLyrics.Core;

namespace SaberLyrics.Tests
{
    internal static class Program
    {
        private static int _failed;
        private static int _passed;

        private static void Check(bool condition, string what)
        {
            if (condition) { _passed++; }
            else { _failed++; Console.WriteLine("  FAIL: " + what); }
        }

        private static void Near(double actual, double expected, string what, double tol = 0.011)
        {
            Check(Math.Abs(actual - expected) <= tol, $"{what}: expected {expected:0.000}, got {actual:0.000}");
        }

        private static void Section(string name) => Console.WriteLine("== " + name);

        private static string DataDir => Path.Combine(AppContext.BaseDirectory, "Data");

        private static string Data(string name) => File.ReadAllText(Path.Combine(DataDir, name));

        /// <summary>
        /// Recorded LRCLIB/LastWave responses. They contain song lyrics, so they are not in the repository;
        /// without them the tests that replay real matching cases are skipped.
        /// </summary>
        private static bool HaveFixtures => File.Exists(Path.Combine(DataDir, "thunder.lyricsfile.yaml"));

        private static int Main(string[] args)
        {
            TestLrcBasic();
            TestEnhancedLrc();
            TestYamlEdgeCases();
            TestSegmentation();
            TestTextUtil();
            TestSrt();
            TestBackgroundDuetRoundTrip();
            if (HaveFixtures)
            {
                TestLyricsfileThunder();
                TestMatcher();
                TestWriterRoundTrip();
                TestBackgroundAndDuets();
            }
            else
            {
                Console.WriteLine("== Recorded API responses not found in Data/: skipping the matching tests (use --live to test against the real APIs)");
            }
            if (args.Contains("--live")) TestLive();

            Console.WriteLine($"\n{_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }

        private static void TestLrcBasic()
        {
            Section("LRC basic");
            string lrc = "[ti:Song]\n[ar:Artist]\n[offset:+250]\n[00:01.00]Hello world\n[00:03.50][00:10.00]Chorus line\n[00:05.00]\n[00:12.00]Last line\n";
            var l = LrcParser.Parse(lrc);
            Check(l.Title == "Song" && l.Artist == "Artist", "metadata");
            Near(l.OffsetSeconds, 0.25, "offset");
            Check(l.Lines.Count == 5, "raw line count 5, got " + l.Lines.Count);

            LyricsProcessor.Finalize(l, 30);
            Check(l.Lines.Count == 4, "final line count 4, got " + l.Lines.Count);
            Near(l.Lines[0].End, 3.5, "line0 end = next start");
            Near(l.Lines[1].End, 5.0, "line1 end from blank marker");
            Check(l.Lines[1].HasExplicitEnd, "line1 explicit end");
            Near(l.Lines[2].Start, 10.0, "repeated chorus start");

            var tl = new Timeline(l, true);
            Check(tl.Items.Count == 5, "timeline items 5, got " + tl.Items.Count + " " + string.Join(",", tl.Items));
            Check(tl.Items[2].IsInterlude, "interlude at index 2");
            Check(tl.FindFocus(0.5) == 0, "focus before first line");
            Check(tl.FindFocus(6) == 2, "focus in interlude");
            Check(tl.FindFocus(10.0) == 3, "focus on repeated chorus");
            Check(tl.LineRank(2, 3) == 1, "rank after interlude");
            Check(tl.LineRank(2, 1) == -1, "rank before interlude");
            Check(tl.LineRank(1, 3) == 1, "interlude does not count as a line");

            var intro = LrcParser.Parse("[00:08.00]First\n[00:10.00]Second\n");
            LyricsProcessor.Finalize(intro, 20);
            var tl2 = new Timeline(intro, true);
            Check(tl2.Items[0].IsInterlude && tl2.Items[0].End == 8.0, "intro dots before a late first line");

            var markers = LrcParser.Parse("[00:01.00]Sing\n[00:03.00]♪\n[00:09.00]Again\n");
            LyricsProcessor.Finalize(markers, 20);
            Check(markers.Lines.Count == 2, "music note line is a marker");
            Near(markers.Lines[0].End, 3.0, "♪ ends the previous line");

            var trans = LrcParser.Parse("[00:01.00]Original\n[00:01.00]Translation\n[00:04.00]Next\n");
            LyricsProcessor.Finalize(trans, 20);
            Check(trans.Lines.Count == 2 && trans.Lines[0].Text == "Original\nTranslation", "same-time lines merge");
        }

        private static void TestEnhancedLrc()
        {
            Section("Enhanced LRC");
            var l = LrcParser.Parse("[00:01.00]<00:01.00>Hello <00:01.50>big <00:02.00>world<00:02.80>\n[00:04.00]Next\n");
            var line = l.Lines[0];
            Check(line.Text == "Hello big world", "text rebuilt: '" + line.Text + "'");
            Check(line.Syllables.Count == 3, "3 syllables");
            if (line.Syllables.Count == 3)
            {
                var s = line.Syllables;
                Check(s[0].CharStart == 0 && s[0].CharEnd == 5, "syl0 range " + s[0]);
                Check(s[1].CharStart == 6 && s[1].CharEnd == 9, "syl1 range " + s[1]);
                Check(s[2].CharStart == 10 && s[2].CharEnd == 15, "syl2 range " + s[2]);
                Near(s[0].End, 1.5, "syl0 end");
                Near(s[2].End, 2.8, "trailing tag ends last word");
            }

            var l2 = LrcParser.Parse("[00:01.00]Hello <00:01.50>world\n[00:03.00]x\n");
            LyricsProcessor.Finalize(l2, 10);
            var s2 = l2.Lines[0].Syllables;
            Check(s2.Count == 2 && s2[0].Start == 1.0 && s2[1].CharStart == 6, "untagged first word starts at line time");
            Check(!double.IsNaN(s2[1].End) && s2[1].End <= 3.0 + 1e-9, "last word end filled");

            var l3 = LrcParser.Parse("[00:01.00]<00:01.00>beau<00:01.20>ti<00:01.40>ful<00:01.60> <00:02.00>day<00:02.50>\n");
            var s3 = l3.Lines[0].Syllables;
            Check(l3.Lines[0].Text == "beautiful day", "syllable-level text");
            Check(s3.Count == 4, "4 syllables, got " + s3.Count);
            if (s3.Count == 4) Near(s3[2].End, 1.6, "timed space closes 'ful'");
        }

        private static void TestLyricsfileThunder()
        {
            Section("Lyricsfile (Thunder from LRCLIB)");
            var l = LyricsfileParser.Parse(Data("thunder.lyricsfile.yaml"));
            Check(l != null, "parsed");
            if (l == null) return;
            Check(l.Title == "Thunder" && l.Artist == "Imagine Dragons", "metadata");
            Near(l.Duration, 187.0, "duration");
            Check(l.Lines.Count > 30, "many lines: " + l.Lines.Count);
            var first = l.Lines[0];
            Check(first.Text == "Just a young gun with a quick fuse", "first line text: '" + first.Text + "'");
            Near(first.Start, 0.57, "first start");
            Near(first.End, 2.147, "first end");
            Check(first.Syllables.Count == 8, "8 words, got " + first.Syllables.Count);
            if (first.Syllables.Count == 8)
            {
                Check(first.Text.Substring(first.Syllables[0].CharStart, first.Syllables[0].CharEnd - first.Syllables[0].CharStart) == "Just", "word 0 is 'Just'");
                Check(first.Text.Substring(first.Syllables[7].CharStart, first.Syllables[7].CharEnd - first.Syllables[7].CharStart) == "fuse", "word 7 is 'fuse'");
            }
            Check(l.HasWordTiming, "has word timing");

            LyricsProcessor.Finalize(l, 187);
            bool allEnds = l.Lines.All(x => x.Syllables.All(s => !double.IsNaN(s.End) && s.End >= s.Start));
            Check(allEnds, "every word has an end");
            Near(l.Lines[0].Syllables[7].End, 2.147, "last word ends at line end");
            bool monotonic = l.Lines.Zip(l.Lines.Skip(1), (a, b) => a.Start <= b.Start).All(x => x);
            Check(monotonic, "lines sorted");
            var tl = new Timeline(l, true);
            Console.WriteLine($"  {l.Lines.Count} lines, {tl.Items.Count(i => i.IsInterlude)} interludes");
        }

        private static void TestYamlEdgeCases()
        {
            Section("YAML edge cases");
            string yaml = "version: '1.0'\n# comment\nmetadata:\n  title: \"Don\\u2019t Stop\" # trailing comment\n  artist: 'It''s Me'\n  duration_ms: 1000\n  instrumental: false\nlines:\n  - text: \"Say \\\"hi\\\"\"\n    start_ms: 100\n    words:\n      - text: 'Say '\n        start_ms: 100\n        end_ms: 400\n      - text: '\"hi\"'\n        start_ms: 400\n  - text: plain text: with colon\n    start_ms: 900\nplain: |\n  line one\n\n  line two\n";
            var root = MiniYaml.AsMap(MiniYaml.Parse(yaml));
            Check(root != null, "root map");
            var meta = MiniYaml.AsMap(root?["metadata"]);
            Check(MiniYaml.GetString(meta, "title") == "Don’t Stop", "double-quoted unicode escape: " + MiniYaml.GetString(meta, "title"));
            Check(MiniYaml.GetString(meta, "artist") == "It's Me", "single-quote escape");
            Check(MiniYaml.GetString(root, "plain") == "line one\n\nline two\n", "literal block: [" + MiniYaml.GetString(root, "plain") + "]");
            var l = LyricsfileParser.Parse(yaml);
            Check(l.Lines.Count == 2, "2 lines");
            Check(l.Lines[0].Text == "Say \"hi\"", "line text from words: " + l.Lines[0].Text);
            Check(l.Lines[1].Text == "plain text: with colon", "colon inside plain scalar: " + l.Lines[1].Text);

            string spec = "version: '1.0'\n\nmetadata:\n  title: 'Example Song'\n  artist: 'Example Artist'\n  language: 'en'\n  instrumental: false\n\nlines:\n  - text: 'Hello world'\n    start_ms: 1200\n    end_ms: 2800\n    words:\n      - text: 'Hello '\n        start_ms: 1200\n        end_ms: 1900\n      - text: 'world'\n        start_ms: 1900\n        end_ms: 2800\n\nplain: |\n  Hello world\n";
            var ls = LyricsfileParser.Parse(spec);
            Check(ls != null && ls.Lines.Count == 1 && ls.Lines[0].Syllables.Count == 2, "spec example");
            if (ls != null && ls.Lines.Count == 1) Near(ls.Lines[0].Syllables[1].End, 2.8, "spec word end");
        }

        private static void TestMatcher()
        {
            Section("LRCLIB matcher");
            var records = LrcLibRecord.ParseSearch(Data("believer_search.json"));
            Check(records.Count == 20, "20 records");
            var best = LrcLibMatcher.Pick(records, "Believer", "Imagine Dragons", 204.2, out double score);
            Check(best != null, "picked one");
            if (best != null)
            {
                Check(Math.Abs(best.Duration - 204) < 1, "duration match: " + best);
                Console.WriteLine($"  picked {best} score {score:0}");
            }
            var chop = LrcLibRecord.ParseSearch(Data("chopsuey_search.json"));
            var chopPick = LrcLibMatcher.Pick(chop, "Chop Suey!", "System Of A Down", 206.5, out double chopScore, out double chopDev);
            Check(chopPick != null && chopPick.Id != 3920696, $"consensus rejects the off-timed 207 s sync (picked {chopPick})");
            Check(chopPick != null && chopDev < 0.5, $"picked sync is close to consensus (dev {chopDev:0.00} s)");
            Console.WriteLine($"  Chop Suey: picked {chopPick} score {chopScore:0} deviation {chopDev:0.00}s");

            // Bring Me to Life: the first search page only holds broken word syncs; the remaster search finds clean ones.
            var firstPage = LrcLibRecord.ParseSearch(Data("bringmetolife_search.json"));
            var bad = firstPage.First(r => r.Id == 7254156).ToLyrics();
            Check(LyricsProcessor.HasDetachedFirstWord(bad.Lines[0]), "broken word sync detected ('How' pinned 7 s early)");

            var bmtl = LrcLibRecord.ParseSearch(Data("bringmetolife_merged.json"));
            var bmtlPick = LrcLibMatcher.Pick(bmtl, "Bring Me to Life", "Evanescence", 235.9, out double bmtlScore);
            var bmtlLyrics = bmtlPick?.ToLyrics();
            Check(bmtlPick != null && !bmtlPick.WordTimingSuspect && bmtlLyrics.HasWordTiming, $"clean word sync picked: {bmtlPick} ({bmtlScore:0})");
            if (bmtlLyrics != null && bmtlLyrics.Lines.Count > 0)
            {
                LyricsProcessor.Finalize(bmtlLyrics, 235.9);
                var first = bmtlLyrics.Lines[0];
                Check(first.Text.StartsWith("How can you see"), "BMTL first line: " + first.Text);
                if (first.Syllables.Count > 2)
                {
                    Near(first.Syllables[0].Start, 10.64, "'How' on time", 0.3);
                    Near(first.Syllables[1].Start, 11.78, "'can' on time", 0.3);
                }
                Console.WriteLine($"  BMTL: picked {bmtlPick} score {bmtlScore:0}");
            }

            var onlyBad = LrcLibMatcher.Pick(firstPage, "Bring Me to Life", "Evanescence", 235.9, out _);
            var onlyBadLyrics = onlyBad?.ToLyrics();
            Check(onlyBadLyrics != null && !onlyBadLyrics.HasWordTiming, $"with only broken word syncs, fall back to line timing ({onlyBad})");

            // LastWave: structured word timing; joins the same candidate pool.
            var lw = LrcLibRecord.FromLastWave(Data("lastwave_bmtl.json"));
            Check(lw != null && lw.Provider == "lastwave" && lw.HasWordSync, "LastWave record parsed with word sync");
            if (lw != null)
            {
                var lwl = lw.ToLyrics();
                Check(lwl.Lines.Count > 20 && lwl.Lines[0].Syllables.Count >= 5, "LastWave lines and words");
                Near(lwl.Lines[0].Syllables[1].Start, 11.78, "LastWave 'can' timing");
                Check(lwl.Source.StartsWith("LastWave #"), "source label: " + lwl.Source);
                var pool = new List<LrcLibRecord>(firstPage) { lw };
                var both = LrcLibMatcher.Pick(pool, "Bring Me to Life", "Evanescence", 235.9, out double bothScore);
                Check(both != null && both.Provider == "lastwave", $"first page + LastWave picks LastWave's clean words ({both}, {bothScore:0})");
            }

            Check(LrcWriter.SetOffset("[ti:x]\n[offset:+0]\n[00:01.00]a\n", -1200).Contains("[offset:-1200]\n[00:01.00]a"), "offset tag replaced");
            Check(LrcWriter.SetOffset("[00:01.00]a\n", 300).StartsWith("[offset:+300]\n"), "offset tag added");
            var reparsed = LrcParser.Parse(LrcWriter.SetOffset("[offset:+0]\n[00:01.00]a\n", -1200));
            Near(reparsed.OffsetSeconds, -1.2, "offset reads back");

            var lwChop = LrcLibRecord.FromLastWave(Data("lastwave_chopsuey.json"));
            var chopPool = new List<LrcLibRecord>(chop);
            if (lwChop != null) chopPool.Add(lwChop);
            var chopBoth = LrcLibMatcher.Pick(chopPool, "Chop Suey!", "System Of A Down", 206.5, out double chopBothScore);
            Check(chopBoth != null && chopBoth.Id == 4693655, $"Chop Suey keeps the confirmed sync with LastWave in the pool ({chopBoth}, {chopBothScore:0})");

            var none = LrcLibMatcher.Pick(records, "Some Other Song", "Nobody", 100, out double s2);
            Check(none == null, $"rejects unrelated songs (score {s2:0})");

            var q = LrcLibMatcher.BuildQueries("Believer (Short Ver.)", "", "Imagine Dragons & Friend");
            Check(q.Count >= 2, "several queries");
            Check(q[0].ToUrl().Contains("track_name=Believer%20%28Short%20Ver.%29"), "url escaping: " + q[0].ToUrl());
            Check(q.Any(x => x.Track == "Believer" && x.Artist == "Imagine Dragons"), "clean title + primary artist query");
        }

        private static void TestWriterRoundTrip()
        {
            Section("LRC writer round trip");
            var l = LyricsfileParser.Parse(Data("thunder.lyricsfile.yaml"));
            LyricsProcessor.Finalize(l, 187);
            string lrc = LrcWriter.Write(l, "test");
            var back = LrcParser.Parse(lrc);
            LyricsProcessor.Finalize(back, 187);
            Check(back.Lines.Count == l.Lines.Count, $"same line count {back.Lines.Count} vs {l.Lines.Count}");
            int n = Math.Min(back.Lines.Count, l.Lines.Count);
            bool textOk = true, sylOk = true;
            for (int i = 0; i < n; i++)
            {
                if (back.Lines[i].Text != l.Lines[i].Text) { textOk = false; Console.WriteLine($"    text {i}: '{back.Lines[i].Text}' vs '{l.Lines[i].Text}'"); break; }
                if (back.Lines[i].Syllables.Count != l.Lines[i].Syllables.Count) { sylOk = false; break; }
                for (int k = 0; k < back.Lines[i].Syllables.Count; k++)
                {
                    if (Math.Abs(back.Lines[i].Syllables[k].Start - l.Lines[i].Syllables[k].Start) > 0.006) sylOk = false;
                }
            }
            Check(textOk, "texts survive");
            Check(sylOk, "word starts survive (10 ms precision)");
            Check(lrc.Contains("[offset:+0]"), "offset knob written");
            Console.WriteLine("  " + lrc.Split('\n')[7]);
        }

        private static void TestSegmentation()
        {
            Section("Segmentation and estimates");
            var u = LyricsProcessor.Segment("Hello, world!");
            Check(u.Count == 2, "2 units");
            if (u.Count == 2)
            {
                Check(u[0].CharEnd == 6 && u[0].PauseAfter > 0, "comma attached with pause");
                Check(u[1].PauseAfter >= 0.6, "exclamation pause");
            }
            Check(LyricsProcessor.Segment("君の名は").Count == 4, "kanji/kana one unit each");
            Check(LyricsProcessor.Segment("きょう").Count == 2, "small kana merges");
            var k = LyricsProcessor.Segment("사랑해 너를");
            Check(k.Count == 2 && k[0].Weight == 3 && k[1].Weight == 2, "hangul syllable weights");

            var l = LrcParser.Parse("[00:00.00]Hello big world\n[00:03.00]Next line here\n");
            LyricsProcessor.Finalize(l, 10);
            var est = l.Lines[0].EstimatedSyllables;
            Check(est.Count == 3, "3 estimated words");
            Check(est.Zip(est.Skip(1), (a, b) => a.End <= b.Start + 1e-9).All(x => x), "estimates are ordered");
            Check(est.Last().End <= 3.0 && est.Last().End > 1.0, "estimate fits the window: " + est.Last().End);
            Check(TextUtil.CountSyllables("beautiful") == 3, "beautiful = 3");
            Check(TextUtil.CountSyllables("time") == 1, "time = 1");
            Check(TextUtil.CountSyllables("little") == 2, "little = 2");
        }

        private static void TestTextUtil()
        {
            Section("Text utilities");
            Check(TextUtil.CleanTitle("Believer (Short Ver.)") == "Believer", "brackets");
            Check(TextUtil.CleanTitle("Song Name - TV Size") == "Song Name", "dash suffix: " + TextUtil.CleanTitle("Song Name - TV Size"));
            Check(TextUtil.CleanTitle("Song feat. Someone") == "Song", "feat suffix");
            Check(TextUtil.PrimaryArtist("Imagine Dragons & Khalid feat. X") == "Imagine Dragons", "primary artist");
            Check(TextUtil.PrimaryArtist("Panic! At The Disco") == "Panic! At The Disco", "no split inside names");
            Check(TextUtil.NormalizeForMatch("Beyoncé – Halo!") == "beyonce halo", "normalize: " + TextUtil.NormalizeForMatch("Beyoncé – Halo!"));
            Check(TextUtil.IsBlankOrMarker("♪ ♪"), "music notes are markers");
            Check(TextUtil.IsBlankOrMarker("(Instrumental)"), "instrumental tag");
            Check(!TextUtil.IsBlankOrMarker("Oh"), "words are not markers");
            Check(TextUtil.SanitizeFileName("AC/DC: Back?") == "AC_DC_ Back_", "file name: " + TextUtil.SanitizeFileName("AC/DC: Back?"));
            Check(TextUtil.FormatTimestamp(83.456) == "01:23.46", "timestamp format");
        }

        private static void TestSrt()
        {
            Section("SRT");
            var l = SrtParser.Parse("1\n00:00:01,000 --> 00:00:03,500\nHello <i>there</i>\n\n2\n00:00:04,000 --> 00:00:06,000\nSecond\nrow\n");
            Check(l.Lines.Count == 2, "2 lines");
            Check(l.Lines[0].Text == "Hello there" && l.Lines[0].HasExplicitEnd, "tags stripped, explicit end");
            Check(l.Lines[1].Text == "Second row", "rows joined");
        }

        private static void TestBackgroundAndDuets()
        {
            Section("Background vocals and duets");
            var lev = LrcLibRecord.FromLastWave(Data("lastwave_levitating.json"));
            Check(lev != null, "Levitating parsed");
            if (lev == null) return;
            var l = lev.ToLyrics();
            int withBg = l.Lines.Count(x => x.Background != null);
            Check(l.Lines.Count == 77, $"background lines are not separate lines (77 main lines, got {l.Lines.Count})");
            Check(withBg >= 8, $"background parts attached to main lines ({withBg})");
            var star = l.Lines.FirstOrDefault(x => Math.Abs(x.Start - 39.82) < 0.02);
            Check(star != null && star.Background != null && star.Background.Text == "I need you all night", "'You're my starlight' carries 'I need you all night'");
            if (star?.Background != null)
            {
                Check(star.Background.Syllables.Count == 5, "background has its own word timing");
                Near(star.Background.Start, 41.76, "background start");
            }

            LyricsProcessor.Finalize(l, 203);
            star = l.Lines.FirstOrDefault(x => Math.Abs(x.Start - 39.82) < 0.02);
            if (star != null)
            {
                Check(star.End >= 44.1, $"line stays current while its background vocals play (end {star.End:0.00})");
                Check(star.Background.Syllables.All(x => !double.IsNaN(x.End)), "background word ends filled");
            }
            var tl = new Timeline(l, true);
            bool dotsDuringBg = tl.Items.Any(it => it.IsInterlude && it.Start < 44.19 && it.End > 41.76);
            Check(!dotsDuringBg, "no interlude dots while background vocals play");

            // Poker Face: LastWave's background-vocal version is a partial 175 s cut; it must not win over full versions.
            var pokerPool = LrcLibRecord.ParseSearch(Data("pokerface_search.json"));
            var lwPoker = LrcLibRecord.FromLastWave(Data("lastwave_pokerface.json"));
            var lwPokerPartial = LrcLibRecord.FromLastWave(Data("lastwave_pokerface_partial.json"));
            pokerPool.Add(lwPoker);
            pokerPool.Add(lwPokerPartial);
            Check(lwPokerPartial.HasVocalParts, "partial Poker Face has background vocals");
            var pokerPick = LrcLibMatcher.Pick(pokerPool, "Poker Face", "Lady Gaga", 238.0, out double pokerScore);
            Check(pokerPick != null && pokerPick.Key != lwPokerPartial.Key, $"Poker Face skips the partial version ({pokerPick}, {pokerScore:0})");

            // Counting Stars: LastWave's full-length version has background vocals and should win the tie.
            var csPool = LrcLibRecord.ParseSearch(Data("countingstars_search.json"));
            var lwCs = LrcLibRecord.FromLastWave(Data("lastwave_countingstars.json"));
            csPool.Add(lwCs);
            var csPick = LrcLibMatcher.Pick(csPool, "Counting Stars", "OneRepublic", 257.0, out double csScore);
            Check(csPick != null && csPick.Provider == "lastwave" && csPick.HasVocalParts, $"Counting Stars picks the background-vocal version ({csPick}, {csScore:0})");
        }

        private static void TestBackgroundDuetRoundTrip()
        {
            Section("Background vocals and duets in LRC files");
            // LRC round trip keeps background vocals and the duet side.
            var lyr = LrcParser.Parse("[00:01.00]<00:01.00>Main <00:01.50>words<00:02.00>\n[00:03.00]v2:Second singer\n[00:06.00]Last\n");
            lyr.Lines[0].AddBackground(new LyricLine { Text = "ooh yeah", Start = 2.0, End = 2.8, HasExplicitEnd = true, Syllables = { new LyricSyllable(0, 3, 2.0, 2.4), new LyricSyllable(4, 8, 2.4, 2.8) } });
            Check(lyr.Lines[1].Vocalist == 2 && lyr.Lines[1].Text == "Second singer", "v2: prefix read and stripped");
            LyricsProcessor.Finalize(lyr, 10);
            string lrc = LrcWriter.Write(lyr, "test");
            Check(lrc.Contains("[bg:<00:02.00>ooh <00:02.40>yeah<00:02.80>]"), "background written as [bg:] row");
            Check(lrc.Contains("[00:03.00]v2:Second singer"), "duet side written");
            var back = LrcParser.Parse(lrc);
            Check(back.Lines.Count == 3, "round trip line count");
            Check(back.Lines[0].Background != null && back.Lines[0].Background.Text == "ooh yeah", "background survives round trip");
            if (back.Lines[0].Background != null)
            {
                Check(back.Lines[0].Background.Syllables.Count == 2, "background words survive");
                Near(back.Lines[0].Background.Start, 2.0, "background start survives");
            }
            Check(back.Lines[1].Vocalist == 2, "duet side survives");

            var lineBg = LrcParser.Parse("[00:01.00]Main\n[bg:<00:02.00>Echo<00:03.00>]\n[00:05.00]Next\n");
            var lb = lineBg.Lines[0].Background;
            Check(lb != null && lb.Syllables.Count == 0 && lb.HasExplicitEnd && Math.Abs(lb.End - 3.0) < 0.01, "line-timed background reads back");
        }

        private static void TestLive()
        {
            Section("Live LRCLIB (network)");
            var songs = new[]
            {
                ("Thunder", "", "Imagine Dragons", 187.0),
                ("Believer", "", "Imagine Dragons", 204.0),
                ("Dynamite", "", "BTS", 199.0),
                ("bad guy", "", "Billie Eilish", 194.0),
                ("Basket Case", "", "Green Day", 181.0),
                ("Centuries", "", "Fall Out Boy", 228.0),
                ("Rain On Me", "", "Lady Gaga & Ariana Grande", 182.0),
                ("Bring Me to Life", "", "Evanescence", 235.9),
                ("Chop Suey!", "", "System Of A Down", 206.5),
                ("Numb", "", "Linkin Park", 185.0),
                ("Beat Saber", "", "Jaroslav Beck", 166.0),
            };
            using var http = new HttpClient();
            http.Timeout = TimeSpan.FromSeconds(20);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SaberLyrics-tests/0.1 (Beat Saber lyrics mod)");
            foreach (var (title, sub, artist, dur) in songs)
            {
                var all = new Dictionary<string, LrcLibRecord>();
                LrcLibRecord best = null;
                double score = 0;
                int requests = 0;
                try
                {
                    var lwRec = LrcLibRecord.FromLastWave(http.GetStringAsync(LrcLibRecord.LastWaveUrl(title, artist, dur)).Result);
                    if (lwRec != null) all[lwRec.Key] = lwRec;
                }
                catch (Exception) { /* 404: not in LastWave's catalog */ }
                foreach (var q in LrcLibMatcher.BuildQueries(title, sub, artist))
                {
                    if (requests >= 3) break;
                    requests++;
                    string json;
                    try { json = http.GetStringAsync(q.ToUrl()).Result; }
                    catch (Exception e) { Console.WriteLine("  request failed: " + e.Message); continue; }
                    foreach (var r in LrcLibRecord.ParseSearch(json)) all[r.Key] = r;
                    best = LrcLibMatcher.Pick(all.Values, title, artist, dur, out score);
                    if (best != null && score >= LrcLibMatcher.GoodEnoughScore) break;
                    Thread.Sleep(200);
                }
                if (best == null)
                {
                    Console.WriteLine($"  {artist} - {title}: no match ({all.Count} candidates, {requests} requests)");
                    continue;
                }
                var lyrics = best.ToLyrics();
                LyricsProcessor.Finalize(lyrics, dur);
                var tl = new Timeline(lyrics, true);
                bool sane = lyrics.Lines.All(x => x.End > x.Start) && lyrics.Lines.All(x => x.EstimatedSyllables.Count > 0 || x.Text.Length == 0);
                Check(sane, $"{title}: sane timing");
                string firstLine = lyrics.Lines.Count > 0 ? lyrics.Lines[0].Text : "-";
                Console.WriteLine($"  {artist} - {title}: {best} score {score:0}, {lyrics.Lines.Count} lines, {tl.Items.Count(i => i.IsInterlude)} interludes, {lyrics.Source}, first: \"{firstLine}\"");
            }
        }
    }
}
