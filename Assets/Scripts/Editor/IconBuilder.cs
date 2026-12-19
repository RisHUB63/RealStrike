#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

namespace RWS.EditorTools
{
    /// <summary>
    /// Makes the app icons from the RealStrike logo of the Figma file (lime rounded square with the dark focus brackets and plus),
    /// so the icon on the phone matches the logo inside the app. Run: Unity -batchmode -quit -executeMethod RWS.EditorTools.IconBuilder.Build
    /// Writes Assets/Icons/app_icon.png (iOS, full square), app_icon_bg/fg/mono.png (Android adaptive layers).
    /// </summary>
    public static class IconBuilder
    {
        const int Size = 1024;
        static readonly Color Lime = new Color32(0xca, 0xfb, 0x58, 255);
        static readonly Color Dark = new Color32(0x0e, 0x12, 0x13, 255);

        public static void Build()
        {
            var glyph = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            glyph.LoadImage(File.ReadAllBytes("Assets/Resources/Figma/Icons/focus_splash.png"));
            RectInt box = AlphaBounds(glyph);

            // iOS: the glyph fills about 54 % of the square, like the logo box in the app (the system rounds the corners)
            Save("Assets/Icons/app_icon.png", Compose(glyph, box, 0.54f, Lime, Dark, opaque: true));
            // Android adaptive icon: the visible area is the middle 66 %, so the glyph stays inside it
            Save("Assets/Icons/app_icon_bg.png", Solid(Lime));
            Save("Assets/Icons/app_icon_fg.png", Compose(glyph, box, 0.40f, Color.clear, Dark, opaque: false));
            Save("Assets/Icons/app_icon_mono.png", Compose(glyph, box, 0.40f, Color.clear, Color.black, opaque: false));
            AssetDatabase.Refresh();
            Debug.Log("[RWS] App icons rebuilt from the Figma logo");
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        static RectInt AlphaBounds(Texture2D t)
        {
            var px = t.GetPixels32();
            int x0 = t.width, y0 = t.height, x1 = -1, y1 = -1;
            for (int y = 0; y < t.height; y++)
                for (int x = 0; x < t.width; x++)
                    if (px[y * t.width + x].a > 8) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            return new RectInt(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        }

        static Texture2D Solid(Color c)
        {
            var t = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            var px = new Color32[Size * Size];
            for (int i = 0; i < px.Length; i++) px[i] = c;
            t.SetPixels32(px); t.Apply();
            return t;
        }

        /// <summary>Glyph (its alpha shape, tinted) centred on the canvas, 'fraction' of the canvas wide.</summary>
        static Texture2D Compose(Texture2D glyph, RectInt box, float fraction, Color background, Color tint, bool opaque)
        {
            var t = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            var px = new Color[Size * Size];
            float target = Size * fraction;
            float scale = target / Mathf.Max(box.width, box.height);
            float w = box.width * scale, h = box.height * scale;
            float left = (Size - w) / 2f, bottom = (Size - h) / 2f;
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    Color c = background;
                    float gx = (x - left) / scale + box.x, gy = (y - bottom) / scale + box.y;
                    if (gx >= box.x - 1 && gx < box.xMax + 1 && gy >= box.y - 1 && gy < box.yMax + 1)
                    {
                        float a = glyph.GetPixelBilinear((gx + 0.5f) / glyph.width, (gy + 0.5f) / glyph.height).a;
                        if (a > 0f) c = opaque ? Color.Lerp(background, tint, a) : new Color(tint.r, tint.g, tint.b, a);
                    }
                    px[y * Size + x] = c;
                }
            t.SetPixels(px); t.Apply();
            return t;
        }

        static void Save(string path, Texture2D t) { File.WriteAllBytes(path, t.EncodeToPNG()); Object.DestroyImmediate(t); }
    }
}
#endif
