using IPA;
using IPA.Config;
using IPA.Config.Stores;
using SaberLyrics.Game;
using IPALogger = IPA.Logging.Logger;

namespace SaberLyrics
{
    [Plugin(RuntimeOptions.SingleStartInit)]
    public class Plugin
    {
        internal static IPALogger Log { get; private set; }

        internal static string Version => typeof(Plugin).Assembly.GetName().Version.ToString(3);

        [Init]
        public void Init(IPALogger logger, Config config)
        {
            Log = logger;
            PluginConfig.Instance = config.Generated<PluginConfig>();
            Log.Info($"SaberLyrics {Version} loaded");
        }

        [OnStart]
        public void OnApplicationStart()
        {
            LyricsHost.Create();
        }

        [OnExit]
        public void OnApplicationQuit()
        {
            LyricsHost.Shutdown();
        }
    }
}
