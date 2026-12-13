using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SaberLyrics.Core
{
    public static class TextUtil
    {
        /// <summary>Han ideographs and Japanese kana: each character is sung as its own unit.</summary>
        public static bool IsCjkUnit(char c)
        {
            return (c >= 0x3040 && c <= 0x30FF)   // Hiragana, Katakana
                || (c >= 0x31F0 && c <= 0x31FF)   // Katakana phonetic extensions
                || (c >= 0x3400 && c <= 0x4DBF)   // CJK extension A
                || (c >= 0x4E00 && c <= 0x9FFF)   // CJK unified ideographs
                || (c >= 0xF900 && c <= 0xFAFF)   // CJK compatibility ideographs
                || (c >= 0xFF66 && c <= 0xFF9D);  // Halfwidth katakana
        }

        public static bool IsKanji(char c)
        {
            return (c >= 0x3400 && c <= 0x4DBF) || (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0xF900 && c <= 0xFAFF);
        }

        public static bool IsHangulSyllable(char c) => c >= 0xAC00 && c <= 0xD7A3;

        /// <summary>Small kana and the long vowel mark extend the previous mora instead of starting a new one.</summary>
        public static bool IsKanaExtender(char c)
        {
            return "ぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮヵヶーｰ".IndexOf(c) >= 0;
        }

        public static bool IsMusicSymbol(char c)
        {
            return c == '♪' || c == '♫' || c == '♬' || c == '♩' || c == '•' || c == '·' || c == '…';
        }

        private const string Vowels = "aeiouyàáâãäåæèéêëìíîïòóôõöøùúûüýÿœāēīōūăĕĭŏŭąęįųаеёиоуыэюяіїєαεηιουωάέήίόύώ";

        /// <summary>Rough syllable count for one word, used to spread a line's duration across its words.</summary>
        public static int CountSyllables(string word)
        {
            if (string.IsNullOrEmpty(word)) return 0;

            int hangul = 0;
            foreach (char ch in word)
            {
                if (IsHangulSyllable(ch)) hangul++;
            }
            if (hangul > 0) return hangul;

            string w = word.ToLowerInvariant();
            int count = 0;
            bool prevVowel = false;
            int letters = 0;
            foreach (char ch in w)
            {
                if (!char.IsLetter(ch))
                {
                    prevVowel = false;
                    continue;
                }
                letters++;
                bool vowel = Vowels.IndexOf(ch) >= 0;
                if (vowel && !prevVowel) count++;
                prevVowel = vowel;
            }

            // English silent trailing "e" ("make", "time"), but not "-le" ("little").
            string lettersOnly = Regex.Replace(w, "[^a-z]", "");
            if (count > 1 && lettersOnly.Length > 2 && lettersOnly.EndsWith("e") && !lettersOnly.EndsWith("le") && !lettersOnly.EndsWith("ee"))
            {
                count--;
            }

            if (count == 0) count = letters > 0 ? 1 : 0;
            return count;
        }

        /// <summary>Lowercase, strip accents and punctuation, collapse spaces. For fuzzy title/artist comparison.</summary>
        public static string NormalizeForMatch(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            string decomposed = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (char ch in decomposed)
            {
                var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
                else if (ch == '&') sb.Append(" and ");
                else sb.Append(' ');
            }
            string r = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
            if (r.StartsWith("the ")) r = r.Substring(4);
            return r;
        }

        private static readonly Regex BracketPart = new Regex(@"\s*[\(\[【（][^\)\]】）]*[\)\]】）]", RegexOptions.Compiled);
        private static readonly Regex DashSuffix = new Regex(@"\s+[-–—~]\s+.*\b(ver|version|edit|mix|remix|cut|size|tv|short|full|live|remaster(ed)?|instrumental|nightcore|sped up|slowed)\b.*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex FeatSuffix = new Regex(@"\s+(feat\.?|ft\.?|featuring)\s+.*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Removes "(feat. X)", "[Remix]", "- TV Size" style decorations from a title.</summary>
        public static string CleanTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return string.Empty;
            string t = BracketPart.Replace(title, "");
            t = DashSuffix.Replace(t, "");
            t = FeatSuffix.Replace(t, "");
            t = t.Trim();
            return t.Length == 0 ? title.Trim() : t;
        }

        private static readonly Regex ArtistSeparators = new Regex(@"\s*(?:,|&|\bx\b|\bvs\.?(?=\s)|\bfeat\.?(?=\s)|\bft\.?(?=\s)|\bfeaturing\b|\bwith\b|/|;|、)\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>The first credited artist ("A & B feat. C" gives "A").</summary>
        public static string PrimaryArtist(string artist)
        {
            if (string.IsNullOrEmpty(artist)) return string.Empty;
            foreach (string p in ArtistSeparators.Split(artist))
            {
                string s = p.Trim();
                if (s.Length > 0) return s;
            }
            return artist.Trim();
        }

        public static bool IsBlankOrMarker(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            string t = text.Trim();
            bool onlySymbols = true;
            foreach (char c in t)
            {
                if (!(IsMusicSymbol(c) || char.IsWhiteSpace(c) || c == '-' || c == '–' || c == '—' || c == '*' || c == '.'))
                {
                    onlySymbols = false;
                    break;
                }
            }
            if (onlySymbols) return true;
            return InstrumentalTag.IsMatch(t);
        }

        private static readonly Regex InstrumentalTag = new Regex(@"^[\(\[\{<]?\s*(instrumental|music|interlude|intro|outro|solo|guitar solo|break|bridge instrumental)\s*[\)\]\}>]?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Stable short hash, used to keep per-map lyric file names apart.</summary>
        public static string ShortHash(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char c in s ?? string.Empty)
                {
                    h ^= c;
                    h *= 16777619;
                }
                return (h & 0xFFFFFF).ToString("x6");
            }
        }

        public static string SanitizeFileName(string name, int maxLength = 120)
        {
            if (string.IsNullOrEmpty(name)) return "Unknown";
            var invalid = new HashSet<char>(System.IO.Path.GetInvalidFileNameChars());
            foreach (char c in "<>:\"/\\|?*") invalid.Add(c);
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (invalid.Contains(c) || char.IsControl(c)) sb.Append('_');
                else sb.Append(c);
            }
            string r = Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.');
            if (r.Length > maxLength) r = r.Substring(0, maxLength).Trim();
            return r.Length == 0 ? "Unknown" : r;
        }

        public static double Clamp(double v, double min, double max) => v < min ? min : (v > max ? max : v);

        public static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);

        public static string FormatTimestamp(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
            int totalCs = (int)Math.Round(seconds * 100.0);
            int minutes = totalCs / 6000;
            int secs = (totalCs / 100) % 60;
            int cs = totalCs % 100;
            return minutes.ToString("00", CultureInfo.InvariantCulture) + ":" + secs.ToString("00", CultureInfo.InvariantCulture) + "." + cs.ToString("00", CultureInfo.InvariantCulture);
        }
    }
}
