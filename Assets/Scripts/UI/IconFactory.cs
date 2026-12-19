using System;
using UnityEngine;

namespace RWS.UI
{
    /// <summary>
    /// Button icons drawn in code (white on transparent, tinted by the Image colour): no image files needed.
    /// Each icon is a set of simple shapes (rings, arcs, lines, triangles) measured in a -1..1 square and anti-aliased.
    /// </summary>
    public static class IconFactory
    {
        const int Size = 128;

        public static Sprite Fire() => Make((x, y) =>          // crosshair: ring, four ticks, dot
            Max(Ring(x, y, 0.58f, 0.075f),
                Seg(x, y, 0f, 0.9f, 0f, 0.36f, 0.075f), Seg(x, y, 0f, -0.9f, 0f, -0.36f, 0.075f),
                Seg(x, y, 0.9f, 0f, 0.36f, 0f, 0.075f), Seg(x, y, -0.9f, 0f, -0.36f, 0f, 0.075f),
                Disc(x, y, 0f, 0f, 0.12f)));

        public static Sprite Reload() => Make((x, y) =>        // circular arrow
        {
            float a = Mathf.Atan2(y, x) * Mathf.Rad2Deg; if (a < 0) a += 360f;
            float arc = (a > 50f && a < 330f) ? Ring(x, y, 0.58f, 0.1f) : 0f;
            float head = Tri(x, y, new Vector2(0.62f, 0.62f), new Vector2(0.98f, 0.18f), new Vector2(0.2f, 0.22f));
            return Max(arc, head);
        });

        public static Sprite Swap() => Make((x, y) =>          // two arrows, opposite ways
            Max(Seg(x, y, -0.75f, 0.32f, 0.45f, 0.32f, 0.085f), Tri(x, y, new Vector2(0.85f, 0.32f), new Vector2(0.4f, 0.65f), new Vector2(0.4f, -0.01f)),
                Seg(x, y, 0.75f, -0.32f, -0.45f, -0.32f, 0.085f), Tri(x, y, new Vector2(-0.85f, -0.32f), new Vector2(-0.4f, 0.01f), new Vector2(-0.4f, -0.65f))));

        public static Sprite Aim() => Make((x, y) =>           // scope: ring with a fine cross
            Max(Ring(x, y, 0.72f, 0.06f), Ring(x, y, 0.3f, 0.045f),
                Seg(x, y, -0.95f, 0f, 0.95f, 0f, 0.03f), Seg(x, y, 0f, -0.95f, 0f, 0.95f, 0.03f)));

        public static Sprite Gear() => Make((x, y) =>          // cog with 8 teeth and a hole
        {
            float r = Mathf.Sqrt(x * x + y * y);
            float a = Mathf.Atan2(y, x);
            float tooth = Mathf.Cos(a * 8f) > 0.25f ? 0.86f : 0.66f;
            float body = Mathf.Clamp01((tooth - r) * 40f);
            float hole = Mathf.Clamp01((r - 0.28f) * 40f);
            return body * hole;
        });

        public static Sprite Scan() => Make((x, y) =>          // person in a frame
            Max(Disc(x, y, 0f, 0.3f, 0.2f), Seg(x, y, -0.25f, -0.3f, 0.25f, -0.3f, 0.17f), Corner(x, y)));

        static Sprite _rounded;

        /// <summary>
        /// A white rounded rectangle that stretches to any size without bending its corners (9-slice): set the Image to
        /// Sliced. Used for every button, card and panel so the whole game shares one soft, modern shape.
        /// </summary>
        public static Sprite Rounded()
        {
            if (_rounded != null) return _rounded;
            const int n = 64; const float r = 22f;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float cx = Mathf.Clamp(x + 0.5f, r, n - r), cy = Mathf.Clamp(y + 0.5f, r, n - r);
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(r - d + 0.5f) * 255f));
                }
            tex.SetPixels32(px);
            tex.Apply();
            _rounded = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(r, r, r, r));
            return _rounded;
        }

        /// <summary>Gives an Image the rounded shape (softer corners on smaller items via the multiplier).</summary>
        public static void Round(UnityEngine.UI.Image img, float cornerScale = 1f)
        {
            img.sprite = Rounded();
            img.type = UnityEngine.UI.Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = 1f / Mathf.Max(0.2f, cornerScale);
        }

        // ---------------------------------------------------------------- shapes (return 0..1 coverage)

        const float Px = 2f / Size;   // one pixel in -1..1 units

        static float Edge(float d) => Mathf.Clamp01(0.5f - d / Px);   // d < 0 inside

        static float Ring(float x, float y, float r, float t) => Edge(Mathf.Abs(Mathf.Sqrt(x * x + y * y) - r) - t);

        static float Disc(float x, float y, float cx, float cy, float r) => Edge(Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r);

        static float Seg(float x, float y, float ax, float ay, float bx, float by, float t)
        {
            var p = new Vector2(x - ax, y - ay); var b = new Vector2(bx - ax, by - ay);
            float h = Mathf.Clamp01(Vector2.Dot(p, b) / Vector2.Dot(b, b));
            return Edge((p - b * h).magnitude - t);
        }

        static float Tri(float x, float y, Vector2 a, Vector2 b, Vector2 c)
        {
            var p = new Vector2(x, y);
            float d1 = Side(p, a, b), d2 = Side(p, b, c), d3 = Side(p, c, a);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
            return neg && pos ? 0f : 1f;
        }

        static float Side(Vector2 p, Vector2 a, Vector2 b) => (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);

        static float Corner(float x, float y)
        {
            float c = 0f;
            foreach (var sx in new[] { -1f, 1f })
                foreach (var sy in new[] { -1f, 1f })
                {
                    c = Mathf.Max(c, Seg(x, y, sx * 0.9f, sy * 0.9f, sx * 0.55f, sy * 0.9f, 0.05f));
                    c = Mathf.Max(c, Seg(x, y, sx * 0.9f, sy * 0.9f, sx * 0.9f, sy * 0.55f, 0.05f));
                }
            return c;
        }

        static float Max(params float[] v) { float m = 0f; foreach (var f in v) m = Mathf.Max(m, f); return m; }

        static Sprite Make(Func<float, float, float> shape)
        {
            var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[Size * Size];
            for (int j = 0; j < Size; j++)
                for (int i = 0; i < Size; i++)
                {
                    float x = (i + 0.5f) / Size * 2f - 1f, y = (j + 0.5f) / Size * 2f - 1f;
                    px[j * Size + i] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(shape(x, y)) * 255f));
                }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, Size, Size), new Vector2(0.5f, 0.5f), 100f);
        }
    }
}
