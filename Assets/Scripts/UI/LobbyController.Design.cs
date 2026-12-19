using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using RWS.Combat;

namespace RWS.UI
{
    /// <summary>
    /// The screens from the Figma file, in Figma pixels (the design canvas is 852 x 393):
    ///   01 Splash          02 Dashboard          03 Loadout (armory)          09-11 Room lobby          07-08 "Unable to join" dialog
    /// </summary>
    public partial class LobbyController
    {
        public const string AppName = "REALSTRIKE";
        const int LobbyRowMax = 5;
        const string BackdropName = "splash_backdrop";

        // ---- the design canvas
        GameObject _designGo;
        RectTransform _dRoot;
        CanvasScaler _dScaler;
        readonly List<RectTransform> _safeRects = new List<RectTransform>();
        Rect _dLastSafe;
        Vector2Int _dLastScreen;

        GameObject _splash, _dash, _loadoutScr, _lobbyScr, _notice;
        enum Where { None, Splash, Dash, Loadout, Lobby }
        Where _where;
        bool _loadoutFromRoom;
        Action _noticeThen;

        // dashboard
        InputField _nameInput, _codeInput;
        GameObject _myScanRow;
        Text _myScanText;

        // toast
        Text _toast;
        Image _toastBg;
        float _toastUntil;

        // ---------------------------------------------------------------- public screens

        public void ShowSplash() { HideAll(); _splash.SetActive(true); _where = Where.Splash; }

        /// <summary>The dashboard. A message (an error, "room closed"...) opens the dialog on top of it.</summary>
        public void ShowHome(string message = null)
        {
            HideAll();
            _dash.SetActive(true);
            _where = Where.Dash;
            HomeShown?.Invoke();
            if (!string.IsNullOrEmpty(message)) ShowNotice("HEADS UP", NoticeTitle(message), message);
        }

        public void ShowBusy(string text)
        {
            HideAll();
            _busy.SetActive(true);
            _busyText.text = text;
        }

        /// <summary>Hides every lobby screen (the match is on). The scan window can still be opened.</summary>
        public void HideScreens() { HideAll(); }

        void HideAll()
        {
            _splash.SetActive(false); _dash.SetActive(false); _loadoutScr.SetActive(false); _lobbyScr.SetActive(false); _notice.SetActive(false);
            _busy.SetActive(false);
            _where = Where.None;
            _loadoutFromRoom = false;
        }

        /// <summary>A dialog like the Figma "Unable to join" screen. label = small amber line above the title.</summary>
        public void ShowNotice(string label, string title, string body, string button = "Back to dashboard", Action then = null)
        {
            _noticeThen = then;
            _noticeLabel.text = label;
            _noticeTitle.text = title;
            _noticeBody.rectTransform.sizeDelta = new Vector2(354, 0);
            _noticeBody.text = body;
            float bh = Mathf.Max(18f, _noticeBody.preferredHeight);
            _noticeBody.rectTransform.sizeDelta = new Vector2(354, bh);
            Ds.SetLabel(_noticeBtn, button);
            _noticeBox.rectTransform.sizeDelta = new Vector2(394, 18 + 20 + 11 + 36 + 11 + bh + 11 + 38 + 18);
            LayoutNotice(bh);
            _notice.SetActive(true);
        }

        static string NoticeTitle(string m)
        {
            string l = m.ToLowerInvariant();
            if (l.Contains("full")) return "Room full";
            if (l.Contains("no room") || l.Contains("could not reach")) return "Room not found";
            if (l.Contains("removed") || l.Contains("kicked")) return "Removed from room";
            if (l.Contains("closed")) return "Room closed";
            if (l.Contains("lost")) return "Connection lost";
            if (l.Contains("team")) return "Team mode";
            return "Something went wrong";
        }

        /// <summary>A short message at the top of the screen (for example "Room code copied").</summary>
        public void Toast(string text)
        {
            _toast.text = text;
            _toastBg.gameObject.SetActive(true);
            _toastUntil = Time.unscaledTime + 1.6f;
        }

        /// <summary>The room lobby (screens 09-11): the room code, the players, my scan / ready state and the footer actions.</summary>
        public void ShowRoom(string code, IReadOnlyList<LobbyRow> rows, bool isAdmin, bool canStart, bool iAmReady,
                             string requirement, bool requirementOk)
        {
            _busy.SetActive(false);
            _roomCodeText.text = code;
            _playersCount.text = rows.Count.ToString("00") + " / " + LobbyRowMax.ToString("00") + " PLAYERS";

            for (int i = 0; i < LobbyRowMax; i++)
            {
                var w = _rows[i];
                bool on = i < rows.Count;
                w.Root.gameObject.SetActive(on);
                if (!on) continue;
                var r = rows[i];
                w.Id = r.Id;
                Ds.Paint(w.Root, r.IsMe ? Ds.RowMe : Ds.Row, r.IsMe ? Ds.RowMeLine : Ds.RowLine);
                w.Index.text = (i + 1).ToString("00");
                w.Name.text = r.Label + (r.IsMe ? " (you)" : "");
                w.Host.gameObject.SetActive(r.IsAdmin);

                // scan column
                bool showScanned = r.Scanned && !r.IsMe;
                w.ScannedGroup.SetActive(showScanned);
                w.ScanBtn.gameObject.SetActive(!r.IsMe && !r.Scanned);
                w.RescanMe.gameObject.SetActive(r.IsMe && r.Scanned);
                w.NotScanned.gameObject.SetActive(r.IsMe && !r.Scanned);
                w.RescanOther.gameObject.SetActive(showScanned);

                // ready column
                w.ReadyDot.color = r.Ready ? Ds.Lime : Ds.Muted;
                w.ReadyDot.sprite = r.Ready ? Ds.Circle() : _ringSprite;
                w.ReadyText.text = r.Ready ? "Ready" : "Not ready";
                w.ReadyText.color = r.Ready ? Ds.Lime : Ds.Muted;

                w.Kick.gameObject.SetActive(r.CanKick);
            }

            // footer
            _requirementText.text = requirement;
            _requirementText.color = requirementOk ? Ds.Lime : Ds.Muted;
            _requirementIcon.sprite = Ds.Icon(requirementOk ? "check_big" : "clock_gray");
            Ds.SetLabel(_readyBtn, iAmReady ? "Mark not ready" : "Mark ready");
            _myReadyNow = iAmReady;

            _isAdminNow = isAdmin; _canStartNow = canStart;
            _playBtn.gameObject.SetActive(isAdmin);
            _guestBtn.gameObject.SetActive(!isAdmin);
            Ds.BR(_readyBtn.rectTransform, 26 + 8 + (isAdmin ? 108 : 143), 12, 122, 38);   // right next to the button that is shown
            Ds.SetLook(_playBtn, canStart ? Ds.Look.Lime : Ds.Look.Disabled);
            SetIcon(_playBtn, canStart ? "play_dark" : "play_gray");

            // the loadout card
            var a = WeaponRegistry.Get(_loadA); var b = WeaponRegistry.Get(_loadB);
            _slotAName.text = a.displayName; _slotBName.text = b.displayName;

            if (!(_where == Where.Loadout && _loadoutFromRoom)) { HideAllExceptNotice(); _lobbyScr.SetActive(true); _where = Where.Lobby; }
        }

        void HideAllExceptNotice()
        {
            bool notice = _notice.activeSelf;
            HideAll();
            _notice.SetActive(notice);
        }

        static void SetIcon(Image button, string name)
        {
            foreach (var img in button.GetComponentsInChildren<Image>(true))
                if (img.gameObject.name == "Icon") img.sprite = Ds.Icon(name);
        }

        /// <summary>For the dashboard: how old my saved scan is (null hides the line).</summary>
        public void SetMyScan(string status)
        {
            if (_myScanRow == null) return;
            _myScanRow.SetActive(!string.IsNullOrEmpty(status));
            if (_myScanText != null) _myScanText.text = status ?? "";
        }

        // ---------------------------------------------------------------- build all

        Image _noticeBox, _noticeBtn;
        Text _noticeLabel, _noticeTitle, _noticeBody;
        Image _noticeClock;
        Sprite _ringSprite;

        void BuildDesignScreens()
        {
            _ringSprite = MakeRing();

            _designGo = new GameObject("RWS_LobbyDesign");
            var canvas = _designGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 200;   // above the match HUD (100), below the scan window (210)
            _dScaler = _designGo.AddComponent<CanvasScaler>();
            _dScaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            _dScaler.referenceResolution = new Vector2(852, 393);
            _dScaler.matchWidthOrHeight = 1f;
            _designGo.AddComponent<GraphicRaycaster>();
            _dRoot = _designGo.GetComponent<RectTransform>();
            UpdateScalerMatch();

            _splash = NewScreen("01 Splash"); BuildSplash(_splash.transform);
            _dash = NewScreen("02 Dashboard"); BuildDashboard(_dash.transform);
            _loadoutScr = NewScreen("03 Loadout"); BuildLoadout(_loadoutScr.transform);
            _lobbyScr = NewScreen("09 Room lobby"); BuildLobby(_lobbyScr.transform);
            BuildToast();
            BuildNotice();
            HideAll();
        }

        GameObject NewScreen(string name)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(_dRoot, false);
            Ds.Fill(go.GetComponent<RectTransform>());
            var bg = go.GetComponent<Image>();
            bg.color = Ds.Bg;
            bg.raycastTarget = true;   // nothing behind a lobby screen can be touched
            return go;
        }

        /// <summary>A rectangle inside the phone's safe area (notch, rounded corners): screen content goes here.</summary>
        RectTransform SafeContent(Transform screen)
        {
            var go = new GameObject("Safe", typeof(RectTransform));
            go.transform.SetParent(screen, false);
            var rt = go.GetComponent<RectTransform>();
            Ds.Fill(rt);
            _safeRects.Add(rt);
            FitSafe(rt);
            return rt;
        }

        /// <summary>For the editor preview only: pretend the phone has a notch (fraction of the screen width, left and right).</summary>
        public static Vector2? PreviewSideInsets;

        /// <summary>
        /// The phone's safe area, SIDEWAYS ONLY (notch, rounded corners). The vertical inset (the iPhone's home-indicator strip) is
        /// ignored on purpose: the screens are laid out for the full height, and moving the bottom buttons up by the strip pushed
        /// them over the cards above.
        /// </summary>
        void FitSafe(RectTransform rt)
        {
            Rect sa = Screen.safeArea;
            float l = sa.xMin / Screen.width, r = sa.xMax / Screen.width;
            if (PreviewSideInsets.HasValue) { l = PreviewSideInsets.Value.x; r = 1f - PreviewSideInsets.Value.y; }
            rt.anchorMin = new Vector2(l, 0f);
            rt.anchorMax = new Vector2(r, 1f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        void UpdateScalerMatch()
        {
            // the design is 852 wide: on a narrower phone match the width so nothing is cut off, otherwise match the height
            float aspect = Screen.width / (float)Mathf.Max(1, Screen.height);
            _dScaler.matchWidthOrHeight = aspect < 852f / 393f ? 0f : 1f;
        }

        void UpdateDesign()
        {
            if (_dScaler == null) return;
            if (Screen.safeArea != _dLastSafe || Screen.width != _dLastScreen.x || Screen.height != _dLastScreen.y)
            {
                _dLastSafe = Screen.safeArea; _dLastScreen = new Vector2Int(Screen.width, Screen.height);
                UpdateScalerMatch();
                foreach (var r in _safeRects) FitSafe(r);
            }
            if (_toastBg != null && _toastBg.gameObject.activeSelf && Time.unscaledTime > _toastUntil) _toastBg.gameObject.SetActive(false);
        }

        void OnDestroy() { if (_designGo != null) Destroy(_designGo); }

        Sprite MakeRing()
        {
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f));
                    float a = Mathf.Clamp01(n / 2f - d) * Mathf.Clamp01(d - (n / 2f - 8f));   // a ring about 8/64 thick
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            tex.SetPixels32(px); tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
        }

        // ---------------------------------------------------------------- shared pieces

        /// <summary>The top bar of the dashboard and the loadout screen: brand, the two tabs, "LOCAL MULTIPLAYER".</summary>
        void BuildNav(Transform screen, RectTransform safe, bool dashboardActive, out RectTransform tabsArea)
        {
            var bar = Ds.NewImage(screen, "Nav");
            bar.color = Ds.Nav;
            Ds.TopBand(bar.rectTransform, 0, 0, 0, 56);
            bar.transform.SetAsFirstSibling();   // behind the brand, tabs and labels

            var icon = Ds.Pic(safe, "Brand icon", Ds.Icon("focus_nav"), 20, 20);
            Ds.TL(icon.rectTransform, 26, 18, 20, 20);
            var brand = Ds.Label(safe, "Brand", "REALSTRIKE", Ds.Grotesk, 17, Ds.Ink);
            Ds.TL(brand.rectTransform, 54, 15, 200, 26);
            var tag = Ds.Label(safe, "Tag", "LOCAL MULTIPLAYER", Ds.Mono, 10, Ds.Muted, TextAnchor.MiddleRight);
            Ds.TR(tag.rectTransform, 26, 21, 200, 14);

            var area = new GameObject("Tabs", typeof(RectTransform));
            area.transform.SetParent(safe, false);
            tabsArea = area.GetComponent<RectTransform>();
            Ds.At(tabsArea, new Vector2(0.5f, 1), new Vector2(0.5f, 1), 0, -12, 190, 32);
            MakeTab(tabsArea, "Dashboard", 0, 96, dashboardActive, () => { if (_where != Where.Dash) ShowDashboardOnly(); });
            MakeTab(tabsArea, "Loadout", 102, 82, !dashboardActive, () => { if (_where != Where.Loadout) OpenLoadout(null); });
        }

        void MakeTab(RectTransform area, string label, float x, float w, bool active, Action onDown)
        {
            Image tab;
            if (active)
            {
                tab = Ds.Box(area, label + " tab", Ds.TabOn, Ds.TabOnLine, 5);
            }
            else
            {
                tab = Ds.NewImage(area, label + " tab");
                Ds.Round(tab, 5);
                tab.color = new Color(1, 1, 1, 0.001f);   // invisible but touchable
            }
            tab.raycastTarget = true;
            Ds.TL(tab.rectTransform, x, 0, w, 32);
            var t = Ds.Label(tab.transform, "Label", label, Ds.InterBold, 12, active ? Ds.Lime : Ds.Muted, TextAnchor.MiddleCenter);
            Ds.Fill(t.rectTransform);
            var hold = tab.gameObject.AddComponent<HoldButton>();
            hold.PressScale = 0.97f;
            hold.Down += () => { Clicked?.Invoke(); onDown?.Invoke(); };
        }

        Text Mono(Transform p, string text, Color c, TextAnchor a = TextAnchor.MiddleLeft) => Ds.Label(p, "Mono", text, Ds.Mono, 10, c, a);

        void ShowDashboardOnly()
        {
            HideAllExceptNotice();
            _dash.SetActive(true);
            _where = Where.Dash;
            HomeShown?.Invoke();
        }

        // ---------------------------------------------------------------- 01 splash

        void BuildSplash(Transform s)
        {
            // the cinematic arena picture, covering the screen
            var maskGo = new GameObject("Backdrop", typeof(RectTransform), typeof(RectMask2D));
            maskGo.transform.SetParent(s, false);
            Ds.Fill(maskGo.GetComponent<RectTransform>());
            var photo = Ds.NewImage(maskGo.transform, "Arena");
            photo.sprite = Ds.Photo(BackdropName);
            photo.color = Color.white;
            var fit = photo.gameObject.AddComponent<AspectRatioFitter>();
            fit.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
            fit.aspectRatio = photo.sprite != null ? photo.sprite.rect.width / photo.sprite.rect.height : 852f / 393f;

            // the left-to-right scrim that keeps the title readable
            var scrim = Ds.NewImage(s, "Title contrast scrim");
            scrim.sprite = MakeScrim();
            scrim.color = Color.white;
            Ds.Fill(scrim.rectTransform);

            var safe = SafeContent(s);
            var idx = Ds.Label(safe, "Index", "<color=#cafb58>P/X</color>   /   LOCAL MULTIPLAYER", Ds.Mono, 10, Ds.Muted);
            Ds.TL(idx.rectTransform, 34, 25, 400, 14);

            var iconBox = Ds.Box(safe, "Game icon", Ds.Lime, null, 12);
            Ds.TL(iconBox.rectTransform, 34, 72, 52, 52);
            var ic = Ds.Pic(iconBox.transform, "Icon", Ds.Icon("focus_splash"), 31, 31);
            Ds.Center(ic.rectTransform, 0, 0, 31, 31);

            var title = Ds.Label(safe, "Title", "REAL<color=#7d0f11>STRIKE</color>", Ds.Grotesk, 68, Ds.Ink, TextAnchor.MiddleLeft, -0.05f);
            Ds.TL(title.rectTransform, 30, 128, 600, 90);
            var tagline = Ds.Label(safe, "Tagline", "The room is your arena.", Ds.Inter, 16, Ds.Muted);
            Ds.TL(tagline.rectTransform, 34, 228, 400, 22);
            var enter = Ds.Button(safe, "Enter game", "Enter game", Ds.Icon("arrow_dark"), Ds.Look.Lime, 132, 40,
                () => { Clicked?.Invoke(); ShowHome(); }, 12, true, 6);
            Ds.TL(enter.rectTransform, 34, 257, 132, 40);

            var foot = Ds.Label(safe, "Footer", "<color=#cafb58>01</color>   /   CAMERA-BASED ARENA GAME", Ds.Mono, 10, Ds.Muted);
            Ds.TL(foot.rectTransform, 34, 355, 400, 14);
        }

        Sprite MakeScrim()
        {
            // CSS gradient from the file: #090f0d (100%) -> #0a110e (82%) at 59.6% -> #0d140f (6%) at 106%
            const int n = 256;
            var tex = new Texture2D(n, 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            Color c0 = Ds.H("090f0d"), c1 = Ds.H("0a110e"), c2 = Ds.H("0d140f");
            for (int i = 0; i < n; i++)
            {
                float u = i / (float)(n - 1);
                Color c;
                if (u <= 0.59574f) { float k = u / 0.59574f; c = Color.Lerp(new Color(c0.r, c0.g, c0.b, 1f), new Color(c1.r, c1.g, c1.b, 0.82f), k); }
                else { float k = (u - 0.59574f) / (1.0638f - 0.59574f); c = Color.Lerp(new Color(c1.r, c1.g, c1.b, 0.82f), new Color(c2.r, c2.g, c2.b, 0.06f), k); }
                tex.SetPixel(i, 0, c);
            }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, 1), new Vector2(0.5f, 0.5f), 100f);
        }

        // ---------------------------------------------------------------- 02 dashboard

        void BuildDashboard(Transform s)
        {
            var safe = SafeContent(s);
            BuildNav(s, safe, true, out _);

            var eyebrow = Mono(safe, "01 / MATCH SETUP", Ds.Lime);
            Ds.TL(eyebrow.rectTransform, 26, 72, 300, 14);
            var title = Ds.Label(safe, "Heading", "Find your match", Ds.Grotesk, 32, Ds.Ink);
            Ds.TL(title.rectTransform, 26, 84, 500, 42);
            var meta = Mono(safe, "PRIVATE ROOMS  /  2–" + LobbyRowMax + " PLAYERS", Ds.Muted, TextAnchor.MiddleRight);
            Ds.TR(meta.rectTransform, 26, 93, 300, 14);

            // ---- Player setup
            var setup = Ds.Box(safe, "Player setup", Ds.Card, Ds.Line, 9);
            Ds.TL(setup.rectTransform, 26, 141, 385, 224);
            var su = setup.transform;
            var uIcon = Ds.Pic(su, "User", Ds.Icon("user"), 16, 16); Ds.TL(uIcon.rectTransform, 14, 13, 16, 16);
            var sTitle = Ds.Label(su, "Title", "Player setup", Ds.InterBold, 15, Ds.Ink); Ds.TL(sTitle.rectTransform, 37, 11, 250, 20);

            var nameLbl = Mono(su, "PLAYER NAME", Ds.Muted); Ds.TL(nameLbl.rectTransform, 14, 42, 200, 14);
            _nameInput = MakeInput(su, "Enter a player name", 12, false, Ds.Inter, 12);
            Ds.TL(_nameInput.GetComponent<RectTransform>(), 14, 60, 357, 34);
            _nameInput.text = PlayerPrefs.GetString(NamePref, "");

            var modeLbl = Mono(su, "GAME MODE", Ds.Muted); Ds.TL(modeLbl.rectTransform, 14, 104, 200, 14);
            ModeChoice(su, 14, "Free for all", "Every player for themselves", Ds.Icon("user_lime"), true, null);
            ModeChoice(su, 196, "Team", "Play in two squads", Ds.Icon("team"), false,
                () => ShowNotice("COMING SOON", "Team mode", "Teams are not available yet. Free for all for now.", "OK"));

            // my saved scan (kept from earlier matches for 12 hours) with a button to forget it
            _myScanRow = new GameObject("My scan", typeof(RectTransform));
            _myScanRow.transform.SetParent(su, false);
            Ds.TL(_myScanRow.GetComponent<RectTransform>(), 14, 192, 357, 22);
            _myScanText = Ds.Label(_myScanRow.transform, "Text", "", Ds.Inter, 10, Ds.Lime);
            Ds.At(_myScanText.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), 0, 0, 250, 20);
            var clear = Ds.Button(_myScanRow.transform, "Clear scan", "Changed clothes?", null, Ds.Look.Danger, 104, 22,
                () => { Clicked?.Invoke(); ClearScanPressed?.Invoke(); }, 10, false, 5);
            Ds.At(clear.rectTransform, new Vector2(1, 0.5f), new Vector2(1, 0.5f), 0, 0, 104, 22);
            _myScanRow.SetActive(false);

            // ---- Room access
            var access = Ds.Box(safe, "Room access", Ds.Card, Ds.Line, 9);
            Ds.TopBand(access.rectTransform, 423, 141, 26, 224);
            var ac = access.transform;
            var fIcon = Ds.Pic(ac, "Focus", Ds.Icon("focus_room"), 16, 16); Ds.TL(fIcon.rectTransform, 14, 13, 16, 16);
            var aTitle = Ds.Label(ac, "Title", "Room access", Ds.InterBold, 15, Ds.Ink); Ds.TL(aTitle.rectTransform, 37, 11, 250, 20);

            var create = Ds.Button(ac, "Create room", "Create room", Ds.Icon("plus"), Ds.Look.Lime, 100, 38,
                () => { Clicked?.Invoke(); SaveName(); CreatePressed?.Invoke(CleanName()); }, 12, true, 6);
            Ds.TopBand(create.rectTransform, 14, 42, 14, 38);
            var host = Ds.Label(ac, "Hint", "Host a private room and share your code.", Ds.Inter, 11, Ds.Muted);
            Ds.TL(host.rectTransform, 14, 87, 360, 16);
            var div = Ds.NewImage(ac, "Divider"); div.color = Ds.Line; Ds.TopBand(div.rectTransform, 14, 109, 14, 1);
            var joinLbl = Mono(ac, "JOIN WITH A ROOM CODE", Ds.Muted); Ds.TL(joinLbl.rectTransform, 14, 119, 300, 14);

            _codeInput = MakeInput(ac, "Enter room code", 4, true, Ds.Mono, 12);
            Ds.TopBand(_codeInput.GetComponent<RectTransform>(), 14, 138, 14 + 112 + 8, 38);
            var join = Ds.Button(ac, "Join room", "Join room", Ds.Icon("arrow_light"), Ds.Look.Quiet, 112, 38, () =>
            {
                Clicked?.Invoke();
                string code = (_codeInput.text ?? "").Trim().ToUpperInvariant();
                if (code.Length != 4) { ShowNotice("CHECK THE CODE", "Room code", "A room code has 4 letters or digits. Ask the host to read it out.", "OK"); return; }
                SaveName();
                JoinPressed?.Invoke(CleanName(), code);
            }, 12, true, 6);
            Ds.TR(join.rectTransform, 14, 138, 112, 38);

            // safety note (also matters for the store reviewers)
            var safety = Ds.Label(safe, "Safety", "Play only with people who agreed to play. Never aim at strangers, police or security staff, and stay away from roads and crowds.",
                Ds.Inter, 9, new Color(Ds.Muted.r, Ds.Muted.g, Ds.Muted.b, 0.75f), TextAnchor.MiddleCenter);
            Ds.At(safety.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), 0, 7, 800, 14);
        }

        void ModeChoice(Transform parent, float x, string title, string sub, Sprite icon, bool selected, Action onDown)
        {
            var box = Ds.Box(parent, title, selected ? Ds.ChoiceOn : Ds.Bg, selected ? Ds.ChoiceOnLine : Ds.Line, 5);
            box.raycastTarget = true;
            Ds.TL(box.rectTransform, x, 127, 174, 58);
            var ic = Ds.Pic(box.transform, "Icon", icon, 13, 13); Ds.TL(ic.rectTransform, 9, 9, 13, 13);
            var t = Ds.Label(box.transform, "Title", title, Ds.InterBold, 12, selected ? Ds.Lime : Ds.Ink); Ds.TL(t.rectTransform, 28, 8, 140, 16);
            var d = Ds.Label(box.transform, "Sub", sub, Ds.Inter, 10, Ds.Muted); Ds.TL(d.rectTransform, 9, 32, 160, 14);
            var hold = box.gameObject.AddComponent<HoldButton>();
            hold.PressScale = 0.98f;
            hold.Down += () => { Clicked?.Invoke(); onDown?.Invoke(); };
        }

        InputField MakeInput(Transform parent, string placeholder, int limit, bool code, Font font, int size)
        {
            var box = Ds.Box(parent, "Input " + placeholder, Ds.Bg, Ds.Line, 5);
            box.raycastTarget = true;
            var text = Ds.Label(box.transform, "Text", "", font, size, Ds.Ink);
            text.supportRichText = false;
            Ds.Fill(text.rectTransform, 10, 0, 10, 0);
            var ph = Ds.Label(box.transform, "Placeholder", placeholder, font, size, Ds.Muted);
            Ds.Fill(ph.rectTransform, 10, 0, 10, 0);
            var f = box.gameObject.AddComponent<InputField>();
            f.transition = Selectable.Transition.None;   // the border colour must not change when touched
            f.targetGraphic = box;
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

        void SaveName() { PlayerPrefs.SetString(NamePref, CleanName()); PlayerPrefs.Save(); }

        string CleanName()
        {
            var s = (_nameInput.text ?? "").Trim();
            var sb = new System.Text.StringBuilder();
            foreach (char ch in s) if (char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-' || ch == '_' || ch == '.') sb.Append(ch);
            return sb.Length > 12 ? sb.ToString(0, 12) : sb.ToString();
        }

        // ---------------------------------------------------------------- 03 loadout

        static readonly string[] CatNames = { "Handgun", "Assault rifle", "Shotgun", "Sniper" };
        static readonly string[] CatPhoto = { "gun_handgun", "gun_assault", "gun_shotgun", "gun_sniper" };
        static readonly int[][] CatWeapons = { new[] { 0, 1 }, new[] { 2, 3 }, new[] { 4 }, new[] { 5, 6 } };

        int _activeSlot;                       // 0 = primary, 1 = secondary
        int _cat;                              // category being shown
        readonly int[] _catWeapon = new int[4];
        Image _slotPrimary, _slotSecondary;
        readonly Image[] _catRow = new Image[4];
        readonly Text[] _catName = new Text[4], _catSub = new Text[4];
        readonly Image[] _catMark = new Image[4];
        readonly Text[] _catChevron = new Text[4];
        Image _gunPhoto, _equipBadge;
        Text _gunTitle, _gunTagline, _equipText;
        readonly Text[] _statValue = new Text[6];
        readonly Image[] _chip = new Image[2];
        GameObject _chipRow;
        GameObject _loadoutTabs;
        Image _backToRoom;

        static int CategoryOf(int weaponId)
        {
            for (int c = 0; c < CatWeapons.Length; c++) foreach (int w in CatWeapons[c]) if (w == weaponId) return c;
            return 0;
        }

        void BuildLoadout(Transform s)
        {
            var safe = SafeContent(s);
            BuildNav(s, safe, false, out var tabs);
            _loadoutTabs = tabs.gameObject;
            // opened from the room: a way back instead of the tabs
            _backToRoom = Ds.Button(safe, "Back to room", "Back to room", null, Ds.Look.Plain, 130, 32, () => { Clicked?.Invoke(); CloseLoadout(); }, 12, false, 5);
            Ds.At(_backToRoom.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), 0, -12, 130, 32);
            _backToRoom.gameObject.SetActive(false);

            var eyebrow = Mono(safe, "02 / ARMORY", Ds.Lime); Ds.TL(eyebrow.rectTransform, 26, 71, 240, 14);
            var title = Ds.Label(safe, "Heading", "Customize loadout", Ds.Grotesk, 23, Ds.Ink); Ds.TL(title.rectTransform, 26, 85, 280, 30);

            _slotPrimary = SlotToggle(safe, "Primary", 26, 0);
            _slotSecondary = SlotToggle(safe, "Secondary", 151, 1);

            var cats = Mono(safe, "WEAPON CATEGORIES", Ds.Muted); Ds.TL(cats.rectTransform, 26, 168, 240, 14);
            for (int i = 0; i < 4; i++) BuildCategoryRow(safe, i);

            // weapon showcase
            var show = Ds.Box(safe, "Weapon showcase", Ds.Card, Ds.Line, 8);
            Ds.TopBand(show.rectTransform, 284, 71, 26, 291);
            var sh = show.transform;

            var maskGo = new GameObject("Photo", typeof(RectTransform), typeof(RectMask2D));
            maskGo.transform.SetParent(sh, false);
            Ds.TopBand(maskGo.GetComponent<RectTransform>(), 1, 1, 1, 141);
            _gunPhoto = Ds.NewImage(maskGo.transform, "Gun");
            var fit = _gunPhoto.gameObject.AddComponent<AspectRatioFitter>();
            fit.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
            fit.aspectRatio = 1920f / 640f;

            // when a category has two weapons: two small chips on the photo to pick one
            _chipRow = new GameObject("Weapon chips", typeof(RectTransform));
            _chipRow.transform.SetParent(sh, false);
            Ds.TL(_chipRow.GetComponent<RectTransform>(), 12, 11, 170, 24);
            for (int c = 0; c < 2; c++)
            {
                int k = c;
                _chip[c] = Ds.Button(_chipRow.transform, "Chip" + c, "", null, Ds.Look.Plain, 76, 24, () => { Clicked?.Invoke(); PickChip(k); }, 11, false, 5);
                Ds.TL(_chip[c].rectTransform, c * 82, 0, 76, 24);
            }

            _gunTitle = Ds.Label(sh, "Title", "", Ds.Grotesk, 22, Ds.Ink); Ds.TL(_gunTitle.rectTransform, 12, 148, 330, 28);
            _gunTagline = Ds.Label(sh, "Tagline", "", Ds.Inter, 11, Ds.Muted); Ds.TL(_gunTagline.rectTransform, 12, 177, 330, 15);
            _equipBadge = Ds.Box(sh, "Equipped", Ds.PickOn, Ds.PickOnLine, 5);
            Ds.TR(_equipBadge.rectTransform, 12, 152, 140, 28);
            _equipText = Ds.Label(_equipBadge.transform, "Label", "Equipped · Primary", Ds.InterBold, 11, Ds.Lime, TextAnchor.MiddleCenter);
            Ds.Fill(_equipText.rectTransform);

            string[] names = { "DAMAGE", "FIRE RATE", "MAGAZINE", "RANGE", "RELOAD TIME", "SCOPE TYPE" };
            for (int i = 0; i < 6; i++)
            {
                int col = i % 3, row = i / 3;
                var tile = Ds.Box(sh, "Stat " + names[i], Ds.Tile, null, 4);
                tile.rectTransform.anchorMin = new Vector2(col / 3f, 1); tile.rectTransform.anchorMax = new Vector2((col + 1) / 3f, 1);
                tile.rectTransform.pivot = new Vector2(0.5f, 1);
                float left = col == 0 ? 12 : 3, right = col == 2 ? 12 : 3;
                tile.rectTransform.offsetMin = new Vector2(left, -(204 + row * 41 + 36));
                tile.rectTransform.offsetMax = new Vector2(-right, -(204 + row * 41));
                var l = Mono(tile.transform, names[i], Ds.Muted); Ds.TL(l.rectTransform, 8, 4, 140, 13);
                _statValue[i] = Ds.Label(tile.transform, "Value", "", Ds.InterBold, 12, Ds.Ink); Ds.TL(_statValue[i].rectTransform, 8, 17, 150, 16);
            }
        }

        Image SlotToggle(Transform parent, string label, float x, int slot)
        {
            var box = Ds.Box(parent, label, Ds.PickOff, Ds.Line, 5);
            box.raycastTarget = true;
            Ds.TL(box.rectTransform, x, 127, 119, 28);
            var t = Ds.Label(box.transform, "Label", label, Ds.InterBold, 11, Ds.Muted, TextAnchor.MiddleCenter);
            Ds.Fill(t.rectTransform);
            var hold = box.gameObject.AddComponent<HoldButton>();
            hold.PressScale = 0.97f;
            hold.Down += () => { Clicked?.Invoke(); _activeSlot = slot; _cat = CategoryOf(slot == 0 ? _loadA : _loadB); RefreshLoadout(); };
            return box;
        }

        void BuildCategoryRow(Transform safe, int i)
        {
            var row = Ds.Box(safe, "Category " + CatNames[i], Ds.Card, Ds.Line, 6);
            row.raycastTarget = true;
            Ds.TL(row.rectTransform, 26, 181 + i * 48, 244, 41);
            _catName[i] = Ds.Label(row.transform, "Name", CatNames[i], Ds.InterBold, 12, Ds.Ink); Ds.TL(_catName[i].rectTransform, 9, 5, 190, 16);
            _catSub[i] = Ds.Label(row.transform, "Weapon", "", Ds.Mono, 10, Ds.Muted); Ds.TL(_catSub[i].rectTransform, 9, 22, 200, 14);
            _catChevron[i] = Ds.Label(row.transform, "Chevron", "›", Ds.InterBold, 14, Ds.Muted, TextAnchor.MiddleRight);
            Ds.At(_catChevron[i].rectTransform, new Vector2(1, 0.5f), new Vector2(1, 0.5f), -10, 0, 20, 20);
            _catMark[i] = Ds.NewImage(row.transform, "Dot"); _catMark[i].sprite = Ds.Circle(); _catMark[i].color = Ds.Lime;
            Ds.At(_catMark[i].rectTransform, new Vector2(1, 0.5f), new Vector2(1, 0.5f), -13, 0, 8, 8);
            _catRow[i] = row;
            int c = i;
            var hold = row.gameObject.AddComponent<HoldButton>();
            hold.PressScale = 0.98f;
            hold.Down += () => { Clicked?.Invoke(); PickCategory(c); };
        }

        /// <summary>Tapping a category equips its weapon (the one chosen for that category) into the slot being edited.</summary>
        void PickCategory(int c)
        {
            _cat = c;
            PickWeapon(_catWeapon[c]);
        }

        void PickChip(int k)
        {
            var list = CatWeapons[_cat];
            if (k >= list.Length) return;
            _catWeapon[_cat] = list[k];
            PickWeapon(list[k]);
        }

        public void OpenLoadout(Action backToRoom)
        {
            bool fromRoom = backToRoom != null || _where == Where.Lobby;
            _activeSlot = 0;
            _cat = CategoryOf(_loadA);
            for (int c = 0; c < 4; c++)
            {
                _catWeapon[c] = CatWeapons[c][0];
                foreach (int w in CatWeapons[c]) if (w == _loadA || w == _loadB) _catWeapon[c] = w;
            }
            _loadoutFromRoom = fromRoom;
            bool notice = _notice.activeSelf;
            HideAll(); _loadoutFromRoom = fromRoom;
            _notice.SetActive(notice);
            _loadoutScr.SetActive(true);
            _where = Where.Loadout;
            _loadoutTabs.SetActive(!fromRoom);
            _backToRoom.gameObject.SetActive(fromRoom);
            RefreshLoadout();
        }

        /// <summary>Back from the loadout: to the room if that is where it was opened from, else to the dashboard.</summary>
        void CloseLoadout()
        {
            SaveLoadout();
            if (_loadoutFromRoom) { _loadoutFromRoom = false; _where = Where.None; _loadoutScr.SetActive(false); LoadoutClosedToRoom?.Invoke(); }
            else ShowDashboardOnly();
        }

        public event Action LoadoutClosedToRoom;

        /// <summary>Put a weapon in the slot being edited (swapping if it is already in the other one).</summary>
        void PickWeapon(int id)
        {
            if (_activeSlot == 0) { if (id == _loadB) _loadB = _loadA; _loadA = id; }
            else { if (id == _loadA) _loadA = _loadB; _loadB = id; }
            SaveLoadout();
            RefreshLoadout();
        }

        void SaveLoadout()
        {
            PlayerPrefs.SetInt(LoadA, _loadA);
            PlayerPrefs.SetInt(LoadB, _loadB);
            PlayerPrefs.Save();
        }

        void RefreshLoadout()
        {
            if (_slotPrimary == null) return;
            bool p = _activeSlot == 0;
            Ds.Paint(_slotPrimary, p ? Ds.PickOn : Ds.PickOff, p ? Ds.PickOnLine : Ds.Line);
            _slotPrimary.GetComponentInChildren<Text>().color = p ? Ds.Lime : Ds.Muted;
            Ds.Paint(_slotSecondary, !p ? Ds.PickOn : Ds.PickOff, !p ? Ds.PickOnLine : Ds.Line);
            _slotSecondary.GetComponentInChildren<Text>().color = !p ? Ds.Lime : Ds.Muted;

            int slotWeapon = p ? _loadA : _loadB;
            _catWeapon[CategoryOf(_loadA)] = _loadA;
            _catWeapon[CategoryOf(_loadB)] = _loadB;
            if (CategoryOf(slotWeapon) != _cat) _cat = CategoryOf(slotWeapon);

            for (int i = 0; i < 4; i++)
            {
                bool on = i == _cat;
                Ds.Paint(_catRow[i], on ? Ds.CategoryOn : Ds.Card, on ? Ds.PickOnLine : Ds.Line);
                _catName[i].color = on ? Ds.Lime : Ds.Ink;
                _catSub[i].text = WeaponRegistry.Get(_catWeapon[i]).displayName;
                _catMark[i].gameObject.SetActive(on);
                _catChevron[i].gameObject.SetActive(!on);
            }

            var w = WeaponRegistry.Get(_catWeapon[_cat]);
            _gunPhoto.sprite = Ds.Photo(CatPhoto[_cat]);
            _gunTitle.text = w.displayName;
            _gunTagline.text = w.tagline;
            bool inA = w.id == _loadA, inB = w.id == _loadB;
            _equipBadge.gameObject.SetActive(inA || inB);
            _equipText.text = "Equipped · " + (inA ? "Primary" : "Secondary");

            var list = CatWeapons[_cat];
            _chipRow.SetActive(list.Length > 1);
            for (int k = 0; k < 2; k++)
            {
                _chip[k].gameObject.SetActive(k < list.Length);
                if (k >= list.Length) continue;
                var cw = WeaponRegistry.Get(list[k]);
                bool sel = cw.id == w.id;
                var parts = cw.displayName.Split(' ');
                Ds.SetLabel(_chip[k], parts[parts.Length - 1]);
                Ds.SetLook(_chip[k], sel ? Ds.Look.Pick : Ds.Look.Plain);
            }

            _statValue[0].text = w.baseDamage.ToString("0");
            _statValue[1].text = Mathf.RoundToInt(60f / Mathf.Max(0.01f, w.fireInterval)) + " RPM";
            _statValue[2].text = w.magSize + " rounds";
            _statValue[3].text = w.maxRange.ToString("0") + " m";
            _statValue[4].text = w.reloadTime.ToString("0.#") + " s";
            _statValue[5].text = w.scopeAdjustable ? "1–" + w.scopeMax.ToString("0.#") + "× zoom" : w.scopeMax > 1.3f ? w.scopeMax.ToString("0.#") + "× scope" : "Iron sights";
        }

        // ---------------------------------------------------------------- 09-11 room lobby

        sealed class RowW
        {
            public string Id;
            public Image Root;
            public Text Index, Name, Host, ReadyText, NotScanned;
            public GameObject ScannedGroup;
            public Image ScanBtn, RescanMe, RescanOther, ReadyDot, Kick;
        }

        readonly RowW[] _rows = new RowW[LobbyRowMax];
        Text _roomCodeText, _playersCount, _requirementText, _slotAName, _slotBName;
        Image _requirementIcon, _readyBtn, _playBtn, _guestBtn;
        bool _myReadyNow, _isAdminNow, _canStartNow;

        void BuildLobby(Transform s)
        {
            var navBar = Ds.NewImage(s, "Lobby navigation");
            navBar.color = Ds.Nav;
            Ds.TopBand(navBar.rectTransform, 0, 0, 0, 62);
            var foot = Ds.NewImage(s, "Match actions");
            foot.color = Ds.Nav;
            foot.rectTransform.anchorMin = new Vector2(0, 0); foot.rectTransform.anchorMax = new Vector2(1, 0);
            foot.rectTransform.pivot = new Vector2(0.5f, 0); foot.rectTransform.offsetMin = Vector2.zero; foot.rectTransform.offsetMax = new Vector2(0, 61);

            var safe = SafeContent(s);

            // ---- title and room code
            var icon = Ds.Pic(safe, "Focus", Ds.Icon("focus_lobby"), 24, 24); Ds.TL(icon.rectTransform, 26, 19, 24, 24);
            var title = Ds.Label(safe, "Room lobby", "Room lobby", Ds.Grotesk, 23, Ds.Ink); Ds.TL(title.rectTransform, 62, 10, 300, 30);
            var sub = Mono(safe, "<b>REALSTRIKE</b>  /  FREE FOR ALL", Ds.Muted); Ds.TL(sub.rectTransform, 62, 39, 300, 14);

            var pill = Ds.Box(safe, "Room code", Ds.CodePill, Ds.CodePillLine, 6);
            pill.raycastTarget = true;
            Ds.TR(pill.rectTransform, 26, 12, 150, 38);
            var pl = pill.gameObject.AddComponent<HorizontalLayoutGroup>();
            pl.padding = new RectOffset(11, 11, 0, 0); pl.spacing = 12; pl.childAlignment = TextAnchor.MiddleCenter;
            pl.childControlWidth = pl.childControlHeight = true; pl.childForceExpandWidth = pl.childForceExpandHeight = false;
            var fitter = pill.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            Ds.Label(pill.transform, "Label", "ROOM CODE", Ds.Mono, 10, Ds.Muted, TextAnchor.MiddleCenter);
            _roomCodeText = Ds.Label(pill.transform, "Code", "----", Ds.Mono, 17, Ds.Lime, TextAnchor.MiddleCenter);
            var cp = Ds.Pic(pill.transform, "Copy", Ds.Icon("copy"), 14, 14);
            var cle = cp.gameObject.AddComponent<LayoutElement>(); cle.preferredWidth = 14; cle.preferredHeight = 14;
            var ph = pill.gameObject.AddComponent<HoldButton>();
            ph.PressScale = 0.97f;
            ph.Down += () => { Clicked?.Invoke(); CopyCodePressed?.Invoke(); };

            // ---- your loadout
            var card = Ds.Box(safe, "Your loadout", Ds.Card, Ds.Line, 7);
            Ds.TL(card.rectTransform, 26, 75, 221, 252);
            var cc = card.transform;
            var eb = Mono(cc, "MATCH EQUIPMENT", Ds.Lime); Ds.TL(eb.rectTransform, 12, 11, 200, 14);
            var ct = Ds.Label(cc, "Title", "Your loadout", Ds.Grotesk, 19, Ds.Ink); Ds.TL(ct.rectTransform, 12, 30, 200, 26);
            _slotAName = LoadoutSlotBox(cc, "PRIMARY", 65);
            _slotBName = LoadoutSlotBox(cc, "SECONDARY", 121);
            var edit = Ds.Button(cc, "Edit loadout", "Edit loadout", Ds.Icon("edit"), Ds.Look.Plain, 197, 34, () => { Clicked?.Invoke(); OpenLoadout(() => { }); }, 11, false, 5);
            Ds.TL(edit.rectTransform, 12, 177, 197, 34);

            // ---- players
            var roster = Ds.Box(safe, "Player roster", Ds.Card, Ds.Line, 7);
            Ds.TopBand(roster.rectTransform, 259, 75, 26, 252);
            var rt = roster.transform;
            var pt = Ds.Label(rt, "Players", "Players", Ds.Grotesk, 17, Ds.Ink); Ds.TL(pt.rectTransform, 11, 8, 200, 22);
            _playersCount = Mono(rt, "00 / 05 PLAYERS", Ds.Lime, TextAnchor.MiddleRight);
            Ds.At(_playersCount.rectTransform, new Vector2(1, 1), new Vector2(1, 1), -11, -13, 200, 14);

            // column headings (the columns are anchored to the right edge: action 56, ready 88, scan 94)
            Heading(rt, "PLAYER", 20, true, 0, 0);
            Heading(rt, "SCAN STATUS", 0, false, 176, 94);
            Heading(rt, "READY STATUS", 0, false, 82, 88);
            Heading(rt, "ACTION", 0, false, 20, 56, TextAnchor.MiddleRight);

            for (int i = 0; i < LobbyRowMax; i++) _rows[i] = BuildRow(rt, i);

            // ---- footer
            var leave = Ds.Button(safe, "Leave room", "Leave room", Ds.Icon("exit"), Ds.Look.Plain, 108, 38, () => { Clicked?.Invoke(); LeavePressed?.Invoke(); }, 11, false, 5);
            Ds.BL(leave.rectTransform, 26, 12, 108, 38);

            _requirementIcon = Ds.Pic(safe, "Requirement icon", Ds.Icon("clock_gray"), 15, 15);
            Ds.At(_requirementIcon.rectTransform, new Vector2(0, 0), new Vector2(0, 0.5f), 148, 30.5f, 15, 15);
            _requirementText = Ds.Label(safe, "Requirement", "All players must scan and be ready.", Ds.InterBold, 11, Ds.Muted);
            _requirementText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _requirementText.rectTransform.anchorMin = new Vector2(0, 0); _requirementText.rectTransform.anchorMax = new Vector2(1, 0);
            _requirementText.rectTransform.pivot = new Vector2(0, 0.5f);
            _requirementText.rectTransform.offsetMin = new Vector2(170, 12); _requirementText.rectTransform.offsetMax = new Vector2(-(26 + 122 + 8 + 143 + 8 + 4), 50);

            _guestBtn = Ds.Button(safe, "Host starts match", "Host starts match", Ds.Icon("play_gray"), Ds.Look.Disabled, 143, 38, () => { Toast("The host starts the match"); }, 11, false, 5);
            Ds.BR(_guestBtn.rectTransform, 26, 12, 143, 38);
            _playBtn = Ds.Button(safe, "Play", "Play", Ds.Icon("play_gray"), Ds.Look.Disabled, 108, 38, () =>
            {
                if (_canStartNow) StartPressed?.Invoke(); else Toast(_requirementText.text);
            }, 11, false, 5);
            Ds.BR(_playBtn.rectTransform, 26, 12, 108, 38);
            _readyBtn = Ds.Button(safe, "Mark ready", "Mark ready", null, Ds.Look.Plain, 122, 38, () => { Clicked?.Invoke(); ReadyToggled?.Invoke(!_myReadyNow); }, 11, false, 5);
            Ds.BR(_readyBtn.rectTransform, 26 + 8 + 143, 12, 122, 38);
        }

        /// <summary>The Play / Host-starts buttons share the right edge; the ready button sits left of whichever is shown.</summary>
        Text LoadoutSlotBox(Transform parent, string label, float y)
        {
            var box = Ds.Box(parent, label, Ds.Bg, Ds.Line, 5);
            Ds.TL(box.rectTransform, 12, y, 197, 47);
            var l = Mono(box.transform, label, Ds.Muted); Ds.TL(l.rectTransform, 9, 7, 170, 13);
            var n = Ds.Label(box.transform, "Name", "", Ds.InterBold, 13, Ds.Ink); Ds.TL(n.rectTransform, 9, 24, 180, 17);
            return n;
        }

        void Heading(Transform parent, string text, float left, bool stretch, float rightOffset, float width, TextAnchor a = TextAnchor.MiddleLeft)
        {
            var t = Mono(parent, text, Ds.Muted, a);
            var r = t.rectTransform;
            if (stretch)
            {
                r.anchorMin = new Vector2(0, 1); r.anchorMax = new Vector2(1, 1); r.pivot = new Vector2(0, 1);
                r.offsetMin = new Vector2(left, -54); r.offsetMax = new Vector2(-(176 + 94 + 6), -36);
            }
            else Ds.At(r, new Vector2(1, 1), new Vector2(1, 1), -rightOffset, -36, width, 18);
        }

        RowW BuildRow(Transform parent, int i)
        {
            var w = new RowW();
            float y = 60 + i * 36;   // rows are 32 high with a 4px gap
            var box = Ds.Box(parent, "Row " + i, Ds.Row, Ds.RowLine, 5);
            box.rectTransform.anchorMin = new Vector2(0, 1); box.rectTransform.anchorMax = new Vector2(1, 1);
            box.rectTransform.pivot = new Vector2(0.5f, 1);
            box.rectTransform.offsetMin = new Vector2(11, -(y + 32)); box.rectTransform.offsetMax = new Vector2(-11, -y);
            w.Root = box;
            var b = box.transform;

            // player cell: index, name, HOST tag
            var cell = new GameObject("Player", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            cell.transform.SetParent(b, false);
            var cr = cell.GetComponent<RectTransform>();
            cr.anchorMin = new Vector2(0, 0); cr.anchorMax = new Vector2(1, 1);
            cr.offsetMin = new Vector2(9, 0); cr.offsetMax = new Vector2(-(176 + 94 + 6 - 9), 0);
            var hl = cell.GetComponent<HorizontalLayoutGroup>();
            hl.spacing = 6; hl.childAlignment = TextAnchor.MiddleLeft; hl.childControlWidth = hl.childControlHeight = true; hl.childForceExpandWidth = false; hl.childForceExpandHeight = false;
            w.Index = Ds.Label(cell.transform, "Index", "01", Ds.Mono, 10, Ds.Muted);
            w.Name = Ds.Label(cell.transform, "Name", "", Ds.InterBold, 12, Ds.Ink);
            w.Host = Ds.Label(cell.transform, "Host", "HOST", Ds.Mono, 10, Ds.Lime);

            // scan cell (anchored from the right: 94 wide, 82 from the edge of the row's content)
            var scanCell = new GameObject("Scan", typeof(RectTransform));
            scanCell.transform.SetParent(b, false);
            Ds.At(scanCell.GetComponent<RectTransform>(), new Vector2(1, 0.5f), new Vector2(1, 0.5f), -(9 + 56 + 6 + 88 + 6), 0, 94, 32);
            var sc = scanCell.transform;

            w.ScannedGroup = new GameObject("Scanned", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            w.ScannedGroup.transform.SetParent(sc, false);
            Ds.At(w.ScannedGroup.GetComponent<RectTransform>(), new Vector2(0, 0.5f), new Vector2(0, 0.5f), 0, 0, 70, 20);
            var sh = w.ScannedGroup.GetComponent<HorizontalLayoutGroup>();
            sh.spacing = 4; sh.childAlignment = TextAnchor.MiddleLeft; sh.childControlWidth = sh.childControlHeight = true; sh.childForceExpandWidth = false; sh.childForceExpandHeight = false;
            var ck = Ds.Pic(w.ScannedGroup.transform, "Icon", Ds.Icon("check"), 13, 13);
            var kle = ck.gameObject.AddComponent<LayoutElement>(); kle.preferredWidth = 13; kle.preferredHeight = 13;
            Ds.Label(w.ScannedGroup.transform, "Text", "Scanned", Ds.InterBold, 11, Ds.Lime);

            // scan someone who has not been scanned (anyone can scan anyone: one scan is shared with every phone)
            w.ScanBtn = Ds.Button(sc, "Scan", "Scan", Ds.Icon("focus_rescan"), Ds.Look.Rescan, 79, 27, () => { Clicked?.Invoke(); if (w.Id != null) ScanPlayerPressed?.Invoke(w.Id); }, 11, false, 5);
            Ds.At(w.ScanBtn.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), 0, 0, 79, 27);

            // a small button to scan an already scanned player again (new clothes)
            w.RescanOther = Ds.Button(sc, "Rescan", "", Ds.Icon("focus_rescan"), Ds.Look.Rescan, 22, 22, () => { Clicked?.Invoke(); if (w.Id != null) ScanPlayerPressed?.Invoke(w.Id); }, 11, false, 5);
            Ds.At(w.RescanOther.rectTransform, new Vector2(1, 0.5f), new Vector2(1, 0.5f), 0, 0, 22, 22);

            // me: my own row. Scanned -> "Re-scan" (forget my saved scan, someone scans me again); not scanned -> a hint
            w.RescanMe = Ds.Button(sc, "RescanMe", "Re-scan", Ds.Icon("focus_rescan"), Ds.Look.Rescan, 79, 27, () =>
            {
                Clicked?.Invoke(); ClearScanPressed?.Invoke();
                Toast("Saved scan cleared. Ask a player to scan you again.");
            }, 11, false, 5);
            Ds.At(w.RescanMe.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), 0, 0, 79, 27);
            w.NotScanned = Ds.Label(sc, "NotScanned", "Needs a scan", Ds.InterBold, 11, Ds.Amber);
            Ds.At(w.NotScanned.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), 0, 0, 94, 20);

            // ready cell
            var rc = new GameObject("Ready", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            rc.transform.SetParent(b, false);
            Ds.At(rc.GetComponent<RectTransform>(), new Vector2(1, 0.5f), new Vector2(1, 0.5f), -(9 + 56 + 6), 0, 88, 20);
            var rh = rc.GetComponent<HorizontalLayoutGroup>();
            rh.spacing = 5; rh.childAlignment = TextAnchor.MiddleLeft; rh.childControlWidth = rh.childControlHeight = true; rh.childForceExpandWidth = false; rh.childForceExpandHeight = false;
            w.ReadyDot = Ds.NewImage(rc.transform, "Dot"); w.ReadyDot.sprite = Ds.Circle(); w.ReadyDot.color = Ds.Lime;
            var dle = w.ReadyDot.gameObject.AddComponent<LayoutElement>(); dle.preferredWidth = 8; dle.preferredHeight = 8;
            w.ReadyText = Ds.Label(rc.transform, "Text", "Ready", Ds.InterBold, 11, Ds.Lime);

            // host action: remove the player
            w.Kick = Ds.Button(b, "Kick", "Kick", null, Ds.Look.Danger, 48, 26, () => { Clicked?.Invoke(); if (w.Id != null) KickPressed?.Invoke(w.Id); }, 11, false, 5);
            Ds.At(w.Kick.rectTransform, new Vector2(1, 0.5f), new Vector2(1, 0.5f), -9, 0, 48, 26);

            box.gameObject.SetActive(false);
            return w;
        }

        // ---------------------------------------------------------------- toast and notice

        void BuildToast()
        {
            _toastBg = Ds.Box(_dRoot, "Toast", Ds.DialogBg, Ds.DialogLine, 7);
            Ds.At(_toastBg.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), 0, -70, 300, 30);
            _toast = Ds.Label(_toastBg.transform, "Text", "", Ds.InterBold, 11, Ds.Ink, TextAnchor.MiddleCenter);
            _toast.horizontalOverflow = HorizontalWrapMode.Wrap;
            Ds.Fill(_toast.rectTransform, 8, 0, 8, 0);
            _toastBg.gameObject.SetActive(false);
        }

        void BuildNotice()
        {
            _notice = new GameObject("Notice", typeof(RectTransform), typeof(Image));
            _notice.transform.SetParent(_dRoot, false);
            Ds.Fill(_notice.GetComponent<RectTransform>());
            var back = _notice.GetComponent<Image>();
            back.color = Ds.Backdrop;
            back.raycastTarget = true;   // nothing behind the dialog can be touched

            _noticeBox = Ds.Box(_notice.transform, "Dialog", Ds.DialogBg, Ds.DialogLine, 13);
            Ds.Center(_noticeBox.rectTransform, 0, 0, 394, 199);
            var d = _noticeBox.transform;
            _noticeClock = Ds.Pic(d, "Clock", Ds.Icon("clock_amber"), 20, 20);
            _noticeLabel = Ds.Label(d, "Label", "UNABLE TO JOIN", Ds.Mono, 10, Ds.Amber);
            _noticeTitle = Ds.Label(d, "Title", "", Ds.Grotesk, 28, Ds.Ink);
            _noticeBody = Ds.Label(d, "Body", "", Ds.Inter, 13, Ds.Muted);
            _noticeBody.horizontalOverflow = HorizontalWrapMode.Wrap;
            _noticeBody.alignment = TextAnchor.UpperLeft;
            _noticeBtn = Ds.Button(d, "Back", "Back to dashboard", Ds.Icon("arrow_dark"), Ds.Look.Lime, 354, 38, () =>
            {
                Clicked?.Invoke();
                _notice.SetActive(false);
                var then = _noticeThen; _noticeThen = null;
                then?.Invoke();
            }, 12, true, 6);
            LayoutNotice(36);
        }

        void LayoutNotice(float bodyHeight)
        {
            Ds.TL(_noticeClock.rectTransform, 20, 18, 20, 20);
            Ds.TL(_noticeLabel.rectTransform, 48, 23, 300, 14);
            Ds.TL(_noticeTitle.rectTransform, 20, 49, 354, 36);
            Ds.TL(_noticeBody.rectTransform, 20, 96, 354, bodyHeight);
            Ds.TL(_noticeBtn.rectTransform, 20, 96 + bodyHeight + 11, 354, 38);
        }
    }
}
