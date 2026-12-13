using System;
using System.Collections.Generic;
using System.Text;
using SaberLyrics.Core;
using SaberLyrics.Services;
using TMPro;
using UnityEngine;
using UnityEngine.XR;

namespace SaberLyrics.UI
{
    /// <summary>
    /// The lyrics panel above the highway. Keeps the current line in a fixed focus slot, scrolls the
    /// list with springs (lines further down follow a little later, like Apple Music), and hands each
    /// visible line its fill/opacity/scale/blur for the frame.
    /// </summary>
    internal sealed class LyricsDisplay : MonoBehaviour
    {
        /// <summary>The list starts moving to the next line slightly before it is sung.</summary>
        private const float FocusLead = 0.15f;

        /// <summary>Extra delay per line below the focus when the list scrolls.</summary>
        private const float StaggerStep = 0.045f;

        private Func<double> _songTime;
        private SongInfo _song;
        private Lyrics _lyrics;
        private Timeline _timeline;
        private Transform _root;
        private TMP_FontAsset _font;

        private readonly Dictionary<int, LineView> _views = new Dictionary<int, LineView>();
        private readonly Dictionary<int, Spring> _gapHeights = new Dictionary<int, Spring>();
        private readonly List<int> _scratch = new List<int>();
        private float[] _heights = new float[16];
        private float[] _gaps = new float[16];
        private float[] _targets = new float[16];

        private DotsView _dots;
        private int _dotsItem = -1;
        private Spring _dotsY;
        private int _focus = -1;
        private float _globalAlpha;
        private float _animTime;
        private bool _configDirty;

        // In-song timing adjustment (thumbsticks / arrow keys).
        private IVRPlatformHelper _vr;
        private bool _timingControls;
        private int _stickDir;
        private float _stickRepeatAt;
        private TextMeshPro _label;
        private float _lastStepAt = -10f;
        private int _streak;
        private float _labelUntil = -1f;
        private float _saveAt = -1f;
        private bool _saved;

        private float _fontSize;
        private float _width;
        private float _gap;
        private float _dotsSlot;
        private bool _center;
        private Color32 _color = new Color32(255, 255, 255, 255);

        /// <param name="songTime">Current position in the song audio, in seconds.</param>
        public void Init(Func<double> songTime, SongInfo song)
        {
            _songTime = songTime;
            _song = song;
            _root = new GameObject("Lyrics Root").transform;
            _root.SetParent(transform, false);
            ApplyConfig();
            PluginConfig.Reloaded += OnConfigReloaded;
        }

        /// <summary>Lets the player shift this song's lyrics with the thumbsticks or arrow keys.</summary>
        public void EnableTimingControls(IVRPlatformHelper vr)
        {
            _vr = vr;
            _timingControls = true;
        }

        /// <summary>Largest per-song shift the controls allow, in seconds.</summary>
        private const double MaxNudge = 300.0;

        public void SetLyrics(Lyrics lyrics)
        {
            _lyrics = lyrics != null && lyrics.Lines.Count > 0 ? lyrics : null;
            Rebuild();
        }

        private void OnDestroy()
        {
            PluginConfig.Reloaded -= OnConfigReloaded;
            ClearViews();
        }

        private void OnConfigReloaded()
        {
            _configDirty = true;
        }

        private void ApplyConfig()
        {
            var cfg = PluginConfig.Instance;
            _fontSize = Mathf.Clamp(cfg.FontSize, 0.5f, 30f);
            _width = Mathf.Clamp(cfg.Width, 0.5f, 60f);
            _center = string.Equals(cfg.Alignment, "Center", StringComparison.OrdinalIgnoreCase);
            float em = _fontSize * 0.1f;
            _gap = em * 0.55f;
            _dotsSlot = em * 0.95f;
            _color = ColorUtility.TryParseHtmlString(cfg.TextColor ?? "#FFFFFF", out Color c) ? (Color32)c : new Color32(255, 255, 255, 255);

            var pos = new Vector3(cfg.PositionX, cfg.PositionY, cfg.PositionZ);
            transform.position = pos;
            var head = new Vector3(cfg.PositionX, 1.7f, 0f);
            transform.rotation = cfg.FaceHead && (pos - head).sqrMagnitude > 0.01f
                ? Quaternion.LookRotation(pos - head, Vector3.up)
                : Quaternion.identity;

            _font = FontManager.Primary(cfg);
        }

        private void Rebuild()
        {
            ClearViews();
            _focus = -1;
            _timeline = null;
            if (_lyrics == null || _font == null) return;

            var sb = new StringBuilder("●");
            foreach (var line in _lyrics.Lines)
            {
                sb.Append(line.Text);
                if (line.Background != null) sb.Append(line.Background.Text);
            }
            FontManager.EnsureCharacters(sb.ToString(), PluginConfig.Instance);

            _timeline = new Timeline(_lyrics, PluginConfig.Instance.InterludeDots);
            Plugin.Log.Info($"Showing {_lyrics.Lines.Count} lines ({(_lyrics.HasWordTiming ? "word-synced" : "line-synced")}) from {_lyrics.Source}");
        }

        private void ClearViews()
        {
            foreach (var v in _views.Values) v.Dispose();
            _views.Clear();
            _gapHeights.Clear();
            if (_dots != null)
            {
                _dots.Dispose();
                _dots = null;
            }
            _dotsItem = -1;
            if (_label != null)
            {
                Destroy(_label.gameObject);
                _label = null;
            }
        }

        private List<LyricSyllable> SyllablesFor(LyricLine line)
        {
            string mode = PluginConfig.Instance.WordSync ?? "Auto";
            if (mode.Equals("Off", StringComparison.OrdinalIgnoreCase)) return null;
            if (line.Syllables.Count > 0) return line.Syllables;
            if (mode.Equals("ExactOnly", StringComparison.OrdinalIgnoreCase)) return null;
            return line.EstimatedSyllables.Count > 0 ? line.EstimatedSyllables : null;
        }

        private LineView GetOrCreateView(int itemIndex)
        {
            if (_views.TryGetValue(itemIndex, out var view)) return view;
            var line = _lyrics.Lines[_timeline.Items[itemIndex].LineIndex];
            view = new LineView(itemIndex, _root, _font, _fontSize, _width, _center, line.Vocalist == 2, line,
                SyllablesFor(line), line.Background != null ? SyllablesFor(line.Background) : null);
            _views[itemIndex] = view;
            return view;
        }

        private void OnFocusChanged(int newFocus)
        {
            int old = _focus;
            _focus = newFocus;

            // Seeking (practice mode, restarts): rebuild instead of animating through half the song.
            if (old >= 0 && (newFocus < old || newFocus - old > 3))
            {
                foreach (var v in _views.Values) v.Dispose();
                _views.Clear();
                return;
            }

            foreach (var kv in _views)
            {
                var v = kv.Value;
                v.HeldTarget = v.CurrentTarget;
                int d = kv.Key - newFocus;
                v.ReleaseAt = old < 0 ? 0f : _animTime + (d > 0 ? Mathf.Min(d, 5) * StaggerStep : 0f);
            }
        }

        /// <summary>Lines inside the window are fully there; the spatial fade mask does the dimming.</summary>
        private static float RankAlpha(int rank) => 1f;

        private void EnsureCapacity(int n)
        {
            if (_heights.Length >= n) return;
            int size = Mathf.NextPowerOfTwo(n);
            _heights = new float[size];
            _gaps = new float[size];
            _targets = new float[size];
        }

        private void Update()
        {
            if (_songTime == null) return;
            var cfg = PluginConfig.Instance;
            if (_configDirty)
            {
                _configDirty = false;
                ClearViews();
                ApplyConfig();
                Rebuild();
            }
            if (_timeline == null || _timeline.Items.Count == 0) return;

            if (_timingControls && cfg.TimingControls) HandleTimingInput();
            UpdateTimingLabel();

            float dt = Time.deltaTime;
            _animTime += dt;
            double t = _songTime() + cfg.ShowLyricsEarlierByMs / 1000.0 + _lyrics.OffsetSeconds;

            float wantAlpha = cfg.Enabled && t < _timeline.LastEnd + 2.5 ? 1f : 0f;
            _globalAlpha = Anim.Approach(_globalAlpha, wantAlpha, wantAlpha > _globalAlpha ? 2.5f : 1.2f, dt);

            var items = _timeline.Items;
            int focus = _timeline.FindFocus(t + FocusLead);
            if (focus != _focus) OnFocusChanged(focus);

            int before = Mathf.Clamp(cfg.LinesBefore, 0, 6);
            int after = Mathf.Clamp(cfg.LinesAfter, 0, 8);
            int lo = focus, hi = focus;
            for (int i = focus - 1, lines = 0; i >= 0; i--)
            {
                lo = i;
                if (!items[i].IsInterlude && ++lines > before) break;
            }
            for (int i = focus + 1, lines = 0; i < items.Count; i++)
            {
                hi = i;
                if (!items[i].IsInterlude && ++lines > after) break;
            }

            _scratch.Clear();
            foreach (int key in _views.Keys)
            {
                if (key < lo || key > hi) _scratch.Add(key);
            }
            foreach (int key in _scratch)
            {
                _views[key].Dispose();
                _views.Remove(key);
            }

            // Slot heights. Interludes only take space while they are the focus.
            EnsureCapacity(hi - lo + 1);
            for (int i = lo; i <= hi; i++)
            {
                int k = i - lo;
                if (items[i].IsInterlude)
                {
                    _gapHeights.TryGetValue(i, out Spring sp);
                    sp.Step(i == focus && cfg.InterludeDots ? _dotsSlot : 0f, dt, 170f, 26f);
                    if (sp.Value < 0f) sp.Snap(0f);
                    _gapHeights[i] = sp;
                    _heights[k] = sp.Value;
                    _gaps[k] = _gap * Mathf.Clamp01(sp.Value / _dotsSlot);
                }
                else
                {
                    _heights[k] = GetOrCreateView(i).Height;
                    _gaps[k] = _gap;
                }
            }

            // Target tops: the focus item sits at y = 0, the rest stack above and below it.
            _targets[focus - lo] = 0f;
            for (int i = focus - 1; i >= lo; i--) _targets[i - lo] = _targets[i + 1 - lo] + _heights[i - lo] + _gaps[i - lo];
            for (int i = focus + 1; i <= hi; i++) _targets[i - lo] = _targets[i - 1 - lo] - _heights[i - 1 - lo] - _gaps[i - 1 - lo];

            float x = _center ? 0f : -_width * 0.5f;
            float em = _fontSize * 0.1f;

            // The fade lives in the panel, not on lines: text dims as it sits lower (or higher) and changes
            // smoothly while it scrolls through, like a lyrics box without the box.
            float fade = Mathf.Clamp01(cfg.UpcomingFade);
            float maskTopStart = 0.9f * em;
            float maskTopLength = 2.2f * em;
            float maskBottomStart = -1.15f * em;
            float maskBottomLength = em * (1.5f + 5.6f * (1f - fade));

            // Depth follows position too: the further a line sits from the current one, the further back it is,
            // so lines glide forward as they scroll into focus.
            float lineDepth = Mathf.Clamp(cfg.LineDepth, 0f, 3f);
            float lineStep = em * 1.65f;
            float focusCenter = -0.5f * _heights[focus - lo];

            // The lines are wrapped onto a horizontal drum: the current line sits at its front, the rest
            // curve away and tilt back, and advancing the lyrics rolls the drum.
            float rollRadius = cfg.RollRadius > 0.05f ? Mathf.Clamp(cfg.RollRadius, 0.5f, 100f) : 0f;

            for (int i = lo; i <= hi; i++)
            {
                if (items[i].IsInterlude) continue;
                var view = _views[i];
                int rank = _timeline.LineRank(focus, i);
                bool inWindow = rank >= -before && rank <= after;
                bool active = i == focus && t + FocusLead >= items[i].Start;
                float target = _targets[i - lo];
                float blurTarget = i == focus ? 0f : Mathf.Min(Mathf.Abs(rank), 3) * 0.9f * Mathf.Max(0f, cfg.Blur);

                if (!view.Placed)
                {
                    // New lines rise in from below (or drop in from above when scrolling back).
                    view.Y.Snap(target + (i > focus ? -0.6f : 0.6f) * em);
                    view.Scale.Snap(i == focus ? 1f : cfg.InactiveScale);
                    view.Alpha = 0f;
                    view.Blur = blurTarget;
                    view.HeldTarget = target;
                    view.ReleaseAt = 0f;
                    view.Placed = true;
                }

                float follow = _animTime >= view.ReleaseAt ? target : view.HeldTarget;
                view.CurrentTarget = follow;
                view.Y.Step(follow, dt, 95f, 17f);
                view.Scale.Step(i == focus ? 1f : cfg.InactiveScale, dt, 150f, 22f);
                view.Alpha = Anim.Approach(view.Alpha, inWindow ? RankAlpha(rank) : 0f, 7f, dt);
                view.Highlight = Anim.Approach(view.Highlight, active ? 1f : 0f, active ? 12f : 4.5f, dt);
                view.Blur = Anim.Approach(view.Blur, blurTarget, 6f, dt);
                if (view.HasBackground) view.BgExpand = Anim.Approach(view.BgExpand, active ? 1f : 0f, active ? 9f : 5f, dt);

                float lineX = view.RightSide ? _width * 0.5f : x;
                float halfH = view.Height * 0.5f;
                float centerY = view.Y.Value - halfH;
                float offsetFromFocus = centerY - focusCenter;
                float depth = lineDepth * Mathf.Abs(offsetFromFocus) / lineStep;
                view.FlatY = view.Y.Value;
                if (rollRadius > 0f)
                {
                    float angle = Mathf.Clamp(offsetFromFocus / rollRadius, -1.45f, 1.45f);
                    float cy = focusCenter + rollRadius * Mathf.Sin(angle);
                    float cz = rollRadius * (1f - Mathf.Cos(angle)) + depth;
                    // The line hangs from its top edge, so place the top half a line "up" along the drum surface.
                    view.GameObject.transform.localPosition = new Vector3(lineX, cy + halfH * Mathf.Cos(angle), cz + halfH * Mathf.Sin(angle));
                    view.GameObject.transform.localRotation = Quaternion.Euler(angle * Mathf.Rad2Deg, 0f, 0f);
                }
                else
                {
                    view.GameObject.transform.localPosition = new Vector3(lineX, view.Y.Value, depth);
                    view.GameObject.transform.localRotation = Quaternion.identity;
                }
                view.Render(new LineRenderState
                {
                    Time = t,
                    Alpha = view.Alpha * _globalAlpha,
                    Highlight = view.Highlight,
                    Scale = view.Scale.Value,
                    Blur = view.Blur,
                    InactiveOpacity = cfg.InactiveOpacity,
                    UnsungOpacity = cfg.UnsungOpacity,
                    Lift = cfg.WordLift,
                    Emphasis = cfg.LongNoteEmphasis,
                    EmphasisDepth = Mathf.Clamp(cfg.EmphasisDepth, 0f, 5f),
                    SungDepth = Mathf.Clamp(cfg.SungWordDepth, 0f, 3f),
                    Color = _color,
                    UseMask = true,
                    MaskTopStart = maskTopStart,
                    MaskTopLength = maskTopLength,
                    MaskBottomStart = maskBottomStart,
                    MaskBottomLength = maskBottomLength,
                });
            }

            UpdateDots(t, focus, lo, hi, x);
        }

        private void HandleTimingInput()
        {
            int step = 0;
            float size = 0.1f;

            if (_vr != null)
            {
                float x = 0f;
                try
                {
                    Vector2 l = _vr.GetThumbstickValue(XRNode.LeftHand);
                    Vector2 r = _vr.GetThumbstickValue(XRNode.RightHand);
                    x = Mathf.Abs(l.x) >= Mathf.Abs(r.x) ? l.x : r.x;
                }
                catch (Exception)
                {
                    _vr = null;
                }

                // A deliberate flick past 75% steps once; holding repeats.
                int dir = x > 0.75f ? 1 : (x < -0.75f ? -1 : 0);
                float now = Time.unscaledTime;
                if (dir == 0)
                {
                    if (Mathf.Abs(x) < 0.4f) _stickDir = 0;
                }
                else if (dir != _stickDir)
                {
                    _stickDir = dir;
                    step = dir;
                    _stickRepeatAt = now + 0.5f;
                }
                else if (now >= _stickRepeatAt)
                {
                    step = dir;
                    _stickRepeatAt = now + 0.12f;
                }
            }
            if (step == 0) return;

            // Quick repeated steps speed up, so big corrections don't take forever.
            float t0 = Time.unscaledTime;
            _streak = t0 - _lastStepAt < 0.35f ? _streak + 1 : 0;
            _lastStepAt = t0;
            float accel = _streak >= 10 ? 10f : _streak >= 6 ? 5f : _streak >= 3 ? 2.5f : 1f;
            size *= accel;

            // Right = lyrics later. LRC offsets count the other way (positive = earlier).
            double next = Math.Round((_lyrics.OffsetSeconds - step * size) * 1000.0) / 1000.0;
            _lyrics.OffsetSeconds = Math.Max(-MaxNudge, Math.Min(MaxNudge, next));
            _saveAt = Time.unscaledTime + 1.5f;
            _saved = false;
            ShowTimingLabel();
        }

        private void ShowTimingLabel()
        {
            if (_label == null)
            {
                var go = new GameObject("Lyrics Timing Label");
                go.SetActive(false);
                go.transform.SetParent(_root, false);
                _label = go.AddComponent<TextMeshPro>();
                _label.font = _font;
                _label.fontSharedMaterial = _font.material;
                _label.fontSize = _fontSize * 0.42f;
                _label.richText = false;
                _label.textWrappingMode = TextWrappingModes.NoWrap;
                _label.lineSpacing = -15f;
                _label.overflowMode = TextOverflowModes.Overflow;
                _label.alignment = _center ? TextAlignmentOptions.Bottom : TextAlignmentOptions.BottomLeft;
                _label.rectTransform.pivot = new Vector2(_center ? 0.5f : 0f, 0f);
                _label.rectTransform.sizeDelta = new Vector2(_width, 1f);
                go.SetActive(true);
            }

            int ms = (int)Math.Round(_lyrics.OffsetSeconds * 1000.0);
            string when = ms == 0 ? "unchanged" : (ms < 0 ? $"{-ms / 1000.0:0.0} s later" : $"{ms / 1000.0:0.0} s earlier");
            _label.text = "Lyrics " + when + (_saved ? "  ·  saved" : "") + "\nstick right: later, left: earlier";
            _labelUntil = Time.unscaledTime + 2.5f;
        }

        private void UpdateTimingLabel()
        {
            if (_saveAt > 0f && Time.unscaledTime >= _saveAt)
            {
                _saveAt = -1f;
                _saved = LyricsRepository.SaveOffset(_lyrics);
                ShowTimingLabel();
            }
            if (_label == null) return;

            float a = Mathf.Clamp01((_labelUntil - Time.unscaledTime) / 0.5f);
            if (Math.Abs(_label.alpha - a) > 0.004f) _label.alpha = a;
            float x = _center ? 0f : -_width * 0.5f;
            _label.transform.localPosition = new Vector3(x, _fontSize * 0.1f * 2.4f, -0.25f);
        }

        private void UpdateDots(double t, int focus, int lo, int hi, float x)
        {
            var items = _timeline.Items;
            // Draw the dots for the focused interlude, or for the one that is still collapsing.
            int item = -1;
            if (items[focus].IsInterlude) item = focus;
            else if (_dotsItem >= lo && _dotsItem <= hi && _gapHeights.TryGetValue(_dotsItem, out Spring s) && s.Value > 0.001f) item = _dotsItem;

            if (item < 0 || !PluginConfig.Instance.InterludeDots)
            {
                if (_dots != null) _dots.Hide();
                _dotsItem = -1;
                return;
            }

            if (_dots == null) _dots = new DotsView(_root, _font, _fontSize, _width, _center, _dotsSlot);
            if (item != _dotsItem) _dotsY.Snap(_targets[item - lo] - 0.3f * _fontSize * 0.1f);
            _dotsItem = item;
            _dotsY.Step(_targets[item - lo], Time.deltaTime, 95f, 17f);
            _gapHeights.TryGetValue(item, out Spring sp);
            float expansion = _dotsSlot > 0f ? sp.Value / _dotsSlot : 0f;
            _dots.Render(t, items[item].Start, items[item].End, _globalAlpha, x, _dotsY.Value, expansion, _color);
        }
    }
}
