using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using SaberLyrics.Services;
using SaberLyrics.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using Zenject;

namespace SaberLyrics.Game
{
    /// <summary>
    /// Lives for the whole session. When a level's GameCore scene loads, it finds the song clock and the
    /// level metadata, spawns the lyrics display in that scene and starts loading lyrics.
    /// </summary>
    internal sealed class LyricsHost : MonoBehaviour
    {
        private const string GameCoreScene = "GameCore";
        private const string MenuScene = "MainMenu";

        internal static LyricsHost Instance { get; private set; }

        private LyricsRepository _repository;
        private LyricsDisplay _preview;
        private Scene _menuScene;
        private bool _inGameplay;

        internal static void Create()
        {
            if (Instance != null) return;
            var go = new GameObject("SaberLyrics Host");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<LyricsHost>();
        }

        internal static void Shutdown()
        {
            if (Instance != null) Destroy(Instance.gameObject);
            Instance = null;
        }

        private void Awake()
        {
            _repository = new LyricsRepository();
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            PluginConfig.Reloaded += RefreshPreview;
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            PluginConfig.Reloaded -= RefreshPreview;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == MenuScene)
            {
                _menuScene = scene;
                RefreshPreview();
                return;
            }
            if (scene.name != GameCoreScene) return;
            _inGameplay = true;
            RefreshPreview();
            var cfg = PluginConfig.Instance;
            if (cfg == null || !cfg.Enabled) return;
            StartCoroutine(SetupGameplay(scene));
        }

        private void OnSceneUnloaded(Scene scene)
        {
            if (scene.name != GameCoreScene) return;
            _inGameplay = false;
            RefreshPreview();
        }

        /// <summary>Starts or stops the menu preview to match the config.</summary>
        private void RefreshPreview()
        {
            var cfg = PluginConfig.Instance;
            bool want = cfg != null && cfg.Enabled && cfg.PreviewInMenu && !_inGameplay && _menuScene.IsValid() && _menuScene.isLoaded;
            if (!want)
            {
                if (_preview != null) Destroy(_preview.gameObject);
                _preview = null;
                return;
            }
            if (_preview == null) StartCoroutine(StartPreview());
        }

        private IEnumerator StartPreview()
        {
            var go = new GameObject("SaberLyrics Preview");
            SceneManager.MoveGameObjectToScene(go, _menuScene);
            var display = go.AddComponent<LyricsDisplay>();
            _preview = display;

            var demo = new SongInfo { LevelId = "preview", Title = "Thunder", Artist = "Imagine Dragons", Duration = 187 };
            var lyrics = PreviewLyrics.NewestFile(out string source);
            if (lyrics == null) yield return _repository.Load(demo, l => lyrics = l);
            if (display == null || lyrics == null)
            {
                if (lyrics == null) Plugin.Log.Warn("Preview: no lyrics available");
                yield break;
            }

            double loop = Math.Max(10.0, lyrics.Lines[lyrics.Lines.Count - 1].End + 3.0);
            float start = Time.realtimeSinceStartup;
            display.Init(() => (Time.realtimeSinceStartup - start) % loop, demo);
            display.SetLyrics(lyrics);
            Plugin.Log.Info($"Preview running ({lyrics.Source})");
        }

        private IEnumerator SetupGameplay(Scene scene)
        {
            float deadline = Time.realtimeSinceStartup + 20f;

            SceneContext context = null;
            while (Time.realtimeSinceStartup < deadline)
            {
                if (!scene.isLoaded) yield break;
                context = FindSceneContext(scene);
                if (context != null && context.HasResolved) break;
                yield return null;
            }

            GameplayCoreSceneSetupData setup = null;
            try
            {
                setup = context != null ? context.Container.TryResolve<GameplayCoreSceneSetupData>() : null;
            }
            catch (Exception e)
            {
                Plugin.Log.Debug($"Resolving the level setup from Zenject failed: {e.Message}");
            }
            if (setup == null) setup = SetupFromInstaller();

            AudioTimeSyncController clock = null;
            while (clock == null && Time.realtimeSinceStartup < deadline)
            {
                if (!scene.isLoaded) yield break;
                clock = FindClock(context);
                if (clock == null) yield return null;
            }

            if (setup == null || setup.beatmapLevel == null || clock == null)
            {
                Plugin.Log.Warn($"Could not hook into the level (setup {(setup != null ? "ok" : "missing")}, clock {(clock != null ? "ok" : "missing")})");
                yield break;
            }

            var level = setup.beatmapLevel;
            var song = new SongInfo
            {
                LevelId = level.levelID ?? string.Empty,
                Title = level.songName ?? string.Empty,
                SubTitle = level.songSubName ?? string.Empty,
                Artist = level.songAuthorName ?? string.Empty,
                LevelFolder = FindLevelFolder(level),
            };
            float clipLength = setup.songAudioClip != null ? setup.songAudioClip.length : 0f;
            song.Duration = clipLength > 1f ? clipLength : level.songDuration;

            var go = new GameObject("SaberLyrics Display");
            SceneManager.MoveGameObjectToScene(go, scene);
            var display = go.AddComponent<LyricsDisplay>();
            display.Init(() => clock.songTime + clock.songTimeOffset, song);
            IVRPlatformHelper vr = null;
            try
            {
                vr = context != null ? context.Container.TryResolve<IVRPlatformHelper>() : null;
            }
            catch (Exception)
            {
                // keyboard only
            }
            display.EnableTimingControls(vr);
            Plugin.Log.Info($"Level: {song.DisplayName} [{song.LevelId}] {song.Duration:0.0}s" + (song.LevelFolder != null ? $" folder {song.LevelFolder}" : ""));

            StartCoroutine(LogClockInfo(clock, setup.songAudioClip));

            yield return _repository.Load(song, lyrics =>
            {
                if (display != null) display.SetLyrics(lyrics);
            });
        }

        /// <summary>Logs what the song clock is based on, to diagnose lyrics that run early or late.</summary>
        private static IEnumerator LogClockInfo(AudioTimeSyncController clock, AudioClip clip)
        {
            float deadline = Time.realtimeSinceStartup + 10f;
            while (clip != null && clip.loadState == AudioDataLoadState.Loading && Time.realtimeSinceStartup < deadline) yield return null;

            AudioSettings.GetDSPBufferSize(out int bufferLength, out int numBuffers);
            int rate = AudioSettings.outputSampleRate;
            float dsp = rate > 0 ? bufferLength * numBuffers / (float)rate : 0f;
            Plugin.Log.Debug($"Clock: songTimeOffset={clock.songTimeOffset:0.000}s gameLatency={clock.audioLatency:0.000}s unityDsp={dsp * 1000f:0}ms ({bufferLength}x{numBuffers}@{rate}) clip={(clip != null ? clip.length.ToString("0.00") + "s" : "none")} controls={(PluginConfig.Instance.TimingControls ? "on" : "off")}");
        }

        private static SceneContext FindSceneContext(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
            {
                var ctx = root.GetComponentInChildren<SceneContext>(true);
                if (ctx != null) return ctx;
            }
            return null;
        }

        private static AudioTimeSyncController FindClock(SceneContext context)
        {
            try
            {
                var fromContainer = context != null ? context.Container.TryResolve<AudioTimeSyncController>() : null;
                if (fromContainer != null) return fromContainer;
            }
            catch (Exception)
            {
                // fall through to a scene search
            }
            return Resources.FindObjectsOfTypeAll<AudioTimeSyncController>()
                .FirstOrDefault(c => c != null && c.gameObject.scene.isLoaded && c.isActiveAndEnabled);
        }

        /// <summary>Backup route: read the setup data off the gameplay installer.</summary>
        private static GameplayCoreSceneSetupData SetupFromInstaller()
        {
            try
            {
                var installer = Resources.FindObjectsOfTypeAll<GameplayCoreInstaller>().FirstOrDefault(i => i != null && i.gameObject.scene.isLoaded);
                if (installer == null) return null;
                var field = typeof(GameplayCoreInstaller).GetField("_sceneSetupData", BindingFlags.NonPublic | BindingFlags.Instance);
                return field?.GetValue(installer) as GameplayCoreSceneSetupData;
            }
            catch (Exception e)
            {
                Plugin.Log.Debug($"Reading the installer failed: {e.Message}");
                return null;
            }
        }

        private static string FindLevelFolder(BeatmapLevel level)
        {
            try
            {
                if (level.previewMediaData is FileSystemPreviewMediaData media)
                {
                    foreach (string name in new[] { "_previewAudioClipPath", "_coverSpritePath" })
                    {
                        var field = typeof(FileSystemPreviewMediaData).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
                        string file = field?.GetValue(media) as string;
                        if (string.IsNullOrEmpty(file)) continue;
                        string dir = Path.GetDirectoryName(file);
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
                    }
                }

                const string prefix = "custom_level_";
                if (level.levelID != null && level.levelID.StartsWith(prefix, StringComparison.Ordinal))
                {
                    string dir = Path.Combine(CustomLevelPathHelper.customLevelsDirectoryPath, level.levelID.Substring(prefix.Length));
                    if (Directory.Exists(dir)) return dir;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Debug($"Finding the level folder failed: {e.Message}");
            }
            return null;
        }
    }
}
