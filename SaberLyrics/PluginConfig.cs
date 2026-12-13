using System;
using System.Collections.Generic;
using IPA.Config.Stores.Attributes;
using IPA.Config.Stores.Converters;

namespace SaberLyrics
{
    /// <summary>
    /// Settings, stored by BSIPA in UserData/SaberLyrics.json. Edits to that file apply while the game runs.
    /// </summary>
    public class PluginConfig
    {
        public static PluginConfig Instance { get; internal set; }

        /// <summary>Raised after BSIPA reloads the file from disk.</summary>
        public static event Action Reloaded;

        public virtual bool Enabled { get; set; } = true;

        /// <summary>Look up lyrics on lrclib.net when no local file exists.</summary>
        public virtual bool FetchOnline { get; set; } = true;

        /// <summary>Also ask LastWave Lyrics (clashgram.org) for lyrics; it often has word timing LRCLIB lacks.</summary>
        public virtual bool UseLastWave { get; set; } = true;

        /// <summary>Loop the newest lyrics above the main menu, for tuning the look without starting a song.</summary>
        public virtual bool PreviewInMenu { get; set; } = false;

        /// <summary>Global timing nudge for every song. Positive shows lyrics earlier, negative later.</summary>
        public virtual int ShowLyricsEarlierByMs { get; set; } = 0;

        /// <summary>During a song: flicking a thumbstick left/right shifts that song's lyrics earlier/later (saved per song).</summary>
        public virtual bool TimingControls { get; set; } = true;

        /// <summary>"Auto" (real word timing, otherwise estimated), "ExactOnly" (only real word timing) or "Off" (whole lines).</summary>
        public virtual string WordSync { get; set; } = "Auto";

        // Placement, in meters. The note highway runs along +Z from the player at the origin.
        public virtual float PositionX { get; set; } = 0f;
        public virtual float PositionY { get; set; } = 4.0f;
        public virtual float PositionZ { get; set; } = 15f;

        /// <summary>Tilt the lyrics so they face the player's head.</summary>
        public virtual bool FaceHead { get; set; } = true;

        /// <summary>Width of the lyrics column in meters; longer lines wrap.</summary>
        public virtual float Width { get; set; } = 8f;

        /// <summary>Text size. 4.2 is roughly 42 cm tall letters.</summary>
        public virtual float FontSize { get; set; } = 4.2f;

        /// <summary>"Left" (Apple Music style) or "Center".</summary>
        public virtual string Alignment { get; set; } = "Left";

        public virtual int LinesBefore { get; set; } = 1;
        public virtual int LinesAfter { get; set; } = 2;

        // Look
        public virtual float InactiveOpacity { get; set; } = 0.32f;
        public virtual float UnsungOpacity { get; set; } = 0.42f;
        public virtual float InactiveScale { get; set; } = 0.94f;

        /// <summary>How quickly text fades toward the bottom of the lyrics area (0 = long, soft fade; 1 = short, hard fade).</summary>
        public virtual float UpcomingFade { get; set; } = 0.5f;
        public virtual float Blur { get; set; } = 1f;
        public virtual bool InterludeDots { get; set; } = true;
        public virtual bool WordLift { get; set; } = true;
        public virtual bool LongNoteEmphasis { get; set; } = true;

        /// <summary>Radius of the drum the lyrics roll on, in meters. Smaller curves harder; 0 = flat.</summary>
        public virtual float RollRadius { get; set; } = 2.2f;

        /// <summary>Extra distance back per line away from the current one, in meters (on top of the roll).</summary>
        public virtual float LineDepth { get; set; } = 0.15f;

        /// <summary>How far words step toward you once they are being sung, in meters (0 = flat).</summary>
        public virtual float SungWordDepth { get; set; } = 0.35f;

        /// <summary>How far held words float toward you in 3D, in meters (0 = flat).</summary>
        public virtual float EmphasisDepth { get; set; } = 1.0f;
        public virtual string TextColor { get; set; } = "#FFFFFF";

        /// <summary>Font file to use instead of the bundled Inter Display Bold. Linux paths work under Proton.</summary>
        public virtual string FontFile { get; set; } = "";

        /// <summary>Extra fonts for characters the main font lacks (e.g. Japanese). Append "|1" to pick a face in a .ttc.</summary>
        [UseConverter(typeof(ListConverter<string>))]
        [NonNullable]
        public virtual List<string> FallbackFontFiles { get; set; } = new List<string>();

        public virtual void OnReload()
        {
            Reloaded?.Invoke();
        }
    }
}
