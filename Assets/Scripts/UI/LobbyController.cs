using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using RWS.Combat;

namespace RWS.UI
{
    /// <summary>One player in the room list.</summary>
    public struct LobbyRow
    {
        public string Id;
        public string Label;        // "P2  Bob"
        public bool IsMe;
        public bool IsAdmin;
        public bool Ready;          // the player marked themselves ready
        public bool Synced;         // this player's phone has every scan of the room
        public bool CanKick;        // the host can remove this player
        public bool Scanned;        // this player has been scanned (by anyone: one scan is shared with every phone)
        public string ScannedBy;    // whose phone scanned them
    }

    /// <summary>
    /// Everything before the battle, built from code:
    ///   HOME   your name, the game mode (Free for all; Teams comes later), CREATE a room or JOIN one with a 4-character code
    ///   ROOM   the room code, who is in, who you still have to scan, who is ready; the admin starts the match
    ///   SCAN   the scanning window: a guide frame, FRONT / BACK steps, progress and live tips (also used during the match)
    /// </summary>
    public partial class LobbyController : MonoBehaviour
    {
        public event Action<string> CreatePressed;           // name
        public event Action<string, string> JoinPressed;     // name, code
        public event Action<string> ScanPlayerPressed;       // player id
        public event Action StartPressed;
        public event Action LeavePressed;
        public event Action ScanCancelled;
        public event Action Clicked;                         // any button: click sound
        public event Action ClearScanPressed;                // "changed clothes?": forget my saved scan
        public event Action HomeShown;
        public event Action<bool> ReadyToggled;              // I mark myself ready / not ready
        public event Action<string> KickPressed;             // host: remove this player
        public event Action CopyCodePressed;

        const string NamePref = "rws.name";
        const int RowMax = 5;   // free for all: at most 5 players in a room (the host's room accepts no more)

        Font _font;
        Sprite _white, _circle;
        RectTransform _root;                 // safe area of the scan / busy canvas (1920 x 1080 reference)
        GameObject _scan, _busy;
        Text _busyText;

        // scan window
        Text _scanTitle, _scanHint;
        Image _scanFill;
        public static readonly string[] ScanSides = { "FRONT", "LEFT", "BACK", "RIGHT" };
        readonly Image[] _stepBg = new Image[4];
        readonly Text[] _stepTx = new Text[4];
        readonly Image[] _corners = new Image[8];

        public bool ScanOpen => _scan.activeSelf;

        // ---- loadout: the two weapons taken into the match (saved on the phone)
        const string LoadA = "rws.loadout.a", LoadB = "rws.loadout.b";
        int _loadA, _loadB;

        public int LoadoutA => _loadA;
        public int LoadoutB => _loadB;

        /// <summary>The saved pair of weapons (Falcon AR30 + Viper P12 the first time).</summary>
        public static void SavedLoadout(out int a, out int b)
        {
            a = Mathf.Clamp(PlayerPrefs.GetInt(LoadA, 2), 0, WeaponRegistry.Count - 1);
            b = Mathf.Clamp(PlayerPrefs.GetInt(LoadB, 0), 0, WeaponRegistry.Count - 1);
            if (a == b) b = (a + 1) % WeaponRegistry.Count;
        }

        public static LobbyController Create()
        {
            var go = new GameObject("RWS_Lobby");
            var c = go.AddComponent<LobbyController>();
            c.Build();
            return c;
        }

        // ---------------------------------------------------------------- screens

        // ---------------------------------------------------------------- scan window

        /// <summary>portrait: the screen is upright for scanning (the whole person fits the frame better).</summary>
        public void ShowScan(string who, bool portrait = false)
        {
            HideScreens();   // the room screen would darken the camera picture
            LayoutScan(portrait);
            _scan.SetActive(true);
            _scanTitle.text = "SCANNING  " + who;
            SetScan(0, false, 0, 6, "Point at " + who + ". Whole body inside the frame", false);
        }

        /// <summary>
        /// step = the side being scanned (0 front, 1 left, 2 back, 3 right; 4 = all done); turning = the pause while the
        /// player turns to that side. good = a usable body is in view right now.
        /// </summary>
        public void SetScan(int step, bool turning, int samples, int need, string hint, bool good)
        {
            _scanHint.text = hint;
            _scanFill.fillAmount = need > 0 ? Mathf.Clamp01(samples / (float)need) : 0f;
            _scanFill.color = good ? new Color(0.3f, 0.95f, 0.45f) : new Color(1f, 0.65f, 0.2f);
            Color corner = good ? new Color(0.3f, 1f, 0.45f, 1f) : new Color(1f, 1f, 1f, 0.9f);
            foreach (var c in _corners) c.color = corner;

            Color done = new Color(0.15f, 0.6f, 0.25f, 0.95f), now = new Color(0.9f, 0.5f, 0.1f, 0.98f), later = new Color(0.25f, 0.25f, 0.3f, 0.9f);
            for (int i = 0; i < 4; i++)
            {
                bool isDone = i < step, isNow = i == step && !turning;
                _stepBg[i].color = isDone ? done : isNow ? now : later;
                _stepTx[i].text = (i + 1) + " " + ScanSides[i] + (isDone ? " OK" : "");
            }
        }

        public void HideScan() { _scan.SetActive(false); }

        // ---------------------------------------------------------------- construction

        void Build()
        {
            _font = Ds.InterBold;
            _white = MakeSprite(4);
            _circle = MakeSprite(128);

            // canvas 1: the scan window and the "joining..." screen (1920 x 1080 reference), above everything
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 210;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            gameObject.AddComponent<GraphicRaycaster>();

            _root = new GameObject("Safe", typeof(RectTransform)).GetComponent<RectTransform>();
            _root.SetParent(transform, false);
            FitSafeArea();

            SavedLoadout(out _loadA, out _loadB);
            BuildBusy();
            BuildScan();
            BuildDesignScreens();   // canvas 2: splash, dashboard, loadout, lobby, notices (the Figma design, 852 x 393)
            _scan.SetActive(false);
            ShowSplash();
        }

        void BuildBusy()
        {
            _busy = MakeScreen("Busy", new Color(Ds.Bg.r, Ds.Bg.g, Ds.Bg.b, 0.96f));
            _busyText = Txt("Text", _busy.transform, "", 40, TextAnchor.MiddleCenter, FontStyle.Bold);
            _busyText.supportRichText = true;
            Stretch(_busyText.rectTransform);
            Button(_busy.transform, "CANCEL", new Vector2(0.5f, 0), new Vector2(0, 60), new Vector2(300, 90), Ds.ButtonBg, 32, () => LeavePressed?.Invoke())
                .GetComponent<RectTransform>().pivot = new Vector2(0.5f, 0);
        }

        // scan window parts that move between landscape and portrait
        Image _dimL, _dimR, _dimT, _dimB;
        Image _scanBar;
        RectTransform _scanCancel;
        bool _scanPortrait;

        /// <summary>The scanning window: darkened edges, a body-shaped guide frame, the two steps, progress and a live tip.</summary>
        void BuildScan()
        {
            _scan = new GameObject("Scan", typeof(RectTransform));
            _scan.transform.SetParent(transform, false);
            Stretch(_scan.GetComponent<RectTransform>());

            Color dark = new Color(0, 0, 0, 0.55f);
            _dimL = Img("DimL", _scan.transform, _white, dark);
            _dimR = Img("DimR", _scan.transform, _white, dark);
            _dimT = Img("DimT", _scan.transform, _white, dark);
            _dimB = Img("DimB", _scan.transform, _white, dark);
            var catcher = Img("Catcher", _scan.transform, _white, new Color(0, 0, 0, 0)); catcher.raycastTarget = true;   // no firing while scanning
            Stretch(catcher.rectTransform);

            for (int i = 0; i < 8; i++)
            {
                _corners[i] = Img("Corner" + i, _scan.transform, _white, Color.white);
                _corners[i].raycastTarget = false;
            }

            _scanTitle = Txt("Title", _scan.transform, "SCANNING", 44, TextAnchor.MiddleCenter, FontStyle.Bold);
            _scanTitle.horizontalOverflow = HorizontalWrapMode.Wrap;

            for (int i = 0; i < 4; i++)
            {
                _stepBg[i] = Img("Step" + i, _scan.transform, _white, Color.grey);
                _stepBg[i].raycastTarget = false;
                IconFactory.Round(_stepBg[i], 0.8f);
                _stepTx[i] = Txt("T", _stepBg[i].transform, (i + 1) + " " + ScanSides[i], 26, TextAnchor.MiddleCenter, FontStyle.Bold);
                Stretch(_stepTx[i].rectTransform);
            }

            _scanBar = Img("BarBg", _scan.transform, _white, new Color(0, 0, 0, 0.7f)); _scanBar.raycastTarget = false;
            IconFactory.Round(_scanBar, 0.4f);
            _scanFill = Img("Fill", _scanBar.transform, _white, Color.green); _scanFill.raycastTarget = false;
            _scanFill.type = Image.Type.Filled; _scanFill.fillMethod = Image.FillMethod.Horizontal;
            Stretch(_scanFill.rectTransform);
            _scanHint = Txt("Hint", _scan.transform, "", 34, TextAnchor.MiddleCenter, FontStyle.Bold);
            _scanHint.horizontalOverflow = HorizontalWrapMode.Wrap;

            var cancel = Button(_scan.transform, "CANCEL", new Vector2(1, 1), new Vector2(-40, -30), new Vector2(220, 76), new Color(0.5f, 0.2f, 0.2f, 0.95f), 30, () => ScanCancelled?.Invoke());
            _scanCancel = cancel.GetComponent<RectTransform>();
            _scanCancel.pivot = new Vector2(1, 1);

            LayoutScan(false);
        }

        /// <summary>Places the scan window for a landscape or a portrait screen (scanning is done with the phone upright).</summary>
        void LayoutScan(bool portrait)
        {
            _scanPortrait = portrait;
            Vector2 frame = portrait ? new Vector2(640, 1180) : new Vector2(520, 900);
            Vector2 fc = portrait ? new Vector2(0, -20) : Vector2.zero;   // frame centre
            float hx = frame.x / 2, hy = frame.y / 2;

            // darken everything around the frame
            SetRect(_dimL.rectTransform, new Vector2(0, 0), new Vector2(0.5f, 1), Vector2.zero, new Vector2(fc.x - hx, 0));
            SetRect(_dimR.rectTransform, new Vector2(0.5f, 0), new Vector2(1, 1), new Vector2(fc.x + hx, 0), Vector2.zero);
            SetRect(_dimT.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 1), new Vector2(fc.x - hx, fc.y + hy), new Vector2(fc.x + hx, 0));
            SetRect(_dimB.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0.5f), new Vector2(fc.x - hx, 0), new Vector2(fc.x + hx, fc.y - hy));

            // corner brackets
            var c = Mid;
            float L = 70, W = 8;
            Vector2[] pos = { new Vector2(-hx, hy), new Vector2(hx, hy), new Vector2(-hx, -hy), new Vector2(hx, -hy) };
            for (int i = 0; i < 4; i++)
            {
                float sx = pos[i].x < 0 ? 1 : -1, sy = pos[i].y < 0 ? 1 : -1;
                Place(_corners[i * 2].rectTransform, c, c, new Vector2(sx > 0 ? 0 : 1, 0.5f), fc + pos[i] + new Vector2(0, sy * W / 2), new Vector2(L, W));
                Place(_corners[i * 2 + 1].rectTransform, c, c, new Vector2(0.5f, sy > 0 ? 0 : 1), fc + pos[i] + new Vector2(sx * W / 2, 0), new Vector2(W, L));
            }

            if (portrait)
            {
                Place(_scanTitle.rectTransform, Top, Top, Mid, new Vector2(-60, -64), new Vector2(700, 60));
                for (int i = 0; i < 4; i++)
                    Place(_stepBg[i].rectTransform, Top, Top, Mid, new Vector2(-246 + i * 164, -150), new Vector2(154, 64));
                Place(_scanBar.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 220), new Vector2(560, 26));
                Place(_scanHint.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 80), new Vector2(900, 120));
                _scanCancel.anchoredPosition = new Vector2(-24, -24);
                _scanCancel.sizeDelta = new Vector2(180, 70);
            }
            else
            {
                Place(_scanTitle.rectTransform, Top, Top, Mid, new Vector2(0, -50), new Vector2(1200, 60));
                for (int i = 0; i < 4; i++)
                    Place(_stepBg[i].rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(60, 150 - i * 92), new Vector2(300, 78));
                Place(_scanBar.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 108), new Vector2(620, 26));
                Place(_scanHint.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 30), new Vector2(1500, 60));
                _scanCancel.anchoredPosition = new Vector2(-40, -30);
                _scanCancel.sizeDelta = new Vector2(220, 76);
            }
        }

        static void SetRect(RectTransform rt, Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
        {
            rt.anchorMin = aMin; rt.anchorMax = aMax; rt.offsetMin = offMin; rt.offsetMax = offMax;
        }

        Rect _lastSafe;
        Vector2Int _lastScreen;

        /// <summary>Keeps the screens inside the visible area, also after the screen turns (scanning is done upright).</summary>
        void FitSafeArea()
        {
            Rect sa = Screen.safeArea;
            if (sa == _lastSafe && Screen.width == _lastScreen.x && Screen.height == _lastScreen.y) return;
            _lastSafe = sa;
            _lastScreen = new Vector2Int(Screen.width, Screen.height);
            _root.anchorMin = new Vector2(sa.xMin / Screen.width, sa.yMin / Screen.height);
            _root.anchorMax = new Vector2(sa.xMax / Screen.width, sa.yMax / Screen.height);
            _root.offsetMin = _root.offsetMax = Vector2.zero;
        }

        void Update() { if (_root != null) FitSafeArea(); UpdateDesign(); }

        // ---------------------------------------------------------------- helpers

        static readonly Vector2 Top = new Vector2(0.5f, 1f), Mid = new Vector2(0.5f, 0.5f);

        GameObject MakeScreen(string name, Color bg)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(_root, false);
            Stretch(go.GetComponent<RectTransform>());
            var back = Img("Bg", transform, _white, bg);   // full screen, behind the safe area content
            back.transform.SetParent(go.transform, false);
            back.raycastTarget = true;
            back.rectTransform.anchorMin = Vector2.zero; back.rectTransform.anchorMax = Vector2.one;
            back.rectTransform.offsetMin = new Vector2(-400, -400); back.rectTransform.offsetMax = new Vector2(400, 400);
            back.transform.SetAsFirstSibling();
            return go;
        }

        InputField Field(Transform parent, string placeholder, int limit, bool code, Vector2 pos, Vector2 size)
        {
            var bg = Img("Field_" + placeholder, parent, _white, new Color(0.13f, 0.14f, 0.19f, 1f));
            IconFactory.Round(bg);
            Place(bg.rectTransform, Top, Top, Mid, pos, size);
            var text = Txt("Text", bg.transform, "", 40, TextAnchor.MiddleCenter, FontStyle.Bold);
            text.supportRichText = false;
            Stretch(text.rectTransform);
            var ph = Txt("Placeholder", bg.transform, placeholder, 34, TextAnchor.MiddleCenter, FontStyle.Italic);
            ph.color = new Color(1, 1, 1, 0.35f);
            Stretch(ph.rectTransform);
            var f = bg.gameObject.AddComponent<InputField>();
            f.textComponent = text;
            f.placeholder = ph;
            f.characterLimit = limit;
            f.lineType = InputField.LineType.SingleLine;
            if (code)
            {
                f.contentType = InputField.ContentType.Alphanumeric;
                f.onValidateInput += (s, i, ch) => char.IsLetterOrDigit(ch) ? char.ToUpperInvariant(ch) : '\0';
            }
            return f;
        }

        GameObject Button(Transform parent, string label, Vector2 anchor, Vector2 pos, Vector2 size, Color color, int fontSize, Action onDown)
        {
            var img = Img("Btn_" + label, parent, _white, color);
            IconFactory.Round(img, size.y < 70f ? 0.7f : 1f);
            Place(img.rectTransform, anchor, anchor, Mid, pos, size);
            var hold = img.gameObject.AddComponent<HoldButton>();
            hold.Down += () => Clicked?.Invoke();
            hold.Down += onDown;
            var txt = Txt("Label", img.transform, label, fontSize, TextAnchor.MiddleCenter, FontStyle.Bold);
            txt.supportRichText = true;
            Stretch(txt.rectTransform);
            return img.gameObject;
        }

        Image Img(string name, Transform parent, Sprite sprite, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.sprite = sprite;
            img.color = color;
            return img;
        }

        Text Txt(string name, Transform parent, string text, int size, TextAnchor align, FontStyle style)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = _font;
            t.text = text;
            t.fontSize = size;
            t.fontStyle = style;
            t.alignment = align;
            t.color = Color.white;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = new Color(0, 0, 0, 0.9f);
            outline.effectDistance = new Vector2(1.5f, -1.5f);
            return t;
        }

        static void Place(RectTransform rt, Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            rt.anchorMin = aMin; rt.anchorMax = aMax; rt.pivot = pivot; rt.anchoredPosition = pos; rt.sizeDelta = size;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }

        static Sprite MakeSprite(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
            var px = new Color32[size * size];
            float r = size / 2f;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float a = size <= 4 ? 1f : Mathf.Clamp01(r - Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r)));
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }
    }
}
