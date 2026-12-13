# SaberLyrics

![SaberLyrics during a song: the current line fills in word by word while the lines roll past on a drum above the note highway](assets/demo.webp)

Synced lyrics floating above the Beat Saber note highway, styled after Apple Music:
big bold text, the current line bright and in focus, words lighting up as they are sung,
past and upcoming lines dimmed and slightly blurred, a springy scroll where lower lines
follow a beat later, and three breathing dots during instrumental breaks.

When the lyrics mark them, background vocals unfold in smaller text under the current
line and light up on their own timing, and a duet's second singer is drawn on the right.

![A duet: the second singer's lines sit on the right, the first singer's on the left](assets/duet.png)

Built for Beat Saber 1.47.0 (PC) with BSIPA 4.3.8. No other mods needed.

## Install

1. Install BSIPA (for example with BSManager or ModAssistant).
2. Download `SaberLyrics.dll` from the [Releases](../../releases) page and put it in `Beat Saber/Plugins/`.
3. Play a song. The first play of each song looks its lyrics up online; after that they load from disk.

On Linux with Proton, start the game through BSManager, or add `WINEDLLOVERRIDES="winhttp=n,b" %command%`
to Beat Saber's Steam launch options so BSIPA loads.

## Where lyrics come from

In this order:

1. `UserData/SaberLyrics/Lyrics/<Artist> - <Title>.lrc` (also `.lyricsfile.yaml` / `.srt`).
   Every downloaded song is saved here, so you can open and fix it.
2. A `lyrics.lrc`, `*.lrc`, `*.lyricsfile.yaml` or `lyrics.srt` file inside a custom map's folder.
3. [LastWave Lyrics](https://clashgram.org) and [LRCLIB](https://lrclib.net), queried together.
   The mod prefers versions with real word timing, compares each version's timing against the
   others to drop badly synced ones, and ignores word timing that looks machine-broken.

If nothing is found, a placeholder `.lrc` is written; paste lyrics into it, or leave it and the
mod searches again after a week.

Saved `.lrc` files use two small extensions so background vocals and duets survive:
a `[bg:<00:12.30>ooh <00:12.80>yeah<00:13.40>]` row right below its line, and a `v2:` prefix
on the second singer's lines (`[00:42.10]v2:...`).

## Fixing timing in game

Lyrics are synced to the album audio, and Beat Saber's edit of a song can differ a little.
During a song, flick either thumbstick right (lyrics later) or left (earlier), 0.1 s per flick. Hold to repeat.
Quick repeated steps speed up (up to 1 s per step), so big corrections take seconds.
The shift shows briefly above the lyrics and is saved into that song's `.lrc` as `[offset:...]`.

Beat Saber sometimes uses a different edit than the album that lyrics are synced to
(In the End uses the music video's shorter intro), which only a manual shift can fix.

## Settings

`UserData/SaberLyrics.json`. Changes apply while the game runs.

| Setting | Default | What it does |
|---|---|---|
| `Enabled` | `true` | Turn the mod on or off |
| `FetchOnline` | `true` | Look lyrics up online |
| `UseLastWave` | `true` | Also ask LastWave Lyrics |
| `ShowLyricsEarlierByMs` | `0` | Global timing shift for all songs (negative = later) |
| `TimingControls` | `true` | Thumbstick timing shift during songs |
| `WordSync` | `"Auto"` | `Auto` (real word timing, else estimated), `ExactOnly`, `Off` (whole lines) |
| `PositionX/Y/Z` | `0 / 4 / 15` | Where the lyrics float, in meters (Z is down the highway) |
| `FaceHead` | `true` | Tilt the lyrics toward the player |
| `Width` | `8` | Column width in meters; longer lines wrap |
| `FontSize` | `4.2` | About 42 cm tall letters |
| `Alignment` | `"Left"` | `Left` (Apple Music style) or `Center` |
| `LinesBefore` / `LinesAfter` | `1` / `2` | How many past / upcoming lines show |
| `InactiveOpacity` / `UnsungOpacity` | `0.32` / `0.42` | Brightness of other lines / not-yet-sung words |
| `InactiveScale` | `0.94` | Size of lines that are not current |
| `UpcomingFade` | `0.5` | How quickly text fades toward the bottom of the lyrics area (0 = long, soft fade; 1 = short, hard fade) |
| `Blur` | `1` | Blur on lines away from the current one (0 = off) |
| `InterludeDots` | `true` | Breathing dots during instrumental breaks |
| `WordLift` / `LongNoteEmphasis` | `true` | Sung words rise slightly; held words swell |
| `RollRadius` | `2.2` | Radius of the drum the lyrics roll on, in meters; smaller curves harder, 0 = flat |
| `LineDepth` | `0.15` | Extra distance back per line away from the current one, in meters |
| `SungWordDepth` | `0.35` | How far words step toward you once they are being sung, in meters (0 = flat) |
| `EmphasisDepth` | `1.0` | How far held words float toward you in 3D, in meters (0 = flat) |
| `TextColor` | `"#FFFFFF"` | Text color |
| `FontFile` | `""` | Use another font file (Linux paths work under Proton) |
| `FallbackFontFiles` | `[]` | Extra fonts for missing characters; `path|1` picks a face in a `.ttc` |
| `PreviewInMenu` | `false` | Loop the newest lyrics above the main menu, for tuning the look |

Japanese, Chinese and Korean lyrics fall back to Noto Sans CJK (from your Linux system, via
Proton's `Z:` drive) or to Windows CJK fonts.

## Building

You need the .NET SDK and a Beat Saber install with BSIPA (the build compiles against the game's own DLLs).
The build finds Beat Saber in the usual Steam folders on Windows and Linux. If yours is elsewhere, either pass it:

```bash
dotnet build SaberLyrics/SaberLyrics.csproj -p:BeatSaberDir="/path/to/Beat Saber"
```

or put it in a `BeatSaberDir.user.props` file in the repository root (git-ignored):

```xml
<Project>
  <PropertyGroup>
    <BeatSaberDir>/path/to/Beat Saber</BeatSaberDir>
  </PropertyGroup>
</Project>
```

The build copies the DLL into the game's `Plugins` folder (turn that off with `-p:CopyToPlugins=false`).

Tests for the parsing and matching core run without the game:

```bash
dotnet run --project SaberLyrics.Tests
dotnet run --project SaberLyrics.Tests -- --live   # also matches real songs against the live APIs
```

Some tests replay recorded LRCLIB/LastWave responses from `SaberLyrics.Tests/Data/`. Those files contain song
lyrics, so they are not in the repository, and those tests are skipped without them.

## Credits

- Lyrics: [LRCLIB](https://lrclib.net) and [LastWave Lyrics](https://clashgram.org)
  (which includes the [AMLL TTML DB](https://github.com/amll-dev/amll-ttml-db)).
  Lyrics belong to their songwriters and publishers; personal, non-commercial use.
- Font: [Inter](https://rsms.me/inter/) by Rasmus Andersson, SIL Open Font License 1.1
  (the bundled file is a static Display Bold cut; the license is unpacked next to it).

## License

MIT, see [LICENSE](LICENSE). The bundled Inter font is under the SIL Open Font License 1.1.
