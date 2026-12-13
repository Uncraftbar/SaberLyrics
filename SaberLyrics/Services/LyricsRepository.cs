using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using IPA.Utilities;
using SaberLyrics.Core;
using UnityEngine.Networking;

namespace SaberLyrics.Services
{
    internal sealed class SongInfo
    {
        public string LevelId = string.Empty;
        public string Title = string.Empty;
        public string SubTitle = string.Empty;
        public string Artist = string.Empty;
        public string LevelFolder;
        public double Duration;

        public bool IsCustom => LevelId.StartsWith("custom_level_", StringComparison.Ordinal);

        public string DisplayName => string.IsNullOrWhiteSpace(Artist) ? Title : Artist + " - " + Title;
    }

    /// <summary>
    /// Finds lyrics for a level: files in the map folder, then UserData/SaberLyrics/Lyrics, then LRCLIB.
    /// Downloaded lyrics are saved as .lrc files in UserData/SaberLyrics/Lyrics so they can be edited.
    /// </summary>
    internal sealed class LyricsRepository
    {
        public static string DataDir => Path.Combine(UnityGame.UserDataPath, "SaberLyrics");
        public static string LyricsDir => Path.Combine(DataDir, "Lyrics");

        private const int MaxRequestsPerSong = 3;
        private static readonly TimeSpan RetryNotFoundAfter = TimeSpan.FromDays(7);

        private readonly HashSet<string> _missingThisSession = new HashSet<string>();

        public IEnumerator Load(SongInfo song, Action<Lyrics> done)
        {
            Lyrics local = null;
            bool skipOnline = false;
            try
            {
                local = LoadLocal(song, out skipOnline);
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Reading lyrics files for {song.DisplayName} failed: {e.Message}");
            }
            if (local != null || skipOnline)
            {
                Finish(local, song, done);
                yield break;
            }

            var cfg = PluginConfig.Instance;
            string key = song.LevelId + "|" + Math.Round(song.Duration).ToString(CultureInfo.InvariantCulture);
            if (cfg == null || !cfg.FetchOnline || _missingThisSession.Contains(key))
            {
                Finish(null, song, done);
                yield break;
            }

            var candidates = new Dictionary<string, LrcLibRecord>();
            LrcLibRecord best = null;
            double score = double.NegativeInfinity;
            bool networkFailed = false;

            // LastWave first, and its word timing (incl. the AMLL TTML DB) is often the best there is. Its best match
            // for our song length may lack background vocals that its default match has, so ask both ways if needed.
            if (cfg.UseLastWave)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    string body = null, error = null;
                    long code = 0;
                    string url = attempt == 0 ? LrcLibRecord.LastWaveUrl(song.Title, song.Artist, song.Duration) : LrcLibRecord.LastWaveUrl(song.Title, song.Artist);
                    yield return Get(url, (b, e, c) => { body = b; error = e; code = c; });
                    LrcLibRecord r = null;
                    if (error == null)
                    {
                        try
                        {
                            r = LrcLibRecord.FromLastWave(body);
                            if (r != null) candidates[r.Key] = r;
                            Plugin.Log.Debug($"LastWave{(attempt == 1 ? " (any length)" : "")}: {(r != null ? r + (r.HasVocalParts ? " with background vocals" : "") : "nothing usable")}");
                        }
                        catch (Exception e)
                        {
                            Plugin.Log.Warn($"LastWave returned something unreadable: {e.Message}");
                        }
                    }
                    else if (code == 404) Plugin.Log.Debug("LastWave: not in its catalog");
                    else
                    {
                        Plugin.Log.Warn($"LastWave request failed: {error}");
                        break;
                    }
                    if (code == 404 || (r != null && r.HasVocalParts)) break;
                }
            }

            int requests = 0;
            foreach (var query in LrcLibMatcher.BuildQueries(song.Title, song.SubTitle, song.Artist))
            {
                if (requests >= MaxRequestsPerSong) break;
                requests++;
                string body = null, error = null;
                yield return Get(query.ToUrl(), (b, e, c) => { body = b; error = e; });
                if (error != null)
                {
                    Plugin.Log.Warn($"LRCLIB request failed ({query}): {error}");
                    networkFailed = candidates.Count == 0;
                    break;
                }
                try
                {
                    foreach (var r in LrcLibRecord.ParseSearch(body)) candidates[r.Key] = r;
                }
                catch (Exception e)
                {
                    Plugin.Log.Warn($"LRCLIB returned something unreadable ({query}): {e.Message}");
                }
                best = LrcLibMatcher.Pick(candidates.Values, song.Title, song.Artist, song.Duration, out score);
                Plugin.Log.Debug($"LRCLIB {query}: {candidates.Count} candidates, best {best} ({score:0})");
                if (best != null && score >= LrcLibMatcher.GoodEnoughScore) break;
            }
            best = LrcLibMatcher.Pick(candidates.Values, song.Title, song.Artist, song.Duration, out score);

            if (networkFailed)
            {
                // Try again next time the song starts; don't write a "not found" file for a network problem.
                Finish(null, song, done);
                yield break;
            }

            string path = Path.Combine(LyricsDir, FileBaseName(song) + ".lrc");
            if (best == null)
            {
                _missingThisSession.Add(key);
                TryWrite(path, LrcWriter.NotFoundStub(song.Title, song.Artist, $"No synced lyrics found on LRCLIB or LastWave ({candidates.Count} candidates checked)."));
                Plugin.Log.Info($"No synced lyrics found for {song.DisplayName}");
                Finish(null, song, done);
                yield break;
            }

            Lyrics lyrics = null;
            try
            {
                lyrics = best.ToLyrics();
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Could not read lyrics from {best}: {e.Message}");
            }

            if (lyrics == null || lyrics.Instrumental || lyrics.Lines.Count == 0)
            {
                _missingThisSession.Add(key);
                TryWrite(path, LrcWriter.InstrumentalStub(song.Title, song.Artist, best.ToString()));
                Plugin.Log.Info($"{song.DisplayName} is instrumental according to {best}");
                Finish(null, song, done);
                yield break;
            }

            LyricsProcessor.Finalize(lyrics, song.Duration);
            lyrics.SavePath = path;
            string credit = best.Provider == "lastwave" ? " Lyrics by LastWave Lyrics, https://clashgram.org" : " Lyrics by LRCLIB, https://lrclib.net";
            TryWrite(path, LrcWriter.Write(lyrics, $"Source: {lyrics.Source}, {best.ArtistName} - {best.TrackName} [{best.AlbumName}], {best.Duration:0} s. Matched with score {score:0}.{credit}"));
            Plugin.Log.Info($"Lyrics for {song.DisplayName}: {lyrics.Source}, {lyrics.Lines.Count} lines, saved to {path}");
            done(lyrics);
        }

        private static void Finish(Lyrics lyrics, SongInfo song, Action<Lyrics> done)
        {
            done(lyrics);
        }

        private static IEnumerator Get(string url, Action<string, string, long> done)
        {
            using (var req = UnityWebRequest.Get(url))
            {
                req.SetRequestHeader("User-Agent", $"SaberLyrics/{Plugin.Version} (Beat Saber lyrics mod)");
                req.timeout = 15;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    done(null, $"{req.error} (HTTP {req.responseCode})", req.responseCode);
                }
                else
                {
                    done(req.downloadHandler.text, null, req.responseCode);
                }
            }
        }

        // ---- local files ----

        private Lyrics LoadLocal(SongInfo song, out bool skipOnline)
        {
            skipOnline = false;

            // Files in UserData win over files shipped in the map folder, so edits and timing nudges stick.
            Directory.CreateDirectory(LyricsDir);
            string baseName = FileBaseName(song);
            string savePath = Path.Combine(LyricsDir, baseName + ".lrc");
            var candidates = new List<string>
            {
                Path.Combine(LyricsDir, baseName + ".lrc"),
                Path.Combine(LyricsDir, baseName + ".lyricsfile.yaml"),
                Path.Combine(LyricsDir, baseName + ".srt"),
                Path.Combine(LyricsDir, TextUtil.SanitizeFileName(song.LevelId) + ".lrc"),
            };
            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                string text = File.ReadAllText(path);

                if (text.Contains("[" + LrcWriter.InstrumentalTag) && !LrcParser.LooksLikeLrc(text))
                {
                    skipOnline = true;
                    Plugin.Log.Info($"{song.DisplayName}: marked instrumental in {Path.GetFileName(path)}");
                    return null;
                }

                if (text.Contains("[" + LrcWriter.NotFoundTag) && !LrcParser.LooksLikeLrc(text))
                {
                    DateTime when = ReadStubDate(text);
                    if (DateTime.UtcNow - when < RetryNotFoundAfter)
                    {
                        skipOnline = true;
                        Plugin.Log.Info($"{song.DisplayName}: no lyrics (checked {when:yyyy-MM-dd}; add them to {Path.GetFileName(path)})");
                        return null;
                    }
                    return null; // stale stub: search again
                }

                var lyrics = ParseFile(path, text, song);
                if (lyrics != null)
                {
                    lyrics.SavePath = savePath;
                    return lyrics;
                }
            }

            if (!string.IsNullOrEmpty(song.LevelFolder) && Directory.Exists(song.LevelFolder))
            {
                string file = FindInMapFolder(song.LevelFolder);
                if (file != null)
                {
                    var l = ParseFile(file, File.ReadAllText(file), song);
                    if (l != null)
                    {
                        l.SavePath = savePath; // a nudge saves a copy here instead of touching the map
                        return l;
                    }
                }
            }
            return null;
        }

        /// <summary>Writes the lyrics' current offset into their .lrc file (creating it if needed).</summary>
        public static bool SaveOffset(Lyrics lyrics)
        {
            if (lyrics == null || string.IsNullOrEmpty(lyrics.SavePath)) return false;
            try
            {
                int ms = (int)Math.Round(lyrics.OffsetSeconds * 1000.0);
                string path = lyrics.SavePath;
                string text = File.Exists(path)
                    ? File.ReadAllText(path)
                    : LrcWriter.Write(lyrics, $"Copied from {lyrics.Source} when its timing was adjusted in game.");
                File.WriteAllText(path, LrcWriter.SetOffset(text, ms));
                Plugin.Log.Info($"Saved timing offset {ms} ms to {path}");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Could not save the timing offset: {e.Message}");
                return false;
            }
        }

        private static string FindInMapFolder(string folder)
        {
            string[] preferred = { "lyrics.lrc", "lyrics.lyricsfile.yaml", "lyrics.srt" };
            foreach (string name in preferred)
            {
                string p = Path.Combine(folder, name);
                if (File.Exists(p)) return p;
            }
            foreach (string pattern in new[] { "*.lyricsfile.yaml", "*.lrc", "*.srt" })
            {
                string[] files = Directory.GetFiles(folder, pattern);
                if (files.Length > 0) return files[0];
            }
            return null;
        }

        private static Lyrics ParseFile(string path, string text, SongInfo song)
        {
            Lyrics lyrics = null;
            string lower = path.ToLowerInvariant();
            try
            {
                if (lower.EndsWith(".yaml") || lower.EndsWith(".yml") || (!LrcParser.LooksLikeLrc(text) && LyricsfileParser.LooksLikeLyricsfile(text)))
                    lyrics = LyricsfileParser.Parse(text);
                else if (lower.EndsWith(".srt"))
                    lyrics = SrtParser.Parse(text);
                else
                    lyrics = LrcParser.Parse(text);
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Could not parse {path}: {e.Message}");
                return null;
            }
            if (lyrics == null || lyrics.Lines.Count == 0) return null;

            LyricsProcessor.Finalize(lyrics, song.Duration);
            if (lyrics.Lines.Count == 0) return null;
            lyrics.Source = Path.GetFileName(path);
            Plugin.Log.Info($"Lyrics for {song.DisplayName}: {path} ({lyrics.Lines.Count} lines{(lyrics.HasWordTiming ? ", word-synced" : "")})");
            return lyrics;
        }

        private static DateTime ReadStubDate(string text)
        {
            Match m = Regex.Match(text, Regex.Escape(LrcWriter.NotFoundTag) + @":(\d{4}-\d{2}-\d{2})");
            if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime d))
                return d;
            return DateTime.MinValue;
        }

        public static string FileBaseName(SongInfo song)
        {
            string name = song.DisplayName;
            if (song.IsCustom) name += " [" + TextUtil.ShortHash(song.LevelId) + "]";
            return TextUtil.SanitizeFileName(name);
        }

        private static void TryWrite(string path, string content)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, content);
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Could not write {path}: {e.Message}");
            }
        }
    }
}
