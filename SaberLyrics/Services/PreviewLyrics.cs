using System;
using System.IO;
using System.Linq;
using SaberLyrics.Core;

namespace SaberLyrics.Services
{
    /// <summary>Picks lyrics for the menu preview: the most recently changed file in the lyrics folder.</summary>
    internal static class PreviewLyrics
    {
        public static Lyrics NewestFile(out string source)
        {
            source = null;
            try
            {
                string dir = LyricsRepository.LyricsDir;
                if (!Directory.Exists(dir)) return null;
                var files = new DirectoryInfo(dir).GetFiles()
                    .Where(f => f.Name.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase)
                             || f.Name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
                             || f.Name.EndsWith(".srt", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTimeUtc);
                foreach (var f in files)
                {
                    string text = File.ReadAllText(f.FullName);
                    Lyrics lyrics;
                    if (f.Name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)) lyrics = LyricsfileParser.Parse(text);
                    else if (f.Name.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)) lyrics = SrtParser.Parse(text);
                    else lyrics = LrcParser.Parse(text);
                    if (lyrics == null || lyrics.Lines.Count == 0) continue;

                    LyricsProcessor.Finalize(lyrics, lyrics.Duration);
                    if (lyrics.Lines.Count == 0) continue;
                    lyrics.Source = f.Name;
                    source = f.FullName;
                    return lyrics;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Preview: could not read the lyrics folder: {e.Message}");
            }
            return null;
        }
    }
}
