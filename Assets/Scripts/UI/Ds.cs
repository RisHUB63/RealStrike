using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RWS.UI
{
    /// <summary>
    /// The RealStrike design system, copied from the Figma file: colours, fonts, icons and the few building blocks every screen
    /// is made of (rounded boxes with a 1px border, text, buttons). All sizes are in Figma pixels (the design canvas is 852 x 393).
    /// </summary>
    public static class Ds
    {
        // ---------------------------------------------------------------- colours (hex from the Figma file)
        public static readonly Color Bg = H("0e1213");
        public static readonly Color Nav = H("131919");
        public static readonly Color Card = H("171e1e");
        public static readonly Color Line = H("333e3c");
        public static readonly Color Ink = H("f2f6ef");        // main text
        public static readonly Color Muted = H("a8b7af");      // secondary text
        public static readonly Color Lime = H("cafb58");       // accent
        public static readonly Color OnLime = H("0e1213");     // text on the accent

        public static readonly Color TabOn = H("28351d"), TabOnLine = H("475930");
        public static readonly Color ChoiceOn = H("242f1c"), ChoiceOnLine = H("84a744");
        public static readonly Color PickOn = H("29391c"), PickOnLine = H("637d39");
        public static readonly Color CategoryOn = H("26331c");
        public static readonly Color PickOff = H("202928");
        public static readonly Color ButtonBg = H("232d2b");   // secondary button
        public static readonly Color JoinBtn = H("222c2a");
        public static readonly Color CodePill = H("202a25"), CodePillLine = H("425346");
        public static readonly Color Tile = H("202a28");       // stat tile
        public static readonly Color RowMe = H("242f20"), RowMeLine = H("465839");
        public static readonly Color Row = H("1c2524"), RowLine = H("2b3734");
        public static readonly Color KickBg = H("302322"), KickLine = H("654745"), KickText = H("ffabaa");
        public static readonly Color RescanBg = H("28351d"), RescanLine = H("556c34");
        public static readonly Color DisabledBg = H("222a29"), DisabledLine = H("35403e"), DisabledText = H("a1aca7");
        public static readonly Color DialogBg = H("1c2523"), DialogLine = H("536458"), Amber = H("ffc684");
        public static readonly Color Backdrop = new Color(10f / 255f, 14f / 255f, 14f / 255f, 199f / 255f);
        public static readonly Color StrikeRed = H("7d0f11");

        public static Color H(string hex)
        {
            ColorUtility.TryParseHtmlString("#" + hex, out var c);
            return c;
        }

        // ---------------------------------------------------------------- fonts: Space Grotesk (headings), Inter (text), IBM Plex Mono (labels)
        static Font _grotesk, _inter, _interBold, _mono;
        public static Font Grotesk => _grotesk != null ? _grotesk : _grotesk = LoadFont("SpaceGrotesk-Bold");
        public static Font Inter => _inter != null ? _inter : _inter = LoadFont("Inter-Regular");
        public static Font InterBold => _interBold != null ? _interBold : _interBold = LoadFont("Inter-Bold");
        public static Font Mono => _mono != null ? _mono : _mono = LoadFont("IBMPlexMono-Medium");

        static Font LoadFont(string name)
        {
            var f = Resources.Load<Font>("Fonts/" + name);
            return f != null ? f : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");   // never blank if a font is missing
        }

        // ---------------------------------------------------------------- pictures
        static readonly Dictionary<string, Sprite> _sprites = new Dictionary<string, Sprite>();

        /// <summary>An icon from the Figma file (Resources/Figma/Icons/name.png).</summary>
        public static Sprite Icon(string name) => Load("Figma/Icons/" + name);

        /// <summary>A photo from the Figma file (Resources/Figma/Photos/name.png).</summary>
        public static Sprite Photo(string name) => Load("Figma/Photos/" + name);

        static Sprite Load(string path)
        {
            if (_sprites.TryGetValue(path, out var s) && s != null) return s;
            var tex = Resources.Load<Texture2D>(path);
            s = tex != null ? Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f) : null;
            _sprites[path] = s;
            return s;
        }

        static Sprite _circle;
        /// <summary>A soft white circle (status dots).</summary>
        public static Sprite Circle()
        {
            if (_circle != null) return _circle;
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f));
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(n / 2f - d) * 255f));
                }
            tex.SetPixels32(px); tex.Apply();
            return _circle = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
        }

        // ---------------------------------------------------------------- building blocks
        /// <summary>
        /// A rounded rectangle with an optional 1px border (the Figma "fill + stroke"). Returns the OUTER image; children go on it.
        /// radius is in Figma px. The fill is a child named "Fill".
        /// </summary>
        public static Image Box(Transform parent, string name, Color fill, Color? border, float radius)
        {
            var outer = NewImage(parent, name);
            Round(outer, radius);
            if (border.HasValue)
            {
                outer.color = border.Value;
                var inner = NewImage(outer.transform, "Fill");
                Round(inner, Mathf.Max(0f, radius - 1f));
                inner.color = fill;
                var rt = inner.rectTransform;
                rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
                rt.offsetMin = new Vector2(1, 1); rt.offsetMax = new Vector2(-1, -1);
                inner.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;   // a layout group on the box must not move the fill
            }
            else outer.color = fill;
            return outer;
        }

        /// <summary>Changes the fill and border of a Box built with Box().</summary>
        public static void Paint(Image box, Color fill, Color? border)
        {
            var inner = box.transform.Find("Fill");
            if (inner != null) { box.color = border ?? fill; inner.GetComponent<Image>().color = fill; }
            else box.color = fill;
        }

        public static Image NewImage(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.raycastTarget = false;
            return img;
        }

        /// <summary>Rounded corners on any Image: a stretchable 9-slice with the given corner radius (Figma px).</summary>
        public static void Round(Image img, float radius)
        {
            img.sprite = IconFactory.Rounded();
            img.type = Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = 22f / Mathf.Max(0.5f, radius);   // the sprite has a 22px corner
        }

        public static Image Pic(Transform parent, string name, Sprite sprite, float w, float h, Color? tint = null)
        {
            var img = NewImage(parent, name);
            img.sprite = sprite;
            img.color = tint ?? Color.white;
            img.preserveAspect = true;
            img.rectTransform.sizeDelta = new Vector2(w, h);
            return img;
        }

        public static Text Label(Transform parent, string name, string text, Font font, int size, Color color, TextAnchor align = TextAnchor.MiddleLeft,
                                 float tracking = float.NaN)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = font;
            t.fontStyle = FontStyle.Normal;   // the bold look comes from the bold font file itself
            t.text = text;
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.supportRichText = true;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;

            // the Figma file spaces its small mono labels (10 px) by +8%; an explicit value (e.g. -5% on the splash title) wins
            if (float.IsNaN(tracking)) tracking = font == Mono && size == 10 ? 0.08f : 0f;
            if (Mathf.Abs(tracking) > 0.0001f) go.AddComponent<LetterSpacing>().Spacing = tracking * size;
            return t;
        }

        // ---------------------------------------------------------------- layout helpers
        public static void At(RectTransform rt, Vector2 anchor, Vector2 pivot, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = pivot;
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
        }

        /// <summary>Top-left anchored: x to the right, y DOWN from the top edge (like Figma).</summary>
        public static void TL(RectTransform rt, float x, float y, float w, float h) => At(rt, new Vector2(0, 1), new Vector2(0, 1), x, -y, w, h);
        public static void TR(RectTransform rt, float x, float y, float w, float h) => At(rt, new Vector2(1, 1), new Vector2(1, 1), -x, -y, w, h);
        public static void BL(RectTransform rt, float x, float y, float w, float h) => At(rt, new Vector2(0, 0), new Vector2(0, 0), x, y, w, h);
        public static void BR(RectTransform rt, float x, float y, float w, float h) => At(rt, new Vector2(1, 0), new Vector2(1, 0), -x, y, w, h);
        public static void Center(RectTransform rt, float x, float y, float w, float h) => At(rt, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), x, y, w, h);

        /// <summary>Stretches to the parent with insets (left, top, right, bottom).</summary>
        public static void Fill(RectTransform rt, float l = 0, float t = 0, float r = 0, float b = 0)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(l, b); rt.offsetMax = new Vector2(-r, -t);
        }

        /// <summary>Stretches across the parent's width, fixed height, from the top edge down.</summary>
        public static void TopBand(RectTransform rt, float l, float y, float r, float h)
        {
            rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(1, 1); rt.pivot = new Vector2(0.5f, 1);
            rt.offsetMin = new Vector2(l, -y - h); rt.offsetMax = new Vector2(-r, -y);
        }

        // ---------------------------------------------------------------- buttons
        public enum Look { Lime, Plain, Quiet, Pick, Danger, Disabled, Rescan }

        /// <summary>A button as in the design: a rounded box with an optional icon and a label, reacting the moment it is touched.</summary>
        public static Image Button(Transform parent, string name, string label, Sprite icon, Look look, float w, float h, Action onDown,
                                   int fontSize = 11, bool iconAfter = false, float radius = 5f)
        {
            var box = Box(parent, name, FillOf(look), LineOf(look), radius);
            box.raycastTarget = true;
            box.rectTransform.sizeDelta = new Vector2(w, h);

            var row = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(box.transform, false);
            Fill(row.GetComponent<RectTransform>());
            var hl = row.GetComponent<HorizontalLayoutGroup>();
            hl.childAlignment = TextAnchor.MiddleCenter;
            hl.spacing = 6f;
            hl.childControlWidth = hl.childControlHeight = true;
            hl.childForceExpandWidth = hl.childForceExpandHeight = false;

            Image ic = null;
            if (icon != null && !iconAfter) ic = AddIcon(row.transform, icon, fontSize + 2);
            var t = Label(row.transform, "Label", label, InterBold, fontSize, TextOf(look), TextAnchor.MiddleCenter);
            if (icon != null && iconAfter) ic = AddIcon(row.transform, icon, fontSize + 3);

            var hold = box.gameObject.AddComponent<HoldButton>();
            hold.PressScale = 0.97f;
            hold.Down += () => onDown?.Invoke();
            return box;
        }

        static Image AddIcon(Transform parent, Sprite s, float size)
        {
            var img = Pic(parent, "Icon", s, size, size);
            var le = img.gameObject.AddComponent<LayoutElement>();
            le.preferredWidth = size; le.preferredHeight = size;
            return img;
        }

        public static Color FillOf(Look l) => l == Look.Lime ? Lime : l == Look.Pick ? PickOn : l == Look.Danger ? KickBg
            : l == Look.Disabled ? DisabledBg : l == Look.Rescan ? RescanBg : l == Look.Quiet ? JoinBtn : ButtonBg;
        public static Color LineOf(Look l) => l == Look.Lime ? Lime : l == Look.Pick ? PickOnLine : l == Look.Danger ? KickLine
            : l == Look.Disabled ? DisabledLine : l == Look.Rescan ? RescanLine : Line;
        public static Color TextOf(Look l) => l == Look.Lime ? OnLime : l == Look.Pick || l == Look.Rescan ? Lime : l == Look.Danger ? KickText
            : l == Look.Disabled ? DisabledText : Ink;

        /// <summary>Re-colours a button made by Button() to another look.</summary>
        public static void SetLook(Image button, Look look)
        {
            Paint(button, FillOf(look), LineOf(look));
            foreach (var t in button.GetComponentsInChildren<Text>(true)) t.color = TextOf(look);
        }

        public static void SetLabel(Image button, string text)
        {
            var t = button.GetComponentInChildren<Text>(true);
            if (t != null) t.text = text;
        }
    }
}
