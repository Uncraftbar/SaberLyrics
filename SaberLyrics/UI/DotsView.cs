using System;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SaberLyrics.UI
{
    /// <summary>
    /// The three dots shown during instrumental breaks: they fill one by one, breathe,
    /// and pop away right before the next line.
    /// </summary>
    internal sealed class DotsView : IDisposable
    {
        public readonly GameObject GameObject;
        private readonly TextMeshPro _text;
        private readonly float _slotHeight;
        private readonly float[] _fills = new float[3];

        private Vector3[][] _baseVerts;
        private int[] _cMesh;
        private int[] _cVert;
        private Vector2[] _center;
        private int _count;
        private Vector2 _groupCenter;
        private bool _rendering;
        private bool _visible = true;

        public DotsView(Transform parent, TMP_FontAsset font, float lyricFontSize, float width, bool center, float slotHeight)
        {
            _slotHeight = slotHeight;
            GameObject = new GameObject("Interlude Dots");
            GameObject.SetActive(false); // add TMP while inactive so it never goes looking for a default font
            GameObject.transform.SetParent(parent, false);

            _text = GameObject.AddComponent<TextMeshPro>();
            _text.font = font;
            _text.fontSharedMaterial = font.material;
            _text.fontSize = lyricFontSize * 0.42f;
            _text.richText = false;
            _text.textWrappingMode = TextWrappingModes.NoWrap;
            _text.overflowMode = TextOverflowModes.Overflow;
            _text.alignment = center ? TextAlignmentOptions.Top : TextAlignmentOptions.TopLeft;
            _text.characterSpacing = 45f;
            _text.color = Color.white;
            var rt = _text.rectTransform;
            rt.pivot = new Vector2(center ? 0.5f : 0f, 1f);
            rt.sizeDelta = new Vector2(width, 1f);

            GameObject.SetActive(true);
            TMPro_EventManager.TEXT_CHANGED_EVENT.Add(OnTextChanged);
            _text.text = "●●●";
            _text.ForceMeshUpdate(true, true);
            Cache();
        }

        public void Dispose()
        {
            TMPro_EventManager.TEXT_CHANGED_EVENT.Remove(OnTextChanged);
            if (GameObject != null) Object.Destroy(GameObject);
        }

        private void OnTextChanged(Object obj)
        {
            if (_rendering || !ReferenceEquals(obj, _text)) return;
            Cache();
            if (!_visible) Hide();
        }

        private void Cache()
        {
            var info = _text.textInfo;
            _baseVerts = new Vector3[info.materialCount][];
            for (int m = 0; m < info.materialCount; m++)
                _baseVerts[m] = info.meshInfo[m].vertices != null ? (Vector3[])info.meshInfo[m].vertices.Clone() : new Vector3[0];

            int n = info.characterCount;
            _cMesh = new int[n];
            _cVert = new int[n];
            _center = new Vector2[n];
            _count = 0;
            Vector2 sum = Vector2.zero;
            for (int i = 0; i < n; i++)
            {
                var ci = info.characterInfo[i];
                if (!ci.isVisible) continue;
                _cMesh[_count] = ci.materialReferenceIndex;
                _cVert[_count] = ci.vertexIndex;
                _center[_count] = new Vector2((ci.bottomLeft.x + ci.topRight.x) * 0.5f, (ci.bottomLeft.y + ci.topRight.y) * 0.5f);
                sum += _center[_count];
                _count++;
            }
            _groupCenter = _count > 0 ? sum / _count : Vector2.zero;
        }

        public void Hide()
        {
            _visible = false;
            Apply(0f, 1f, null);
        }

        /// <param name="slotTop">Top of the list slot the dots occupy, in parent space.</param>
        /// <param name="x">Left edge (left aligned) or center (centered) in parent space.</param>
        public void Render(double t, double start, double end, float alpha, float x, float slotTop, float expansion, Color32 color)
        {
            _visible = true;
            // Center the dots vertically in their slot.
            GameObject.transform.localPosition = new Vector3(x, slotTop - _slotHeight * 0.5f - _groupCenter.y, 0f);

            double span = Math.Max(0.001, end - start);
            float p = (float)Math.Max(0.0, Math.Min(1.0, (t - start) / span));
            float breathe = 1f + 0.07f * Mathf.Sin((float)(t * Math.PI * 2.0 / 2.4));
            float entry = Anim.SmoothStep01((float)((t - start) / 0.5));
            float exit = Mathf.Clamp01(1f - (float)((end - t) / 0.55));
            float pop = exit < 0.35f
                ? Mathf.Lerp(1f, 1.18f, Anim.SmoothStep01(exit / 0.35f))
                : Mathf.Lerp(1.18f, 0f, Anim.SmoothStep01((exit - 0.35f) / 0.65f));
            float groupScale = breathe * pop * Mathf.Lerp(0.6f, 1f, entry) * Mathf.Clamp01(expansion);
            float groupAlpha = alpha * entry * (exit < 0.35f ? 1f : 1f - Anim.SmoothStep01((exit - 0.35f) / 0.65f)) * Mathf.Clamp01(expansion * 1.5f);

            for (int k = 0; k < 3; k++) _fills[k] = Anim.SmoothStep01(p * 3f - k);
            Apply(groupAlpha, groupScale, _fills, color);
        }

        private void Apply(float alpha, float groupScale, float[] fills, Color32 color = default)
        {
            var info = _text.textInfo;
            if (_baseVerts == null || info.materialCount != _baseVerts.Length) Cache();
            _rendering = true;
            try
            {
                for (int k = 0; k < _count; k++)
                {
                    int m = _cMesh[k], v = _cVert[k];
                    var mi = info.meshInfo[m];
                    if (v + 3 >= mi.vertices.Length || v + 3 >= _baseVerts[m].Length) continue;
                    float fill = fills != null && k < fills.Length ? fills[k] : 0f;
                    float dotScale = groupScale * Mathf.Lerp(0.85f, 1f, fill);
                    float a = alpha * Mathf.Lerp(0.28f, 1f, fill);
                    Vector2 c = _center[k];
                    Vector2 gc = _groupCenter;
                    // Dots move toward the group center as the group shrinks, and each grows around itself.
                    Vector2 cc = gc + (c - gc) * groupScale;
                    for (int j = 0; j < 4; j++)
                    {
                        Vector3 b = _baseVerts[m][v + j];
                        mi.vertices[v + j] = new Vector3(cc.x + (b.x - c.x) * dotScale, cc.y + (b.y - c.y) * dotScale, b.z);
                        mi.colors32[v + j] = new Color32(color.r, color.g, color.b, (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
                    }
                }
                _text.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices | TMP_VertexDataUpdateFlags.Colors32);
            }
            finally
            {
                _rendering = false;
            }
        }
    }
}
