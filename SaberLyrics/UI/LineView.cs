using System;
using System.Collections.Generic;
using SaberLyrics.Core;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SaberLyrics.UI
{
    internal struct LineRenderState
    {
        public double Time;
        public float Alpha;
        public float Highlight;
        public float Scale;
        public float Blur;
        public float InactiveOpacity;
        public float UnsungOpacity;
        public bool Lift;
        public bool Emphasis;

        /// <summary>How far (meters) held words float toward the player at full emphasis.</summary>
        public float EmphasisDepth;

        /// <summary>How far (meters) words move toward the player once they are being sung.</summary>
        public float SungDepth;
        public Color32 Color;

        /// <summary>Vertical scale pivot in the block's local space (filled in by LineView).</summary>
        public float PivotY;

        /// <summary>Where the block's origin sits in the panel's space (filled in by LineView).</summary>
        public float RootOffsetY;

        /// <summary>
        /// A fixed fade in the panel's space: text above MaskTopStart fades out over MaskTopLength,
        /// text below MaskBottomStart over MaskBottomLength. The current line ignores it.
        /// </summary>
        public bool UseMask;
        public float MaskTopStart;
        public float MaskTopLength;
        public float MaskBottomStart;
        public float MaskBottomLength;
    }

    /// <summary>
    /// One piece of text (a lyric line or its background vocals) as a 3D TextMeshPro object. All per-frame
    /// effects (word fill, lift, emphasis, scale, blur) rewrite the cached mesh, so text is never re-laid out.
    /// </summary>
    internal sealed class TextBlock : IDisposable
    {
        public readonly GameObject GameObject;
        public readonly TextMeshPro Text;
        public float Height { get; private set; }

        private string _content;
        private double _lineStart;
        private readonly float _em;
        private List<LyricSyllable> _syllables;

        private Vector3[][] _baseVerts;
        private Vector4[][] _baseUv0;
        private int _visible;
        private int[] _cMesh;
        private int[] _cVert;
        private int[] _cSyl;
        private int[] _cWord;
        private float[] _sLeft;
        private float[] _sRight;
        private WordInfo[] _words;
        private bool _cacheValid;
        private bool _rendering;
        private LineRenderState _last;
        private bool _hasLast;

        private struct WordInfo
        {
            public double Start;
            public double End;
            public float CenterX;
            public float CenterY;
            public bool Emphasize;
        }

        public TextBlock(Transform parent, string name, TMP_FontAsset font, float fontSize, float width, TextAlignmentOptions alignment, float pivotX)
        {
            GameObject = new GameObject(name);
            GameObject.SetActive(false); // add TMP while inactive so it never goes looking for a default font
            GameObject.transform.SetParent(parent, false);

            Text = GameObject.AddComponent<TextMeshPro>();
            Text.font = font;
            Text.fontSharedMaterial = font.material;
            Text.fontSize = fontSize;
            Text.richText = false;
            Text.textWrappingMode = TextWrappingModes.Normal;
            Text.overflowMode = TextOverflowModes.Overflow;
            Text.alignment = alignment;
            Text.lineSpacing = -10f;
            Text.characterSpacing = -1f;
            Text.color = Color.white;

            var rt = Text.rectTransform;
            rt.pivot = new Vector2(pivotX, 1f);
            rt.sizeDelta = new Vector2(width, 1f);

            _em = fontSize * 0.1f;
            GameObject.SetActive(true);
            TMPro_EventManager.TEXT_CHANGED_EVENT.Add(OnTextChanged);
        }

        public void SetText(string text, List<LyricSyllable> syllables, double lineStart)
        {
            _content = text ?? string.Empty;
            _syllables = syllables;
            _lineStart = lineStart;
            _cacheValid = false;
            Text.text = _content;
            Text.ForceMeshUpdate(true, true);
            if (!_cacheValid) Cache();
        }

        public void Dispose()
        {
            TMPro_EventManager.TEXT_CHANGED_EVENT.Remove(OnTextChanged);
            if (GameObject != null) Object.Destroy(GameObject);
        }

        private void OnTextChanged(Object obj)
        {
            if (_rendering || _content == null || !ReferenceEquals(obj, Text)) return;
            // TMP rebuilt the mesh (e.g. after the font atlas grew): re-read it and re-apply the effects.
            Cache();
            if (_hasLast) Render(_last);
        }

        private void Cache()
        {
            var info = Text.textInfo;
            int mc = info.materialCount;
            _baseVerts = new Vector3[mc][];
            _baseUv0 = new Vector4[mc][];
            for (int m = 0; m < mc; m++)
            {
                var mi = info.meshInfo[m];
                _baseVerts[m] = mi.vertices != null ? (Vector3[])mi.vertices.Clone() : new Vector3[0];
                _baseUv0[m] = mi.uvs0 != null ? (Vector4[])mi.uvs0.Clone() : new Vector4[0];
            }

            string text = _content ?? string.Empty;
            int sc = _syllables?.Count ?? 0;
            var sylOfChar = new int[text.Length];
            for (int i = 0; i < sylOfChar.Length; i++) sylOfChar[i] = -1;
            for (int s = 0; s < sc; s++)
            {
                var syl = _syllables[s];
                int a = Math.Max(0, syl.CharStart), b = Math.Min(text.Length, syl.CharEnd);
                for (int k = a; k < b; k++) sylOfChar[k] = s;
            }
            int[] wordOfChar = ComputeWords(text, out int wordCount);

            int n = info.characterCount;
            _cMesh = new int[n];
            _cVert = new int[n];
            _cSyl = new int[n];
            _cWord = new int[n];
            var cLeft = new float[n];
            var cRight = new float[n];
            var cBottom = new float[n];
            var cTop = new float[n];
            _visible = 0;
            for (int i = 0; i < n; i++)
            {
                var ci = info.characterInfo[i];
                if (!ci.isVisible) continue;
                int k = _visible++;
                _cMesh[k] = ci.materialReferenceIndex;
                _cVert[k] = ci.vertexIndex;
                int src = ci.index;
                bool inText = src >= 0 && src < text.Length;
                _cSyl[k] = inText ? sylOfChar[src] : -1;
                _cWord[k] = inText ? wordOfChar[src] : -1;
                cLeft[k] = ci.bottomLeft.x;
                cRight[k] = ci.topRight.x;
                cBottom[k] = ci.bottomLeft.y;
                cTop[k] = ci.topRight.y;
            }

            _sLeft = new float[sc];
            _sRight = new float[sc];
            for (int s = 0; s < sc; s++)
            {
                _sLeft[s] = float.MaxValue;
                _sRight[s] = float.MinValue;
            }
            for (int k = 0; k < _visible; k++)
            {
                int s = _cSyl[k];
                if (s < 0) continue;
                _sLeft[s] = Mathf.Min(_sLeft[s], cLeft[k]);
                _sRight[s] = Mathf.Max(_sRight[s], cRight[k]);
            }
            for (int s = 0; s < sc; s++)
            {
                if (_sLeft[s] > _sRight[s]) _sLeft[s] = _sRight[s] = 0f;
            }

            _words = new WordInfo[wordCount];
            var wMinX = new float[wordCount];
            var wMaxX = new float[wordCount];
            var wMinY = new float[wordCount];
            var wMaxY = new float[wordCount];
            var wChars = new int[wordCount];
            for (int w = 0; w < wordCount; w++)
            {
                wMinX[w] = wMinY[w] = float.MaxValue;
                wMaxX[w] = wMaxY[w] = float.MinValue;
                _words[w].Start = double.MaxValue;
                _words[w].End = double.MinValue;
            }
            for (int k = 0; k < _visible; k++)
            {
                int w = _cWord[k];
                if (w < 0 || w >= wordCount) continue;
                wChars[w]++;
                wMinX[w] = Mathf.Min(wMinX[w], cLeft[k]);
                wMaxX[w] = Mathf.Max(wMaxX[w], cRight[k]);
                wMinY[w] = Mathf.Min(wMinY[w], cBottom[k]);
                wMaxY[w] = Mathf.Max(wMaxY[w], cTop[k]);
            }
            for (int s = 0; s < sc; s++)
            {
                var syl = _syllables[s];
                int c = Math.Max(0, Math.Min(text.Length - 1, syl.CharStart));
                if (text.Length == 0) break;
                int w = wordOfChar[c];
                if (w < 0) continue;
                if (syl.Start < _words[w].Start) _words[w].Start = syl.Start;
                if (syl.End > _words[w].End) _words[w].End = syl.End;
            }
            for (int w = 0; w < wordCount; w++)
            {
                bool timed = _words[w].End > _words[w].Start && _words[w].Start != double.MaxValue;
                _words[w].CenterX = wChars[w] > 0 ? (wMinX[w] + wMaxX[w]) * 0.5f : 0f;
                _words[w].CenterY = wChars[w] > 0 ? (wMinY[w] + wMaxY[w]) * 0.5f : 0f;
                _words[w].Emphasize = timed && _words[w].End - _words[w].Start >= 1.0 && wChars[w] >= 1 && wChars[w] <= 12;
            }

            if (info.lineCount > 0)
            {
                float top = info.lineInfo[0].ascender;
                float bottom = info.lineInfo[info.lineCount - 1].descender;
                Height = Mathf.Max(top - bottom, _em * 0.8f);
            }
            else
            {
                Height = _em;
            }
            _cacheValid = true;
        }

        /// <summary>Word index per character: words split at whitespace, Han/kana characters stand alone.</summary>
        private static int[] ComputeWords(string text, out int count)
        {
            var w = new int[text.Length];
            int idx = -1;
            bool inWord = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    w[i] = -1;
                    inWord = false;
                    continue;
                }
                bool extender = TextUtil.IsKanaExtender(c);
                bool cjk = TextUtil.IsCjkUnit(c) && !extender;
                bool afterCjk = i > 0 && TextUtil.IsCjkUnit(text[i - 1]) && !extender;
                if (!inWord || cjk || afterCjk) idx++;
                w[i] = idx;
                inWord = true;
            }
            count = idx + 1;
            return w;
        }

        public void Render(LineRenderState s)
        {
            _last = s;
            _hasLast = true;
            if (!_cacheValid) Cache();

            var info = Text.textInfo;
            if (info.materialCount != _baseVerts.Length) Cache();

            _rendering = true;
            try
            {
                float em = _em;
                float pivotY = s.PivotY;
                float blurFactor = 1f / (1f + Mathf.Max(0f, s.Blur));
                double t = s.Time;
                bool hasSyl = _syllables != null && _syllables.Count > 0;
                float lineFill = t >= _lineStart ? 1f : 0f;
                float liftMax = s.Lift ? 0.05f * em : 0f;

                for (int k = 0; k < _visible; k++)
                {
                    int m = _cMesh[k];
                    int v = _cVert[k];
                    if (m < 0 || m >= info.materialCount) continue;
                    var mi = info.meshInfo[m];
                    Vector3[] baseV = _baseVerts[m];
                    Vector4[] baseUv = _baseUv0[m];
                    if (v + 3 >= baseV.Length || v + 3 >= mi.vertices.Length || v + 3 >= baseUv.Length) continue;

                    int si = hasSyl ? _cSyl[k] : -1;
                    bool gradient = false;
                    float edge = 0f, soft = 1f, lift = 0f;
                    // Sung (and currently sung) words step toward the player; untimed text moves with its line.
                    float sung = si >= 0 ? 0f : lineFill;
                    if (si >= 0)
                    {
                        var syl = _syllables[si];
                        double dur = Math.Max(0.001, syl.End - syl.Start);
                        float p = (float)TextUtil.Clamp01((t - syl.Start) / dur);
                        float left = _sLeft[si], right = _sRight[si];
                        soft = Mathf.Max(0.0001f, Mathf.Min(0.35f * em, 0.5f * (right - left) + 0.08f * em));
                        edge = Mathf.Lerp(left - soft, right + soft, p);
                        gradient = true;
                        float rise = Anim.EaseOutCubic((float)TextUtil.Clamp01((t - syl.Start) / Math.Max(0.35, dur)));
                        sung = rise;
                        if (liftMax > 0f) lift = liftMax * rise;
                    }

                    float wordScale = 1f, wordDy = 0f, wordDz = 0f, wcx = 0f, wcy = 0f;
                    int wi = _cWord[k];
                    if (s.Emphasis && wi >= 0 && wi < _words.Length && _words[wi].Emphasize)
                    {
                        float env = EmphasisEnvelope(t, _words[wi].Start, _words[wi].End);
                        wordScale = 1f + 0.07f * env * s.Highlight;
                        wordDy = 0.035f * em * env;
                        // Text faces -Z, so toward the player is -Z: held words really float out in 3D.
                        wordDz = -s.EmphasisDepth * env * s.Highlight;
                        wcx = _words[wi].CenterX;
                        wcy = _words[wi].CenterY;
                    }

                    float dy = (lift + wordDy) * s.Highlight;
                    for (int j = 0; j < 4; j++)
                    {
                        Vector3 b = baseV[v + j];
                        Vector3 p3 = b;
                        if (wordScale != 1f)
                        {
                            p3.x = wcx + (p3.x - wcx) * wordScale;
                            p3.y = wcy + (p3.y - wcy) * wordScale;
                        }
                        p3.y += dy;
                        p3.z += wordDz - s.SungDepth * sung * s.Highlight;
                        p3.x *= s.Scale;
                        p3.y = pivotY + (p3.y - pivotY) * s.Scale;
                        mi.vertices[v + j] = p3;

                        float fill = gradient ? 1f - Anim.SmoothStep01((b.x - (edge - soft)) / (2f * soft)) : lineFill;
                        float a = s.Alpha * Mathf.Lerp(s.InactiveOpacity, Mathf.Lerp(s.UnsungOpacity, 1f, fill), s.Highlight);
                        if (s.UseMask)
                        {
                            float yRoot = s.RootOffsetY + p3.y;
                            float mask = 1f;
                            if (yRoot > s.MaskTopStart) mask *= 1f - Anim.SmoothStep01((yRoot - s.MaskTopStart) / Mathf.Max(0.001f, s.MaskTopLength));
                            if (yRoot < s.MaskBottomStart) mask *= 1f - Anim.SmoothStep01((s.MaskBottomStart - yRoot) / Mathf.Max(0.001f, s.MaskBottomLength));
                            a *= Mathf.Lerp(mask, 1f, s.Highlight);
                        }
                        mi.colors32[v + j] = new Color32(s.Color.r, s.Color.g, s.Color.b, (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));

                        Vector4 uv = baseUv[v + j];
                        uv.w *= blurFactor;
                        mi.uvs0[v + j] = uv;
                    }
                }
                Text.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices | TMP_VertexDataUpdateFlags.Colors32 | TMP_VertexDataUpdateFlags.Uv0);
            }
            finally
            {
                _rendering = false;
            }
        }

        private static float EmphasisEnvelope(double t, double start, double end)
        {
            if (t <= start) return 0f;
            double dur = Math.Max(0.001, end - start);
            if (t <= end) return Anim.SmoothStep01((float)((t - start) / Math.Min(0.6, dur * 0.4)));
            return 1f - Anim.SmoothStep01((float)((t - end) / 0.5));
        }
    }

    /// <summary>
    /// A lyric line in the list: the main text plus, when the song has them, background vocals in smaller
    /// text underneath that unfold while the line is current. Duet lines of the second singer sit on the right.
    /// </summary>
    internal sealed class LineView : IDisposable
    {
        public readonly GameObject GameObject;
        public readonly int ItemIndex;
        public readonly bool RightSide;
        public LyricLine Line { get; }

        // Animation state, driven by LyricsDisplay.
        public Spring Y;
        public Spring Scale;
        public float Alpha;
        public float Highlight;
        public float Blur;
        public float BgExpand;

        /// <summary>The line's top in the flat (unrolled) layout, used for the fade mask.</summary>
        public float FlatY;
        public float CurrentTarget;
        public float HeldTarget;
        public float ReleaseAt;
        public bool Placed;

        private readonly TextBlock _main;
        private readonly TextBlock _bg;
        private readonly float _bgGap;
        private readonly float _bgDepth;

        public bool HasBackground => _bg != null;

        public float Height => _main.Height + (_bg != null ? BgExpand * (_bgGap + _bg.Height) : 0f);

        public LineView(int itemIndex, Transform parent, TMP_FontAsset font, float fontSize, float width, bool center, bool rightSide,
            LyricLine line, List<LyricSyllable> syllables, List<LyricSyllable> backgroundSyllables)
        {
            ItemIndex = itemIndex;
            RightSide = rightSide && !center;
            Line = line;
            GameObject = new GameObject("Lyric Line " + itemIndex);
            GameObject.transform.SetParent(parent, false);

            var alignment = center ? TextAlignmentOptions.Top : RightSide ? TextAlignmentOptions.TopRight : TextAlignmentOptions.TopLeft;
            float pivotX = center ? 0.5f : RightSide ? 1f : 0f;
            _main = new TextBlock(GameObject.transform, "Main", font, fontSize, width, alignment, pivotX);
            _main.SetText(line.Text, syllables, line.Start);

            if (line.Background != null && line.Background.Text.Length > 0)
            {
                _bg = new TextBlock(GameObject.transform, "Background", font, fontSize * 0.68f, width, alignment, pivotX);
                _bg.SetText(line.Background.Text, backgroundSyllables, line.Background.Start);
                _bgGap = fontSize * 0.1f * 0.15f;
                _bgDepth = fontSize * 0.1f * 0.35f;
            }
        }

        public void Render(LineRenderState s)
        {
            // The whole block (main + background) scales around its own middle.
            float pivotY = -Height * 0.5f;
            float rootY = FlatY;
            s.PivotY = pivotY;
            s.RootOffsetY = rootY;
            _main.Render(s);

            if (_bg != null)
            {
                float offset = -(_main.Height + _bgGap * BgExpand);
                // Background vocals sit a little behind their line.
                _bg.GameObject.transform.localPosition = new Vector3(0f, offset, _bgDepth);
                var b = s;
                b.PivotY = pivotY - offset;
                b.RootOffsetY = rootY + offset;
                b.Alpha = s.Alpha * Anim.SmoothStep01(BgExpand) * 0.9f;
                b.Scale = s.Scale * Mathf.Lerp(0.9f, 1f, BgExpand);
                b.Emphasis = false;
                _bg.Render(b);
            }
        }

        public void Dispose()
        {
            _main.Dispose();
            _bg?.Dispose();
            if (GameObject != null) Object.Destroy(GameObject);
        }
    }
}
