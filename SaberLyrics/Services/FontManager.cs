using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace SaberLyrics.Services
{
    /// <summary>
    /// Creates the TextMeshPro font assets: the bundled Inter Display Bold (or a user font),
    /// plus CJK fallbacks that are only loaded once lyrics need them.
    /// </summary>
    internal static class FontManager
    {
        private const string BundledFontResource = "SaberLyrics.Resources.InterDisplay-Bold.ttf";
        private const string BundledFontFile = "InterDisplay-Bold.ttf";
        private const string BundledLicenseResource = "SaberLyrics.Resources.Inter-LICENSE.txt";

        public static string FontsDir => Path.Combine(LyricsRepository.DataDir, "Fonts");

        private static TMP_FontAsset _primary;
        private static string _primaryKey;
        private static readonly List<TMP_FontAsset> Fallbacks = new List<TMP_FontAsset>();
        private static bool _fallbacksLoaded;
        private static bool _shaderChecked;

        public static TMP_FontAsset Primary(PluginConfig cfg)
        {
            string requested = cfg?.FontFile ?? string.Empty;
            if (_primary != null && _primaryKey == requested) return _primary;

            EnsureShader();
            TMP_FontAsset asset = null;
            string path = null;
            if (!string.IsNullOrWhiteSpace(requested))
            {
                path = ResolvePath(requested);
                if (path == null) Plugin.Log.Warn($"Font file not found: {requested}. Using the bundled font.");
            }
            if (path == null) path = ExtractBundledFont();
            if (path != null) asset = Create(path, 0, 90, 12, 1024);

            if (asset == null)
            {
                asset = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(f => f.name.StartsWith("Teko-Medium SDF", StringComparison.Ordinal))
                        ?? TMP_Settings.defaultFontAsset;
                Plugin.Log.Warn($"Falling back to the game font {asset?.name ?? "(none)"}");
                if (asset == null) return null;
            }
            else
            {
                ConfigureMaterial(asset.material);
                Plugin.Log.Info($"Font: {path} (shader {asset.material.shader.name})");
            }

            _primary = asset;
            _primaryKey = requested;
            Fallbacks.Clear();
            _fallbacksLoaded = false;
            return _primary;
        }

        /// <summary>Puts every character of the lyrics into the atlases up front so nothing pops in mid-song.</summary>
        public static void EnsureCharacters(string text, PluginConfig cfg)
        {
            if (_primary == null || string.IsNullOrEmpty(text)) return;
            string chars = Distinct(text);
            if (chars.Length == 0) return;

            _primary.TryAddCharacters(chars, out string missing);
            missing = Distinct(missing ?? string.Empty);
            if (missing.Length == 0) return;

            if (!_fallbacksLoaded) LoadFallbacks(cfg);
            foreach (var fb in Fallbacks)
            {
                if (missing.Length == 0) break;
                fb.TryAddCharacters(missing, out missing);
                missing = Distinct(missing ?? string.Empty);
            }
            if (missing.Length > 0)
            {
                Plugin.Log.Warn($"No font has these characters: {missing}. Add a font that does to FallbackFontFiles.");
            }
        }

        private static string Distinct(string text)
        {
            var seen = new HashSet<int>();
            var sb = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                int cp;
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    cp = char.ConvertToUtf32(text[i], text[i + 1]);
                    i++;
                }
                else cp = text[i];
                if (cp < 0x20 || cp == 0x7F || (cp <= 0xFFFF && char.IsWhiteSpace((char)cp))) continue;
                if (seen.Add(cp)) sb.Append(char.ConvertFromUtf32(cp));
            }
            return sb.ToString();
        }

        private static TMP_FontAsset Create(string path, int face, int samplingSize, int padding, int atlasSize)
        {
            try
            {
                var asset = TMP_FontAsset.CreateFontAsset(path, face, samplingSize, padding, GlyphRenderMode.SDFAA, atlasSize, atlasSize);
                if (asset == null)
                {
                    Plugin.Log.Warn($"Could not load font {path} (face {face})");
                    return null;
                }
                asset.name = "SaberLyrics " + Path.GetFileNameWithoutExtension(path) + (face > 0 ? "#" + face : "");
                asset.isMultiAtlasTexturesEnabled = true;
                return asset;
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Could not load font {path}: {e.Message}");
                return null;
            }
        }

        private static void ConfigureMaterial(Material m)
        {
            if (m == null) return;
            // Write color only: Beat Saber reads the alpha channel as bloom strength, which would make all text glow.
            if (m.HasProperty("_ColorMask")) m.SetFloat("_ColorMask", 14f);
            if (m.HasProperty(ShaderUtilities.ID_FaceDilate)) m.SetFloat(ShaderUtilities.ID_FaceDilate, 0f);
        }

        private static void LoadFallbacks(PluginConfig cfg)
        {
            _fallbacksLoaded = true;
            var entries = new List<string>();
            if (cfg?.FallbackFontFiles != null) entries.AddRange(cfg.FallbackFontFiles.Where(e => !string.IsNullOrWhiteSpace(e)));

            // Common CJK fonts: Linux packages (reachable through Proton's Z: drive) and Windows fonts.
            entries.Add("/usr/share/fonts/noto-cjk/NotoSansCJK-Bold.ttc");
            entries.Add("/usr/share/fonts/opentype/noto/NotoSansCJK-Bold.ttc");
            entries.Add("/usr/share/fonts/google-noto-cjk/NotoSansCJK-Bold.ttc");
            entries.Add("/usr/share/fonts/noto-cjk/NotoSansCJK-Regular.ttc");
            string winFonts = SafeFontsFolder();
            if (winFonts != null)
            {
                foreach (string f in new[] { "YuGothB.ttc", "meiryob.ttc", "malgunbd.ttf", "msyhbd.ttc", "msyhbd.ttf", "meiryo.ttc", "malgun.ttf", "msyh.ttc", "msyh.ttf", "msgothic.ttc", "simsun.ttc" })
                    entries.Add(Path.Combine(winFonts, f));
            }

            var primaryTable = _primary.fallbackFontAssetTable ?? (_primary.fallbackFontAssetTable = new List<TMP_FontAsset>());
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string entry in entries)
            {
                if (Fallbacks.Count >= 3) break;
                int face = 0;
                string p = entry;
                int bar = entry.LastIndexOf('|');
                if (bar > 0 && int.TryParse(entry.Substring(bar + 1), out int parsed))
                {
                    face = parsed;
                    p = entry.Substring(0, bar);
                }
                string resolved = ResolvePath(p);
                if (resolved == null || !used.Add(resolved)) continue;

                var fa = Create(resolved, face, 64, 8, 2048);
                if (fa == null) continue;
                ConfigureMaterial(fa.material);
                Fallbacks.Add(fa);
                primaryTable.Add(fa);
                Plugin.Log.Info($"Fallback font: {resolved}" + (face > 0 ? $" (face {face})" : ""));
            }
            if (Fallbacks.Count == 0) Plugin.Log.Warn("No fallback fonts found for characters missing from the main font.");
        }

        private static string SafeFontsFolder()
        {
            try
            {
                string f = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                if (!string.IsNullOrEmpty(f) && Directory.Exists(f)) return f;
                string win = Environment.GetEnvironmentVariable("WINDIR");
                if (!string.IsNullOrEmpty(win) && Directory.Exists(Path.Combine(win, "Fonts"))) return Path.Combine(win, "Fonts");
            }
            catch (Exception)
            {
                // ignore
            }
            return null;
        }

        /// <summary>Resolves absolute, relative-to-Fonts-folder and Linux paths (via Proton's Z: drive).</summary>
        public static string ResolvePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            try
            {
                if (path.StartsWith("/", StringComparison.Ordinal))
                {
                    string z = "Z:" + path.Replace('/', '\\');
                    if (File.Exists(z)) return z;
                }
                if (File.Exists(path)) return Path.GetFullPath(path);
                string inFonts = Path.Combine(FontsDir, path);
                if (File.Exists(inFonts)) return inFonts;
            }
            catch (Exception)
            {
                // invalid path characters etc.
            }
            return null;
        }

        private static string ExtractBundledFont()
        {
            try
            {
                Directory.CreateDirectory(FontsDir);
                string target = Path.Combine(FontsDir, BundledFontFile);
                var asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream(BundledFontResource))
                {
                    if (s == null)
                    {
                        Plugin.Log.Error("Bundled font is missing from the DLL");
                        return null;
                    }
                    if (!File.Exists(target) || new FileInfo(target).Length != s.Length)
                    {
                        using (var f = File.Create(target)) s.CopyTo(f);
                    }
                }
                string license = Path.Combine(FontsDir, "Inter-LICENSE.txt");
                if (!File.Exists(license))
                {
                    using (Stream s = asm.GetManifestResourceStream(BundledLicenseResource))
                    {
                        if (s != null)
                        {
                            using (var f = File.Create(license)) s.CopyTo(f);
                        }
                    }
                }
                return target;
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Could not unpack the bundled font: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// TMP creates font materials with "TextMeshPro/Mobile/Distance Field". If the game doesn't ship that
        /// shader under its name, point TMP at the closest TMP SDF shader that is loaded.
        /// </summary>
        private static void EnsureShader()
        {
            if (_shaderChecked) return;
            _shaderChecked = true;

            var all = Resources.FindObjectsOfTypeAll<Shader>();
            var tmpShaders = all.Where(s => s != null && (s.name.Contains("TextMeshPro") || s.name.Contains("TMP"))).Select(s => s.name).Distinct().ToArray();
            Plugin.Log.Debug("Text shaders loaded: " + string.Join(", ", tmpShaders));

            if (Shader.Find("TextMeshPro/Mobile/Distance Field") != null) return;

            string[] preferred =
            {
                "TextMeshPro/Mobile/Distance Field",
                "TextMeshPro/Distance Field",
                "TextMeshPro/Mobile/Distance Field - Masking",
            };
            Shader pick = null;
            foreach (string name in preferred)
            {
                pick = all.FirstOrDefault(s => s != null && s.name == name);
                if (pick != null) break;
            }
            if (pick == null) pick = all.FirstOrDefault(s => s != null && s.name.Contains("Distance Field") && !s.name.Contains("Overlay") && !s.name.Contains("SSD"));
            if (pick == null)
            {
                var fontWithShader = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(f => f.material != null && f.material.shader != null);
                pick = fontWithShader?.material.shader;
            }
            if (pick == null)
            {
                Plugin.Log.Error("No TextMeshPro SDF shader found; lyrics cannot be drawn with a custom font.");
                return;
            }

            FieldInfo field = typeof(ShaderUtilities).GetField("k_ShaderRef_MobileSDF", BindingFlags.NonPublic | BindingFlags.Static);
            if (field != null)
            {
                field.SetValue(null, pick);
                Plugin.Log.Info($"Using text shader {pick.name}");
            }
        }
    }
}
