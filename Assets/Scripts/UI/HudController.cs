using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using RWS.Combat;

namespace RWS.UI
{
    /// <summary>One other player on the radar: position relative to me (x right, z forward, metres), heading-up.</summary>
    public struct RadarDot
    {
        public string Label;
        public Vector2 Rel;     // x = right, y = forward
        public bool Fresh;      // false: no recent position from that player
        public bool InCone;     // inside what my camera sees: a possible target
    }

    /// <summary>One line of the end-of-round leaderboard.</summary>
    public struct ResultRow
    {
        public string Name;
        public int Kills, Deaths;
        public bool IsMe;
    }

    /// <summary>One line of the player list (top-left).</summary>
    public struct PlayerRow
    {
        public string Name;     // "P2"
        public bool IsMe;
        public bool Alive;
        public float Health;
        public int Kills;
        public bool Scanned;    // their look is known (only then can they be hit)
    }

    /// <summary>
    /// The whole HUD built from code (no scene authoring needed).
    ///
    /// Fixed: health + armor bars (bottom centre), ammo counter (top right), opponent bar (top centre), crosshair.
    /// Movable (tap LAYOUT, then drag): FIRE, second FIRE, RELOAD, SWAP and AIM. Each can be resized, all can be
    /// mirrored for left-handed play, and the arrangement is saved on the phone.
    /// AIM: hold it to zoom the view a little and switch to a fine red crosshair.
    /// </summary>
    public class HudController : MonoBehaviour
    {
        public event Action FirePressed;   // touch-down, then every frame while held (the weapon enforces its fire rate)
        public event Action ReloadPressed;
        public event Action SwapPressed;
        public event Action<float> TrimPressed;   // turn how I see the other players, degrees
        public event Action SyncPressed;   // SYNC pill: both players hold phones together, pointing the same way
        public event Action<bool> AimChanged; // true while the AIM button is held
        public event Action Clicked;          // any menu button touched: for the click sound
        public event Action SettingsChanged;  // volume / vibration changed in the settings panel
        public event Action LeavePressed;     // leave the match, back to the lobby
        public event Action<float> ZoomChanged;   // scope zoom chosen on the slider (1x .. the weapon's maximum)
        public event Action PlayAgainPressed;     // results screen: the admin starts the next round
        public event Action ResultsScanPressed;   // results screen: scan a player who is waiting to join

        // ---- a movable button
        sealed class Slot
        {
            public string Id;
            public RectTransform Root;
            public Image Face, Ring, Icon;
            public Text Label;
            public HoldButton Hold;
            public DragSlot Drag;
            public float Size;
            public Vector2 DefaultPos;
            public Vector2 Pos;     // 0..1 inside the safe area
            public float Scale = 1f;
            public Color BaseColor;
        }

        const string PrefPrefix = "rws.layout.";
        static readonly Color EditColor = new Color(1f, 0.9f, 0.2f);

        RectTransform _safe;
        Rect _lastSafe;
        Vector2Int _lastScreen;

        Image _healthFill, _armorFill, _enemyFill, _flash, _lowHealthFx, _reloadRing, _editDim, _boltRing, _boltRingLeft;
        Text _healthText, _armorText, _ammoText, _banner, _hitText, _enemyText, _status, _editTitle, _debug, _roster;
        Graphic _hitBar1, _hitBar2;
        readonly Graphic[] _chLines = new Graphic[4];
        Graphic _chDot;
        GameObject _editPanel, _layoutButton, _syncButton;
        Image _syncImg;
        Text _syncTxt;
        Sprite _white, _circle, _ring, _ringThick;

        // radar: a top-down map of where the other players are in the shared frame (me in the middle, facing up)
        const int RadarMax = 8;
        const float RadarSize = 240f;
        RectTransform _radarRoot;
        readonly Image[] _radarDots = new Image[RadarMax];
        readonly Text[] _radarLabels = new Text[RadarMax];
        Text _radarRange, _trimText;
        GameObject _trimMinus, _trimPlus;
        Image _coneImg;
        Texture2D _coneTex;
        float _coneFov = -1f;
        Font _font;

        // ---- settings (saved on the phone)
        const string SetPrefix = "rws.set.";
        static readonly string[] CrossNames = { "CLASSIC", "CROSS", "DOT", "CIRCLE", "CIRCLE + DOT" };
        static readonly string[] ColorNames = { "WHITE", "GREEN", "YELLOW", "CYAN", "PINK", "RED" };
        static readonly Color[] CrossColors =
        {
            new Color(1f, 1f, 1f, 0.95f), new Color(0.3f, 1f, 0.4f, 1f), new Color(1f, 0.9f, 0.2f, 1f),
            new Color(0.3f, 0.95f, 1f, 1f), new Color(1f, 0.45f, 1f, 1f), new Color(1f, 0.2f, 0.2f, 1f)
        };
        int _crossStyle, _crossColor;
        float _btnOpacity = 0.85f, _volume = 0.8f;
        bool _vibration = true, _showDebug = true, _scanVisible;
        public float Volume => _volume;
        public bool Vibration => _vibration;
        GameObject _settingsRoot, _settingsButton;
        Text _setCross, _setColor, _setOpacity, _setVolume, _setVibration, _setDebug;
        Image _chRing, _ammoFill, _gunImg;
        bool _swapGun;   // the SWAP button shows a gun picture (keep its own colours)

        // ---- scope: AIM toggles it; adjustable scopes get a slider; strong zoom adds a scope ring around the view
        GameObject _sliderRoot, _vignette;
        ZoomSlider _slider;
        Text _zoomText;
        float _scopeMax = 1.25f, _zoomShown = 1f;
        bool _scopeAdjustable;
        Text _ammoCount;
        float _magFrac = 1f;
        string _ammoCountText = "";

        // ---- player list (top-left)
        const int ListMax = 9;
        RectTransform _listRoot;
        Text _listHeader;
        readonly Image[] _rowBg = new Image[ListMax];
        readonly Image[] _rowDot = new Image[ListMax];
        readonly Text[] _rowName = new Text[ListMax];
        readonly Text[] _rowInfo = new Text[ListMax];

        readonly List<Slot> _slots = new List<Slot>();
        Slot _fire, _fireLeft, _reload, _swap, _aim, _selected;

        float _health = PlayerState.MaxHealth;
        float _flashA, _hitA, _bannerUntil;
        bool _lowAmmo, _canReload, _reloading, _editing, _aiming;
        Color _hitColor = Color.white;

        public bool Editing => _editing;

        public static HudController Create()
        {
            var go = new GameObject("RWS_HUD");
            var hud = go.AddComponent<HudController>();
            hud.Build();
            return hud;
        }

        // ---------------------------------------------------------------- public API

        public void SetPlayer(float health, float armor, int mag, int magSize, int reserve, string weapon)
        {
            _health = health;
            float h = Mathf.Clamp01(health / PlayerState.MaxHealth);
            _healthFill.fillAmount = h;
            _healthFill.color = h >= 0.4f ? Ds.Lime                              // lime
                              : h >= 0.2f ? Ds.Amber                          // amber under 40 %
                              : Ds.KickText;                                  // red under 20 %
            _healthText.text = "HEALTH  " + Mathf.CeilToInt(health) + " / " + Mathf.CeilToInt(PlayerState.MaxHealth);

            _armorFill.fillAmount = Mathf.Clamp01(armor / PlayerState.MaxArmor);
            _armorText.text = "ARMOR  " + Mathf.CeilToInt(armor);

            _lowAmmo = magSize > 0 && mag <= Mathf.Max(1, magSize / 4);
            _canReload = !PlayerState.InfiniteAmmo && mag < magSize && reserve > 0;
            _ammoText.text = PlayerState.InfiniteAmmo
                ? "<size=26>" + weapon.ToUpper() + "</size>\n<size=60>INFINITE</size>"
                : "<size=26>" + weapon.ToUpper() + "</size>\n<size=88>" + mag + "</size><size=40>  / " + reserve + "</size>";
            _ammoText.color = mag == 0 ? Ds.KickText : (_lowAmmo ? Ds.Amber : Ds.Ink);

            _magFrac = magSize > 0 ? Mathf.Clamp01(mag / (float)magSize) : 0f;
            _ammoCountText = (string.IsNullOrEmpty(weapon) ? "" : weapon.ToUpper() + "   ") + mag + " / " + magSize;
            if (!_reloading)
            {
                _ammoFill.fillAmount = _magFrac;
                _ammoFill.color = mag == 0 ? Ds.KickText : (_lowAmmo ? Ds.Amber : Ds.Ink);
                _ammoCount.text = _ammoCountText;
            }

            RefreshReloadLook();
        }

        public void SetEnemy(bool visible, float health, string label = "OPPONENT")
        {
            _enemyFill.transform.parent.parent.gameObject.SetActive(visible);
            _enemyFill.fillAmount = Mathf.Clamp01(health / PlayerState.MaxHealth);
            _enemyText.text = label + "  " + Mathf.CeilToInt(health);
        }

        public void SetStatus(string text) { _status.text = text; }
        public void SetDebug(string text) { _debug.text = text; }

        public bool DebugOn => _showDebug;

        // name plates over recognised players
        readonly RectTransform[] _tags = new RectTransform[4];
        readonly Text[] _tagText = new Text[4];
        readonly Image[] _tagBar = new Image[4];

        /// <summary>A name plate at a screen point (pixels), over a recognised player's head.</summary>
        public void SetTag(int i, Vector2 screenPx, string text, Color color)
        {
            if (i < 0 || i >= _tags.Length) return;
            if (_tags[i] == null)
            {
                var plate = Img("Tag" + i, _safe, _white, new Color(Ds.Card.r, Ds.Card.g, Ds.Card.b, 0.88f));
                plate.gameObject.AddComponent<Outline>().effectColor = new Color(Ds.Line.r, Ds.Line.g, Ds.Line.b, 0.9f);
                IconFactory.Round(plate, 0.6f);
                plate.raycastTarget = false;
                Place(plate.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(230, 46));
                var bar = Img("Bar", plate.transform, _white, Color.red);
                IconFactory.Round(bar, 0.3f);
                bar.raycastTarget = false;
                Place(bar.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, 4), new Vector2(150, 5));
                var arrow = Txt("Arrow", plate.transform, "v", 22, TextAnchor.UpperCenter, FontStyle.Bold);
                Place(arrow.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0, 2), new Vector2(40, 24));
                var t = Txt("Name", plate.transform, "", 26, TextAnchor.MiddleCenter, FontStyle.Bold);
                Place(t.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 3), new Vector2(220, 40));
                _tags[i] = plate.rectTransform; _tagText[i] = t; _tagBar[i] = bar;
            }
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_safe, screenPx, null, out Vector2 local)) return;
            _tags[i].gameObject.SetActive(true);
            _tags[i].anchoredPosition = local;
            _tagText[i].text = text;
            _tagBar[i].color = color;
            _tags[i].sizeDelta = new Vector2(Mathf.Clamp(text.Length * 17f + 44f, 120f, 320f), 46f);
        }

        /// <summary>Hides the tags from index 'from' on.</summary>
        public void HideTags(int from = 0)
        {
            for (int i = Mathf.Max(0, from); i < _tags.Length; i++) if (_tags[i] != null) _tags[i].gameObject.SetActive(false);
        }
        public void SetRoster(string text) { _roster.text = text; }

        /// <summary>Top-left list: everyone in the match, alive (green) or killed (red), with health and kills.</summary>
        public void SetPlayerList(IReadOnlyList<PlayerRow> rows)
        {
            int alive = 0, total = rows != null ? rows.Count : 0;
            for (int i = 0; i < total; i++) if (rows[i].Alive) alive++;
            _listHeader.text = "PLAYERS   " + alive + " / " + total + " alive";
            for (int i = 0; i < ListMax; i++)
            {
                bool on = rows != null && i < rows.Count;
                _rowBg[i].gameObject.SetActive(on);
                if (!on) continue;
                var r = rows[i];
                _rowBg[i].color = r.IsMe ? new Color(Ds.RowMe.r, Ds.RowMe.g, Ds.RowMe.b, 0.9f) : new Color(Ds.Card.r, Ds.Card.g, Ds.Card.b, 0.72f);
                _rowDot[i].color = r.Alive ? Ds.Lime : Ds.KickText;
                _rowName[i].text = r.Name + (r.IsMe ? "  YOU" : (!r.Scanned ? "  <color=#FFD040>(scan)</color>" : ""));
                _rowName[i].color = r.Alive ? Ds.Ink : Ds.Muted;
                _rowInfo[i].text = r.Alive
                    ? "<color=#CAFB58>ALIVE</color>   " + r.Kills + " K"
                    : "<color=#FFABAA>KILLED</color>   " + r.Kills + " K";
            }
        }

        /// <summary>Shows the radar with the other players. rangeM = metres from the middle to the edge.</summary>
        public void SetRadar(bool visible, float rangeM, float hfovDeg, IReadOnlyList<RadarDot> dots)
        {
            _radarRoot.gameObject.SetActive(visible);
            if (!visible) return;

            float radius = RadarSize * 0.5f - 12f;
            UpdateCone(hfovDeg);
            _radarRange.text = Mathf.RoundToInt(rangeM) + " m";
            for (int i = 0; i < RadarMax; i++)
            {
                bool on = dots != null && i < dots.Count;
                _radarDots[i].gameObject.SetActive(on);
                if (!on) continue;

                var d = dots[i];
                Vector2 p = d.Rel / rangeM * radius;
                bool outside = p.magnitude > radius;
                if (outside) p = p.normalized * radius;   // beyond the range: pinned to the edge
                var rt = _radarDots[i].rectTransform;
                rt.anchoredPosition = p;
                // green: inside the camera cone (a possible target); red: outside it; grey: no recent position
                Color c = !d.Fresh ? new Color(0.6f, 0.6f, 0.6f, 0.8f)
                        : d.InCone && !outside ? new Color(0.25f, 1f, 0.4f, 1f)
                        : outside ? new Color(1f, 0.7f, 0.2f, 0.95f) : new Color(1f, 0.3f, 0.3f, 0.95f);
                _radarDots[i].color = c;
                _radarLabels[i].text = d.Label;
            }
        }

        /// <summary>Draws the camera's field of view as a wedge: the part of the map the camera can see.</summary>
        void UpdateCone(float hfovDeg)
        {
            if (Mathf.Abs(hfovDeg - _coneFov) < 1f) return;
            _coneFov = hfovDeg;

            const int N = 128;
            if (_coneTex == null) _coneTex = new Texture2D(N, N, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[N * N];
            float half = hfovDeg * 0.5f, c = (N - 1) * 0.5f;
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    float dx = x - c, dy = y - c;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    if (r > N * 0.5f - 1f || dy <= 0f) continue;                    // only the half in front of me
                    float ang = Mathf.Atan2(Mathf.Abs(dx), dy) * Mathf.Rad2Deg;     // from straight ahead
                    if (ang > half) continue;
                    px[y * N + x] = new Color32(255, 255, 255, (byte)(half - ang < 1.5f ? 170 : 52));   // brighter edges
                }
            }
            _coneTex.SetPixels32(px);
            _coneTex.Apply();
            if (_coneImg.sprite == null) _coneImg.sprite = Sprite.Create(_coneTex, new Rect(0, 0, N, N), new Vector2(0.5f, 0.5f), 100f);
        }

        void BuildRadar()
        {
            var root = new GameObject("Radar", typeof(RectTransform)).GetComponent<RectTransform>();
            root.SetParent(_safe, false);
            Place(root, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(150, 90), new Vector2(RadarSize, RadarSize));
            _radarRoot = root;

            var bg = Img("RadarBg", root, _circle, new Color(Ds.Card.r, Ds.Card.g, Ds.Card.b, 0.6f));
            bg.raycastTarget = false;
            Stretch(bg.rectTransform);
            _coneImg = Img("RadarCone", root, null, new Color(1f, 1f, 1f, 1f));
            _coneImg.raycastTarget = false;
            Stretch(_coneImg.rectTransform);
            var ring = Img("RadarRing", root, _ring, new Color(Ds.Muted.r, Ds.Muted.g, Ds.Muted.b, 0.55f));
            ring.raycastTarget = false;
            Stretch(ring.rectTransform);

            // me: a dot in the middle with a line pointing the way I am facing
            var fwd = Img("RadarFwd", root, _white, new Color(1f, 1f, 1f, 0.9f));
            fwd.raycastTarget = false;
            Place(fwd.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(3, 46));
            var me = Img("RadarMe", root, _circle, Color.white);
            me.raycastTarget = false;
            Place(me.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(14, 14));

            for (int i = 0; i < RadarMax; i++)
            {
                var dot = Img("RadarDot" + i, root, _circle, Color.red);
                dot.raycastTarget = false;
                Place(dot.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(20, 20));
                var label = Txt("Label", dot.transform, "", 20, TextAnchor.MiddleCenter, FontStyle.Bold);
                label.raycastTarget = false;
                Place(label.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0f), new Vector2(0, 10), new Vector2(60, 26));
                dot.gameObject.SetActive(false);
                _radarDots[i] = dot;
                _radarLabels[i] = label;
            }

            _radarRange = Txt("RadarRange", root, "", 18, TextAnchor.LowerCenter, FontStyle.Normal);
            _radarRange.raycastTarget = false;
            Place(_radarRange.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 1), new Vector2(0, 2), new Vector2(120, 24));
            root.gameObject.SetActive(false);

            // fine adjustment: if the dots sit a little off to one side of where the people really are, turn them here
            var left = new Vector2(0, 0.5f);
            _trimMinus = TextButton("TrimMinus", "TURN L", _safe, left, left, new Vector2(30, -50), new Vector2(125, 56), Ds.ButtonBg, 22, () => TrimPressed?.Invoke(-2f));
            _trimPlus = TextButton("TrimPlus", "TURN R", _safe, left, left, new Vector2(165, -50), new Vector2(125, 56), Ds.ButtonBg, 22, () => TrimPressed?.Invoke(2f));
            _trimText = Txt("TrimText", _safe, "", 22, TextAnchor.UpperLeft, FontStyle.Bold);
            _trimText.raycastTarget = false;
            Place(_trimText.rectTransform, left, left, new Vector2(0, 1), new Vector2(30, -112), new Vector2(260, 30));
            _trimMinus.SetActive(false); _trimPlus.SetActive(false); _trimText.gameObject.SetActive(false);
        }

        public void SetTrimText(float deg) { _trimText.text = "turned " + deg.ToString("+0;-0;0") + " deg"; }

        /// <summary>Red SYNC until both phones share a frame, then green SYNCED.</summary>
        public void SetSynced(bool synced)
        {
            _syncImg.color = synced ? Ds.RescanBg : Ds.KickBg;
            _syncTxt.text = synced ? "RE-SYNC ALL" : "SYNC ALL";
        }

        public void SetSyncVisible(bool visible) { _syncButton.SetActive(visible); }

        /// <summary>The top-left pill doubles as the SCAN button (buddy scan of another player's clothes).</summary>
        public void SetScanButton(bool visible, string label, bool allDone)
        {
            _scanVisible = visible;
            _syncButton.SetActive(visible && !_editing);
            _syncTxt.text = label;
            _syncImg.color = allDone ? Ds.RescanBg : Ds.H("4a3a1e");
        }

        /// <summary>Sniper bolt: a ring fills on both FIRE buttons until the next shot is ready (negative = hide).</summary>
        public void SetBolt(float progress)
        {
            bool on = progress >= 0f && !_editing;
            _boltRing.enabled = on; _boltRingLeft.enabled = on;
            if (on) { _boltRing.fillAmount = progress; _boltRingLeft.fillAmount = progress; }
        }

        /// <summary>progress 0..1 while reloading (fills a ring on the reload button), negative when not reloading.</summary>
        public void SetReload(float progress)
        {
            bool was = _reloading;
            _reloading = progress >= 0f;
            _reloadRing.fillAmount = _reloading ? Mathf.Clamp01(progress) : 0f;
            _reloadRing.enabled = _reloading;
            if (_reloading)
            {
                _ammoFill.fillAmount = Mathf.Clamp01(progress);   // the magazine bar fills up while reloading
                _ammoFill.color = Ds.Muted;
                _ammoCount.text = "RELOADING";
            }
            else if (was)
            {
                _ammoFill.fillAmount = _magFrac;
                _ammoFill.color = Ds.Ink;
                _ammoCount.text = _ammoCountText;
            }
            RefreshReloadLook();
        }

        public void ShowHit(string label, bool critical)
        {
            _hitText.text = label;
            _hitColor = critical ? new Color(1f, 0.85f, 0.1f) : Color.white;
            _hitA = 1f;
        }

        public void ShowDamageTaken() { _flashA = 0.55f; }

        public bool Aiming => _aiming;

        // ---------------------------------------------------------------- round timer, kill feed, results

        RectTransform _timerRoot;
        Text _timerText;
        Image _timerBg;
        const int FeedMax = 4;
        readonly Image[] _feedBg = new Image[FeedMax];
        readonly Text[] _feedText = new Text[FeedMax];
        readonly float[] _feedUntil = new float[FeedMax];
        GameObject _results;
        Text _resultsTitle, _resultsWinner, _resultsWait;
        readonly Image[] _resRowBg = new Image[5];
        readonly Text[] _resRank = new Text[5], _resName = new Text[5], _resKills = new Text[5], _resDeaths = new Text[5];
        GameObject _playAgain, _resultsScan;
        Text _resultsScanText;

        /// <summary>A "SCAN DAN" button on the leaderboard while a newcomer still needs scanning (null hides it).</summary>
        public void SetResultsScan(string label)
        {
            if (_resultsScan == null) return;
            _resultsScan.SetActive(!string.IsNullOrEmpty(label));
            if (_resultsScanText != null) _resultsScanText.text = label ?? "";
        }

        /// <summary>Round clock at the top: m:ss, turns red in the last 30 seconds.</summary>
        public void SetTimer(float secondsLeft)
        {
            _timerRoot.gameObject.SetActive(true);
            int s = Mathf.Max(0, Mathf.CeilToInt(secondsLeft));
            _timerText.text = (s / 60) + ":" + (s % 60).ToString("00");
            bool hurry = secondsLeft <= 30f;
            _timerText.color = hurry ? Ds.KickText : Ds.Ink;
            _timerBg.color = hurry ? new Color(Ds.KickBg.r, Ds.KickBg.g, Ds.KickBg.b, 0.92f) : new Color(Ds.Card.r, Ds.Card.g, Ds.Card.b, 0.86f);
        }

        public void HideTimer() { if (_timerRoot != null) _timerRoot.gameObject.SetActive(false); }

        /// <summary>Kill feed (top right): "Bob  ELIMINATED  Cat". Lines involving me stand out.</summary>
        public void AddKillFeed(string killer, string victim, bool mine)
        {
            for (int i = FeedMax - 1; i > 0; i--)
            {
                _feedText[i].text = _feedText[i - 1].text;
                _feedBg[i].color = _feedBg[i - 1].color;
                _feedUntil[i] = _feedUntil[i - 1];
            }
            _feedText[0].text = "<color=#CAFB58>" + killer + "</color>   <size=17><color=#FFABAA>ELIMINATED</color></size>   <color=#F2F6EF>" + victim + "</color>";
            _feedBg[0].color = mine ? new Color(Ds.KickBg.r, Ds.KickBg.g, Ds.KickBg.b, 0.92f) : new Color(Ds.Card.r, Ds.Card.g, Ds.Card.b, 0.82f);
            _feedUntil[0] = Time.time + 6f;
        }

        /// <summary>End of round: the leaderboard (kills first, then fewest deaths). Only the admin gets PLAY AGAIN.</summary>
        public void ShowResults(IReadOnlyList<ResultRow> ranked, bool isAdmin)
        {
            SetAiming(false);
            _results.SetActive(true);
            _resultsWinner.text = ranked.Count > 0 ? "WINNER   <color=#CAFB58>" + ranked[0].Name + "</color>" : "";
            for (int i = 0; i < _resRowBg.Length; i++)
            {
                bool on = i < ranked.Count;
                _resRowBg[i].gameObject.SetActive(on);
                if (!on) continue;
                var r = ranked[i];
                _resRowBg[i].color = r.IsMe ? Ds.RowMe : (i == 0 ? Ds.TabOn : Ds.Row);
                _resRank[i].text = (i + 1).ToString();
                _resRank[i].color = i == 0 ? Ds.Lime : i < 3 ? Ds.Ink : Ds.Muted;
                _resName[i].text = r.Name + (r.IsMe ? "  <size=20>(YOU)</size>" : "");
                _resKills[i].text = r.Kills.ToString();
                _resDeaths[i].text = r.Deaths.ToString();
            }
            _playAgain.SetActive(isAdmin);
            _resultsWait.gameObject.SetActive(!isAdmin);
        }

        public void HideResults() { if (_results != null) _results.SetActive(false); }
        public bool ResultsOpen => _results != null && _results.activeSelf;

        public void SetAiming(bool on)
        {
            if (on == _aiming) return;
            _aiming = on;
            ApplyCrosshair();
            RefreshScopeUi();
            AimChanged?.Invoke(_aiming);
        }

        /// <summary>Weapon pictures: the one in hand next to the bars, the other one on the SWAP button.</summary>
        public void SetWeapons(int current, int other)
        {
            _gunImg.sprite = GunArt.Get(current);
            _gunImg.enabled = _gunImg.sprite != null;
            var next = other >= 0 ? GunArt.Get(other) : null;
            if (_swap.Icon != null)
            {
                _swap.Icon.sprite = next != null ? next : IconFactory.Swap();
                _swap.Icon.preserveAspect = true;
                _swap.Icon.rectTransform.sizeDelta = next != null ? new Vector2(_swap.Size * 0.78f, _swap.Size * 0.34f) : new Vector2(_swap.Size * 0.46f, _swap.Size * 0.46f);
                _swapGun = next != null;
                StyleSlot(_swap);
            }
        }

        /// <summary>The current weapon's scope: its strongest zoom and whether a slider can change it.</summary>
        public void SetScope(float max, bool adjustable)
        {
            _scopeMax = max;
            _scopeAdjustable = adjustable;
            if (adjustable) _slider.SetValue(1f, false);   // a new weapon starts at its full zoom
            RefreshScopeUi();
        }

        /// <summary>Zoom the slider asks for right now (1x .. max); the fixed zoom for non-adjustable scopes.</summary>
        public float ScopeZoom => _scopeAdjustable ? Mathf.Lerp(1f, _scopeMax, _slider.Value) : _scopeMax;

        public void ShowZoom(float zoom)
        {
            _zoomShown = zoom;
            if (_zoomText != null) _zoomText.text = zoom.ToString("0.0") + "x";
            if (_vignette != null) _vignette.SetActive(_aiming && zoom >= 2.4f && !_editing);   // strong zoom: scope ring
        }

        void RefreshScopeUi()
        {
            if (_sliderRoot == null) return;
            _sliderRoot.SetActive(_aiming && _scopeAdjustable && !_editing);
            ShowZoom(_aiming ? ScopeZoom : 1f);
        }

        public void ShowBanner(string text, float seconds)
        {
            _banner.text = text;
            _bannerUntil = Time.time + seconds;
        }

        // ---------------------------------------------------------------- per-frame

        void Update()
        {
            ApplySafeArea();

            if (_fire.Hold.Held || _fireLeft.Hold.Held) FirePressed?.Invoke(); // hold to keep firing


            _flashA = Mathf.MoveTowards(_flashA, 0f, Time.deltaTime * 1.5f);
            _flash.color = new Color(0.9f, 0f, 0f, _flashA);

            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 6f);
            float low = _health > 0f && _health < PlayerState.MaxHealth * 0.3f ? 1f : 0f;
            _lowHealthFx.color = new Color(0.8f, 0f, 0f, low * (0.06f + 0.10f * pulse));

            _hitA = Mathf.MoveTowards(_hitA, 0f, Time.deltaTime * 3f);
            var hc = _hitColor; hc.a = _hitA;
            _hitBar1.color = hc; _hitBar2.color = hc; _hitText.color = hc;

            // Reload button pulses when the magazine is nearly empty
            if (!_reload.Hold.Held)
            {
                float s = (!_editing && _lowAmmo && _canReload && !_reloading) ? 1f + 0.07f * pulse : 1f;
                _reload.Face.transform.localScale = new Vector3(s, s, 1f);
            }

            _banner.gameObject.SetActive(Time.time < _bannerUntil);
            for (int i = 0; i < FeedMax; i++)
                if (_feedBg[i] != null) _feedBg[i].gameObject.SetActive(Time.time < _feedUntil[i] && !string.IsNullOrEmpty(_feedText[i].text));
        }

        /// <summary>Keep every HUD element inside the area the phone actually shows (notch, rounded corners, home bar).</summary>
        void ApplySafeArea()
        {
            Rect sa = Screen.safeArea;
            if (sa == _lastSafe && Screen.width == _lastScreen.x && Screen.height == _lastScreen.y) return;
            _lastSafe = sa;
            _lastScreen = new Vector2Int(Screen.width, Screen.height);

            Vector2 min = sa.position, max = sa.position + sa.size;
            min.x /= Screen.width; min.y /= Screen.height;
            max.x /= Screen.width; max.y /= Screen.height;
            _safe.anchorMin = min;
            _safe.anchorMax = max;
            _safe.offsetMin = Vector2.zero;
            _safe.offsetMax = Vector2.zero;
        }

        void RefreshReloadLook()
        {
            if (_reload == null) return;
            StyleSlot(_reload);
        }

        /// <summary>
        /// Draws the chosen crosshair style and colour. Aiming makes it finer, tighter and red for precision.
        /// Styles: CLASSIC (cross + red dot), CROSS, DOT, CIRCLE, CIRCLE + DOT.
        /// </summary>
        void ApplyCrosshair()
        {
            Color c = _aiming ? new Color(1f, 0.1f, 0.1f, 1f) : CrossColors[_crossColor];
            bool lines = _crossStyle == 0 || _crossStyle == 1;
            bool dot = _crossStyle == 0 || _crossStyle == 2 || _crossStyle == 4;
            bool ring = _crossStyle == 3 || _crossStyle == 4;

            float gap = _aiming ? 30f : 24f;
            Vector2 horizontal = _aiming ? new Vector2(40, 2) : new Vector2(26, 3);
            Vector2 vertical = _aiming ? new Vector2(2, 40) : new Vector2(3, 26);
            SetMark(_chLines[0], new Vector2(-gap, 0), horizontal, c);
            SetMark(_chLines[1], new Vector2(gap, 0), horizontal, c);
            SetMark(_chLines[2], new Vector2(0, gap), vertical, c);
            SetMark(_chLines[3], new Vector2(0, -gap), vertical, c);
            for (int i = 0; i < 4; i++) _chLines[i].enabled = lines;

            Color dotColor = _crossStyle == 0 && !_aiming ? new Color(1f, 0.15f, 0.15f, 1f) : c;
            float dotSize = _crossStyle == 2 ? (_aiming ? 8f : 10f) : (_aiming ? 5f : 6f);
            SetMark(_chDot, Vector2.zero, new Vector2(dotSize, dotSize), dotColor);
            _chDot.enabled = dot;

            float ringSize = _aiming ? 46f : 60f;
            SetMark(_chRing, Vector2.zero, new Vector2(ringSize, ringSize), c);
            _chRing.enabled = ring;
        }

        static void SetMark(Graphic g, Vector2 pos, Vector2 size, Color color)
        {
            g.rectTransform.anchoredPosition = pos;
            g.rectTransform.sizeDelta = size;
            g.color = color;
        }

        // ---------------------------------------------------------------- layout editing

        void SetEditing(bool on)
        {
            _editing = on;
            _editPanel.SetActive(on);
            _editDim.gameObject.SetActive(on);
            _settingsButton.SetActive(!on);
            if (on) SetAiming(false);
            _syncButton.SetActive(!on && _scanVisible);

            foreach (var s in _slots)
            {
                s.Hold.Locked = on;
                s.Drag.Editing = on;
            }
            if (on && _selected == null) _selected = _fire;
            if (!on) SaveLayout();
            ApplyOpacity();
        }

        /// <summary>Button see-through level from the settings (layout editing always shows them fully).</summary>
        void ApplyOpacity()
        {
            foreach (var s in _slots) StyleSlot(s);
        }

        void RefreshSlotLook()
        {
            foreach (var s in _slots) StyleSlot(s);
            if (_editTitle != null)
                _editTitle.text = "LAYOUT  -  drag a button to move it" + (_selected != null ? "   (selected: " + _selected.Label.text + ")" : "");
        }

        /// <summary>
        /// Game-style button: dark see-through face, a ring and an icon in the button's colour, a small label.
        /// RELOAD goes grey when there is nothing to reload. While editing the layout the rings show the selection instead.
        /// </summary>
        void StyleSlot(Slot s)
        {
            float op = _editing ? 1f : _btnOpacity;
            Color accent = s.BaseColor;
            if (s == _reload && !(_canReload && !_reloading)) accent = Ds.DisabledText;
            accent.a = 1f;

            var face = Color.Lerp(Ds.Bg, accent, 0.2f);
            face.a = 0.55f * op;
            s.Face.color = face;
            var ring = accent; ring.a = op;
            s.Ring.color = _editing ? (s == _selected ? Color.white : EditColor) : ring;
            s.Ring.rectTransform.localScale = _editing && s == _selected ? Vector3.one * 1.08f : Vector3.one;
            if (s.Icon != null)
            {
                var ic = s == _swap && _swapGun ? Color.white : Color.Lerp(accent, Color.white, 0.35f);
                ic.a = op;
                s.Icon.color = ic;
            }
            s.Label.color = new Color(Ds.Ink.r, Ds.Ink.g, Ds.Ink.b, Mathf.Max(0.4f, op));
        }

        void Select(Slot s) { _selected = s; RefreshSlotLook(); }

        void ResizeSelected(float delta)
        {
            if (_selected == null) return;
            _selected.Scale = Mathf.Clamp(_selected.Scale + delta, 0.6f, 1.8f);
            ApplySlot(_selected);
        }

        void MirrorAll()
        {
            foreach (var s in _slots) { s.Pos = new Vector2(1f - s.Pos.x, s.Pos.y); ApplySlot(s); }
        }

        void ResetLayout()
        {
            foreach (var s in _slots) { s.Pos = s.DefaultPos; s.Scale = 1f; ApplySlot(s); }
        }

        void OnSlotDragged(Slot s, Vector2 screenPos)
        {
            Rect sa = Screen.safeArea;
            float nx = (screenPos.x - sa.xMin) / Mathf.Max(1f, sa.width);
            float ny = (screenPos.y - sa.yMin) / Mathf.Max(1f, sa.height);
            s.Pos = new Vector2(Mathf.Clamp(nx, 0.04f, 0.96f), Mathf.Clamp(ny, 0.07f, 0.93f));
            ApplySlot(s);
        }

        static void ApplySlot(Slot s)
        {
            s.Root.anchorMin = s.Root.anchorMax = s.Pos;
            s.Root.anchoredPosition = Vector2.zero;
            s.Root.localScale = Vector3.one * s.Scale;
        }

        void SaveLayout()
        {
            foreach (var s in _slots)
            {
                PlayerPrefs.SetFloat(PrefPrefix + s.Id + ".x", s.Pos.x);
                PlayerPrefs.SetFloat(PrefPrefix + s.Id + ".y", s.Pos.y);
                PlayerPrefs.SetFloat(PrefPrefix + s.Id + ".s", s.Scale);
            }
            PlayerPrefs.Save();
        }

        void LoadLayout(Slot s)
        {
            s.Pos = s.DefaultPos;
            if (PlayerPrefs.HasKey(PrefPrefix + s.Id + ".x"))
            {
                s.Pos = new Vector2(PlayerPrefs.GetFloat(PrefPrefix + s.Id + ".x"), PlayerPrefs.GetFloat(PrefPrefix + s.Id + ".y"));
                s.Scale = Mathf.Clamp(PlayerPrefs.GetFloat(PrefPrefix + s.Id + ".s", 1f), 0.6f, 1.8f);
            }
        }

        void OnApplicationPause(bool paused) { if (paused && _editing) SaveLayout(); }

        // ---------------------------------------------------------------- construction

        void Build()
        {
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _white = MakeSprite(4, 0f);
            _circle = MakeSprite(128, 0f);
            _ring = MakeSprite(128, 0.07f);
            _ringThick = MakeSprite(128, 0.1f);

            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            gameObject.AddComponent<GraphicRaycaster>();
            EnsureEventSystem();

            // full-screen effects (ignore touches)
            _lowHealthFx = Img("LowHealthFx", transform, _white, new Color(0.8f, 0, 0, 0));
            Stretch(_lowHealthFx.rectTransform);
            _lowHealthFx.raycastTarget = false;
            _flash = Img("DamageFlash", transform, _white, new Color(0.9f, 0, 0, 0));
            Stretch(_flash.rectTransform);
            _flash.raycastTarget = false;

            // everything else lives inside the safe area
            var safeGo = new GameObject("SafeArea", typeof(RectTransform));
            safeGo.transform.SetParent(transform, false);
            _safe = safeGo.GetComponent<RectTransform>();
            ApplySafeArea();

            BuildCrosshair();
            BuildPlayerPanel();
            BuildEnemyBar();

            _debug = Txt("Debug", _safe, "", 22, TextAnchor.LowerLeft, FontStyle.Normal);
            _debug.color = new Color(1f, 1f, 0.4f, 0.95f);
            _debug.raycastTarget = false;
            _debug.alignment = TextAnchor.UpperCenter;
            _debug.horizontalOverflow = HorizontalWrapMode.Wrap;
            _debug.fontSize = 20;
            Place(_debug.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -72), new Vector2(880, 120));
            _roster = Txt("Roster", _safe, "", 21, TextAnchor.UpperCenter, FontStyle.Bold);
            _roster.raycastTarget = false;
            Place(_roster.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -66), new Vector2(700, 260));
            _roster.gameObject.SetActive(false);   // replaced by the player list (top-left)
            _status = Txt("Status", _safe, "", 26, TextAnchor.LowerCenter, FontStyle.Normal);
            _status.horizontalOverflow = HorizontalWrapMode.Wrap;
            Place(_status.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 122), new Vector2(1050, 70));

            _banner = Txt("Banner", _safe, "", 80, TextAnchor.MiddleCenter, FontStyle.Bold);
            Place(_banner.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 200), new Vector2(1400, 130));
            _banner.gameObject.SetActive(false);

            // dim layer shown behind the buttons while editing the layout
            _editDim = Img("EditDim", _safe, _white, new Color(0, 0, 0, 0.35f));
            _editDim.raycastTarget = false;
            Stretch(_editDim.rectTransform);
            _editDim.gameObject.SetActive(false);

            BuildButtons();
            BuildEditUi();
            BuildRadar();
            BuildPlayerList();
            BuildScope();
            BuildRoundUi();
            BuildResults();
            BuildSettings();   // last: drawn on top of everything, blocks touches while open
            LoadSettings();

            ApplySettings(false);
            SetEnemy(false, PlayerState.MaxHealth);
            SetPlayer(PlayerState.MaxHealth, 0f, 0, 30, 0, "");
            RefreshSlotLook();
        }

        void BuildCrosshair()
        {
            for (int i = 0; i < 4; i++) _chLines[i] = Mark("ch" + i, Vector2.zero, new Vector2(10, 3), Color.white);
            _chDot = Mark("ch_dot", Vector2.zero, new Vector2(6, 6), Color.red);
            ((Image)_chDot).sprite = _circle;
            _chRing = Img("ch_ring", _safe, MakeSprite(128, 0.06f), Color.white);
            _chRing.raycastTarget = false;
            Place(_chRing.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(60, 60));

            _hitBar1 = Mark("hit1", Vector2.zero, new Vector2(70, 5), new Color(1, 1, 1, 0));
            _hitBar1.rectTransform.localRotation = Quaternion.Euler(0, 0, 45);
            _hitBar2 = Mark("hit2", Vector2.zero, new Vector2(70, 5), new Color(1, 1, 1, 0));
            _hitBar2.rectTransform.localRotation = Quaternion.Euler(0, 0, -45);

            _hitText = Txt("HitText", _safe, "", 44, TextAnchor.MiddleCenter, FontStyle.Bold);
            Place(_hitText.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 95), new Vector2(700, 70));
        }

        /// <summary>
        /// Bottom centre: a short health bar (green, orange under 40 %, red under 20 %) and under it the magazine bar, which
        /// shrinks with every shot and fills up again while reloading. Above health, a slim blue armour bar (200 per life).
        /// </summary>
        void BuildPlayerPanel()
        {
            var bc = new Vector2(0.5f, 0f);
            // armour: a slim blue bar just above health (200 per life, soaks part of torso damage)
            _armorFill = Bar("Armor", bc, new Vector2(0, 102), new Vector2(440, 16), Ds.H("9bd3e0"), out _armorText, 12);
            _armorText.gameObject.SetActive(false);
            var ar = Txt("ArTag", _safe, "ARMOR", 18, TextAnchor.MiddleRight, FontStyle.Bold);
            ar.color = Ds.H("9bd3e0"); MonoTag(ar);
            Place(ar.rectTransform, bc, bc, new Vector2(1, 0), new Vector2(-232, 99), new Vector2(110, 22));

            _healthFill = Bar("Health", bc, new Vector2(0, 62), new Vector2(440, 34), Ds.Lime, out _healthText, 22);
            _healthText.gameObject.SetActive(false);
            var hp = Txt("HpTag", _safe, "HP", 26, TextAnchor.MiddleRight, FontStyle.Bold);
            hp.font = Ds.Mono;
            Place(hp.rectTransform, bc, bc, new Vector2(1, 0), new Vector2(-232, 62), new Vector2(80, 34));

            _ammoFill = Bar("Ammo", bc, new Vector2(0, 30), new Vector2(440, 18), Ds.Ink, out var ammoLabel, 12);
            ammoLabel.gameObject.SetActive(false);
            // picture of the weapon in hand, right of the health bar
            _gunImg = Img("Gun", _safe, null, Color.white);
            _gunImg.raycastTarget = false;
            _gunImg.preserveAspect = true;
            Place(_gunImg.rectTransform, bc, bc, new Vector2(0, 0), new Vector2(236, 58), new Vector2(200, 75));
            _gunImg.enabled = false;

            _ammoCount = Txt("AmmoCount", _safe, "", 26, TextAnchor.MiddleLeft, FontStyle.Bold);
            Place(_ammoCount.rectTransform, bc, bc, new Vector2(0, 0), new Vector2(232, 22), new Vector2(420, 34));

            // the old big counter (top right) is kept for SOLO TEST builds only
            _ammoText = Txt("Ammo", _safe, "", 40, TextAnchor.UpperRight, FontStyle.Bold);
            Place(_ammoText.rectTransform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-30, -22), new Vector2(520, 180));
            _ammoText.gameObject.SetActive(false);
        }

        void BuildEnemyBar()
        {
            _enemyFill = Bar("Enemy", new Vector2(0.5f, 1f), Vector2.zero, new Vector2(520, 36), Ds.KickText, out _enemyText, 24);
            var bg = _enemyFill.transform.parent.parent.GetComponent<RectTransform>();
            Place(bg, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -24), new Vector2(520, 36));
        }

        void BuildButtons()
        {
            // Defaults suit a right-handed grip: FIRE under the right thumb with RELOAD / SWAP / AIM in an arc,
            // and a second FIRE under the left thumb. Positions are fractions of the safe area.
            var fireIcon = IconFactory.Fire();
            _fire = MakeSlot("fire", "FIRE", 250, new Vector2(0.895f, 0.23f), Ds.H("ff6b64"), 52, fireIcon);
            _reload = MakeSlot("reload", "RELOAD", 135, new Vector2(0.752f, 0.14f), Ds.Lime, 34, IconFactory.Reload());
            _swap = MakeSlot("swap", "SWAP", 120, new Vector2(0.779f, 0.36f), Ds.Amber, 34, IconFactory.Swap());
            _aim = MakeSlot("aim", "AIM", 130, new Vector2(0.91f, 0.50f), Ds.H("9bd3e0"), 36, IconFactory.Aim());
            _fireLeft = MakeSlot("fireleft", "FIRE", 210, new Vector2(0.105f, 0.23f), Ds.H("ff6b64"), 44, fireIcon);

            _fire.Hold.Down += () => FirePressed?.Invoke();
            _fireLeft.Hold.Down += () => FirePressed?.Invoke();
            _reload.Hold.Down += () => ReloadPressed?.Invoke();
            _swap.Hold.Down += () => SwapPressed?.Invoke();
            _aim.Hold.Down += () => SetAiming(!_aiming);   // tap AIM to scope in, tap again to scope out

            _boltRing = MakeFillRing(_fire);
            _boltRingLeft = MakeFillRing(_fireLeft);

            // Reload progress ring: fills clockwise over the reload button.
            _reloadRing = Img("ReloadRing", _reload.Face.transform, _circle, new Color(1f, 1f, 1f, 0.5f));
            _reloadRing.raycastTarget = false;
            _reloadRing.type = Image.Type.Filled;
            _reloadRing.fillMethod = Image.FillMethod.Radial360;
            _reloadRing.fillOrigin = 2;       // start at the top
            _reloadRing.fillClockwise = true;
            Stretch(_reloadRing.rectTransform);
            _reloadRing.fillAmount = 0f;
            _reloadRing.enabled = false;
        }

        /// <summary>A dark veil over a button that fills clockwise: the button is not ready yet.</summary>
        Image MakeFillRing(Slot s)
        {
            var ring = Img("BoltRing", s.Face.transform, _circle, new Color(0f, 0f, 0f, 0.5f));
            ring.raycastTarget = false;
            ring.type = Image.Type.Filled;
            ring.fillMethod = Image.FillMethod.Radial360;
            ring.fillOrigin = 2;
            ring.fillClockwise = false;   // the dark part shrinks as the bolt finishes
            ring.fillAmount = 0f;
            Stretch(ring.rectTransform);
            ring.enabled = false;
            return ring;
        }

        Slot MakeSlot(string id, string label, float size, Vector2 defaultPos, Color color, int fontSize, Sprite icon = null)
        {
            var s = new Slot { Id = id, Size = size, DefaultPos = defaultPos, BaseColor = color };

            var root = new GameObject("Slot_" + id, typeof(RectTransform)).GetComponent<RectTransform>();
            root.SetParent(_safe, false);
            root.pivot = new Vector2(0.5f, 0.5f);
            root.sizeDelta = new Vector2(size, size);
            s.Root = root;

            s.Face = Img("Face", root, _circle, color);
            Stretch(s.Face.rectTransform);
            s.Hold = s.Face.gameObject.AddComponent<HoldButton>();
            s.Drag = s.Face.gameObject.AddComponent<DragSlot>();
            s.Drag.Selected = () => Select(s);
            s.Drag.Dragged = pos => OnSlotDragged(s, pos);

            s.Ring = Img("Ring", s.Face.transform, _ringThick, new Color(1, 1, 1, 0.85f));
            s.Ring.raycastTarget = false;
            Stretch(s.Ring.rectTransform);

            if (icon != null)
            {
                s.Icon = Img("Icon", s.Face.transform, icon, Color.white);
                s.Icon.raycastTarget = false;
                Place(s.Icon.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, size * 0.08f), new Vector2(size * 0.46f, size * 0.46f));
            }
            s.Label = Txt("Label", s.Face.transform, label, Mathf.RoundToInt(fontSize * (icon != null ? 0.55f : 1f)), TextAnchor.MiddleCenter, FontStyle.Bold);
            if (icon != null) Place(s.Label.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, size * 0.13f), new Vector2(size, size * 0.2f));
            else Stretch(s.Label.rectTransform);

            LoadLayout(s);
            ApplySlot(s);
            _slots.Add(s);
            return s;
        }

        /// <summary>LAYOUT pill (top-left) and the edit toolbar shown while arranging buttons.</summary>
        void BuildEditUi()
        {
            // top-right, under the ammo counter: SETTINGS, then SCAN
            var gear = Img("SettingsButton", _safe, _circle, new Color(Ds.Card.r, Ds.Card.g, Ds.Card.b, 0.8f));
            Place(gear.rectTransform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-28, -22), new Vector2(92, 92));
            var gearHold = gear.gameObject.AddComponent<HoldButton>();
            gearHold.Down += () => Clicked?.Invoke();
            gearHold.Down += () => ShowSettings(true);
            var gearRing = Img("Ring", gear.transform, _ring, new Color(Ds.Line.r, Ds.Line.g, Ds.Line.b, 1f));
            gearRing.raycastTarget = false;
            Stretch(gearRing.rectTransform);
            var gearIcon = Img("Icon", gear.transform, IconFactory.Gear(), Color.white);
            gearIcon.raycastTarget = false;
            Place(gearIcon.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(58, 58));
            _settingsButton = gear.gameObject;
            _layoutButton = _settingsButton;

            _syncButton = TextButton("SyncButton", "SYNC ALL", _safe, new Vector2(1, 1), new Vector2(1, 1),
                new Vector2(-136, -36), new Vector2(220, 64), Ds.KickBg, 26, () => SyncPressed?.Invoke());
            _syncImg = _syncButton.GetComponent<Image>();
            _syncTxt = _syncButton.GetComponentInChildren<Text>();

            _editPanel = new GameObject("EditPanel", typeof(RectTransform));
            _editPanel.transform.SetParent(_safe, false);
            Stretch(_editPanel.GetComponent<RectTransform>());

            _editTitle = Txt("EditTitle", _editPanel.transform, "", 30, TextAnchor.MiddleCenter, FontStyle.Bold);
            _editTitle.color = EditColor;
            Place(_editTitle.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -80), new Vector2(1500, 50));

            var top = new Vector2(0.5f, 1f);
            var size = new Vector2(190, 66);
            var grey = Ds.ButtonBg;
            TextButton("SizeMinus", "SIZE -", _editPanel.transform, top, top, new Vector2(-480, -150), size, grey, 28, () => ResizeSelected(-0.1f));
            TextButton("SizePlus", "SIZE +", _editPanel.transform, top, top, new Vector2(-240, -150), size, grey, 28, () => ResizeSelected(0.1f));
            TextButton("Flip", "FLIP L/R", _editPanel.transform, top, top, new Vector2(0, -150), size, grey, 28, MirrorAll);
            TextButton("Reset", "RESET", _editPanel.transform, top, top, new Vector2(240, -150), size, Ds.KickBg, 28, ResetLayout);
            TextButton("Done", "DONE", _editPanel.transform, top, top, new Vector2(480, -150), size, Ds.Lime, 30, () => SetEditing(false));

            _editPanel.SetActive(false);
        }

        // ---------------------------------------------------------------- round ui

        void BuildRoundUi()
        {
            // round clock, top centre
            _timerBg = Img("Timer", _safe, _white, new Color(Ds.Card.r, Ds.Card.g, Ds.Card.b, 0.86f));
            IconFactory.Round(_timerBg);
            _timerBg.gameObject.AddComponent<Outline>().effectColor = new Color(Ds.Line.r, Ds.Line.g, Ds.Line.b, 0.9f);
            _timerBg.raycastTarget = false;
            Place(_timerBg.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -18), new Vector2(190, 70));
            _timerRoot = _timerBg.rectTransform;
            var accent = Img("Accent", _timerBg.transform, _white, Ds.Lime);
            IconFactory.Round(accent, 0.3f);
            accent.raycastTarget = false;
            Place(accent.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 6), new Vector2(110, 5));
            _timerText = Txt("Clock", _timerBg.transform, "5:00", 42, TextAnchor.MiddleCenter, FontStyle.Bold);
            _timerText.font = Ds.Grotesk;
            Place(_timerText.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 4), new Vector2(190, 60));
            _timerRoot.gameObject.SetActive(false);

            // kill feed, top right under the settings gear
            for (int i = 0; i < FeedMax; i++)
            {
                var bg = Img("Feed" + i, _safe, _white, new Color(Ds.Card.r, Ds.Card.g, Ds.Card.b, 0.82f));
                bg.gameObject.AddComponent<Outline>().effectColor = new Color(Ds.Line.r, Ds.Line.g, Ds.Line.b, 0.8f);
                IconFactory.Round(bg, 0.6f);
                bg.raycastTarget = false;
                Place(bg.rectTransform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-28, -130 - i * 50), new Vector2(470, 44));
                var t = Txt("Text", bg.transform, "", 21, TextAnchor.MiddleCenter, FontStyle.Bold);
                t.supportRichText = true;
                Stretch(t.rectTransform);
                _feedBg[i] = bg; _feedText[i] = t;
                bg.gameObject.SetActive(false);
            }
        }

        void BuildResults()
        {
            _results = new GameObject("Results", typeof(RectTransform));
            _results.transform.SetParent(transform, false);
            Stretch(_results.GetComponent<RectTransform>());
            var dim = Img("Dim", _results.transform, _white, new Color(0, 0, 0, 0.72f));
            dim.raycastTarget = true;   // no shooting behind the leaderboard
            Stretch(dim.rectTransform);

            var panelEdge = Img("PanelEdge", _results.transform, _white, Ds.DialogLine);
            IconFactory.Round(panelEdge, 1.5f);
            panelEdge.raycastTarget = false;
            Place(panelEdge.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1104, 844));
            var panel = Img("Panel", _results.transform, _white, Ds.DialogBg);
            IconFactory.Round(panel, 1.5f);
            panel.raycastTarget = true;
            Place(panel.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1100, 840));
            var pt = panel.transform;
            var top = new Vector2(0.5f, 1f);
            var stripe = Img("Stripe", pt, _white, Ds.Lime);
            IconFactory.Round(stripe, 0.3f);
            stripe.raycastTarget = false;
            Place(stripe.rectTransform, top, top, new Vector2(0.5f, 1f), new Vector2(0, -14), new Vector2(900, 6));

            _resultsTitle = Txt("Title", pt, "ROUND OVER", 62, TextAnchor.MiddleCenter, FontStyle.Bold);
            Place(_resultsTitle.rectTransform, top, top, new Vector2(0.5f, 0.5f), new Vector2(0, -70), new Vector2(900, 80));
            _resultsWinner = Txt("Winner", pt, "", 36, TextAnchor.MiddleCenter, FontStyle.Bold);
            _resultsWinner.supportRichText = true;
            Place(_resultsWinner.rectTransform, top, top, new Vector2(0.5f, 0.5f), new Vector2(0, -135), new Vector2(900, 50));

            // header
            void Head(string text, float x, TextAnchor a)
            {
                var h = Txt(text, pt, text, 22, a, FontStyle.Bold);
                h.color = Ds.Muted; MonoTag(h);
                Place(h.rectTransform, top, top, new Vector2(0.5f, 0.5f), new Vector2(x, -200), new Vector2(300, 30));
            }
            Head("#", -430, TextAnchor.MiddleCenter);
            Head("PLAYER", -160, TextAnchor.MiddleLeft);
            Head("KILLS", 250, TextAnchor.MiddleCenter);
            Head("DEATHS", 410, TextAnchor.MiddleCenter);

            for (int i = 0; i < _resRowBg.Length; i++)
            {
                var row = Img("Row" + i, pt, _white, Ds.Row);
                row.gameObject.AddComponent<Outline>().effectColor = Ds.RowLine;
                IconFactory.Round(row, 0.8f);
                row.raycastTarget = false;
                Place(row.rectTransform, top, top, new Vector2(0.5f, 0.5f), new Vector2(0, -258 - i * 84), new Vector2(980, 74));
                var rt = row.transform;
                _resRank[i] = Txt("Rank", rt, "", 40, TextAnchor.MiddleCenter, FontStyle.Bold);
                Place(_resRank[i].rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-430, 0), new Vector2(80, 70));
                _resName[i] = Txt("Name", rt, "", 34, TextAnchor.MiddleLeft, FontStyle.Bold);
                _resName[i].supportRichText = true;
                Place(_resName[i].rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 0.5f), new Vector2(-310, 0), new Vector2(480, 70));
                _resKills[i] = Txt("Kills", rt, "", 38, TextAnchor.MiddleCenter, FontStyle.Bold);
                _resKills[i].color = Ds.Lime;
                Place(_resKills[i].rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(250, 0), new Vector2(140, 70));
                _resDeaths[i] = Txt("Deaths", rt, "", 38, TextAnchor.MiddleCenter, FontStyle.Bold);
                _resDeaths[i].color = Ds.KickText;
                Place(_resDeaths[i].rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(410, 0), new Vector2(140, 70));
                _resRowBg[i] = row;
                row.gameObject.SetActive(false);
            }

            var bottom = new Vector2(0.5f, 0f);
            _playAgain = TextButton("PlayAgain", "PLAY AGAIN", pt, bottom, bottom, new Vector2(-220, 40), new Vector2(400, 96),
                Ds.Lime, 38, () => PlayAgainPressed?.Invoke());
            _resultsWait = Txt("Wait", pt, "Waiting for the admin to start the next round", 26, TextAnchor.MiddleCenter, FontStyle.Normal);
            Place(_resultsWait.rectTransform, bottom, bottom, new Vector2(0.5f, 0f), new Vector2(-220, 70), new Vector2(460, 40));
            _resultsScan = TextButton("ResultsScan", "SCAN", pt, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(380, -66), new Vector2(300, 70),
                Ds.ButtonBg, 24, () => ResultsScanPressed?.Invoke());
            _resultsScanText = _resultsScan.GetComponentInChildren<Text>();
            _resultsScan.SetActive(false);
            TextButton("LeaveRound", "LEAVE", pt, bottom, bottom, new Vector2(240, 40), new Vector2(320, 96),
                Ds.KickBg, 34, () => { HideResults(); LeavePressed?.Invoke(); });
            _results.SetActive(false);
        }

        // ---------------------------------------------------------------- scope

        void BuildScope()
        {
            // scope ring: clear circle in the middle, black around it (shown at 2.4x and more)
            _vignette = new GameObject("ScopeRing", typeof(RectTransform));
            _vignette.transform.SetParent(transform, false);
            _vignette.transform.SetSiblingIndex(2);   // above the camera effects, below the HUD controls
            Stretch(_vignette.GetComponent<RectTransform>());
            // the ring fills the screen height (square), black bars fill the rest left and right, whatever the phone's shape
            var ring = Img("Ring", _vignette.transform, MakeVignette(256), Color.black);
            ring.raycastTarget = false;
            ring.rectTransform.anchorMin = new Vector2(0.5f, 0f);
            ring.rectTransform.anchorMax = new Vector2(0.5f, 1f);
            ring.rectTransform.sizeDelta = new Vector2(1000f, 0f);
            var fit = ring.gameObject.AddComponent<AspectRatioFitter>();
            fit.aspectMode = AspectRatioFitter.AspectMode.HeightControlsWidth;
            fit.aspectRatio = 1f;
            foreach (int side in new[] { -1, 1 })
            {
                var bar = Img("Side", ring.transform, _white, Color.black);
                bar.raycastTarget = false;
                bar.rectTransform.anchorMin = new Vector2(side < 0 ? 0f : 1f, 0f);
                bar.rectTransform.anchorMax = new Vector2(side < 0 ? 0f : 1f, 1f);
                bar.rectTransform.pivot = new Vector2(side < 0 ? 1f : 0f, 0.5f);
                bar.rectTransform.anchoredPosition = Vector2.zero;
                bar.rectTransform.sizeDelta = new Vector2(4000f, 0f);
            }
            _vignette.SetActive(false);

            // zoom slider: right edge, above the AIM button
            var right = new Vector2(1f, 0.5f);
            var track = Img("ZoomSlider", _safe, _white, new Color(0.04f, 0.05f, 0.08f, 0.55f));
            IconFactory.Round(track, 1.3f);
            Place(track.rectTransform, right, right, new Vector2(1f, 0.5f), new Vector2(-24, 150), new Vector2(64, 340));
            _sliderRoot = track.gameObject;
            var line = Img("Line", track.transform, _white, new Color(1f, 1f, 1f, 0.5f));
            line.raycastTarget = false;
            line.rectTransform.anchorMin = new Vector2(0.5f, 0.06f); line.rectTransform.anchorMax = new Vector2(0.5f, 0.94f);
            line.rectTransform.sizeDelta = new Vector2(4f, 0f);
            var handle = Img("Handle", track.transform, _circle, new Color(0.25f, 0.9f, 0.85f, 1f));
            handle.raycastTarget = false;
            handle.rectTransform.sizeDelta = new Vector2(52, 52);
            _slider = track.gameObject.AddComponent<ZoomSlider>();
            _slider.Handle = handle.rectTransform;
            _slider.SetValue(1f, false);
            _slider.Changed += v => { float z = ScopeZoom; ShowZoom(z); ZoomChanged?.Invoke(z); };
            var plus = Txt("Max", track.transform, "+", 30, TextAnchor.LowerCenter, FontStyle.Bold);
            Place(plus.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0f), new Vector2(0, 4), new Vector2(60, 34));
            _zoomText = Txt("Zoom", track.transform, "1.0x", 26, TextAnchor.UpperCenter, FontStyle.Bold);
            Place(_zoomText.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0, -6), new Vector2(90, 32));
            _sliderRoot.SetActive(false);
        }

        /// <summary>Transparent disc in the middle, solid outside, soft edge: the look through a scope.</summary>
        static Sprite MakeVignette(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[size * size];
            float r = size / 2f;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r)) / r;   // 0 centre .. 1 edge
                    float a = Mathf.Clamp01((d - 0.9f) / 0.06f);
                    if (d > 0.88f && d < 0.905f) a = 1f;   // thin dark rim
                    px[y * size + x] = new Color32(0, 0, 0, (byte)(a * 255f));
                }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        // ---------------------------------------------------------------- player list

        void BuildPlayerList()
        {
            _listRoot = new GameObject("PlayerList", typeof(RectTransform)).GetComponent<RectTransform>();
            _listRoot.SetParent(_safe, false);
            Place(_listRoot, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(24, -18), new Vector2(440, 40 + ListMax * 46));

            _listHeader = Txt("Header", _listRoot, "PLAYERS", 22, TextAnchor.MiddleLeft, FontStyle.Bold);
            _listHeader.supportRichText = true;
            Place(_listHeader.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(6, 0), new Vector2(430, 34));

            for (int i = 0; i < ListMax; i++)
            {
                var bg = Img("Row" + i, _listRoot, _white, new Color(0, 0, 0, 0.45f));
                IconFactory.Round(bg, 0.7f);
                bg.raycastTarget = false;
                Place(bg.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -38 - i * 46), new Vector2(440, 42));

                var dot = Img("Dot", bg.transform, _circle, Color.green);
                dot.raycastTarget = false;
                Place(dot.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(12, 0), new Vector2(18, 18));

                var name = Txt("Name", bg.transform, "", 24, TextAnchor.MiddleLeft, FontStyle.Bold);
                name.supportRichText = true;
                Place(name.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(40, 0), new Vector2(220, 40));
                var info = Txt("Info", bg.transform, "", 22, TextAnchor.MiddleRight, FontStyle.Bold);
                info.supportRichText = true;
                Place(info.rectTransform, new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(-12, 0), new Vector2(200, 40));

                _rowBg[i] = bg; _rowDot[i] = dot; _rowName[i] = name; _rowInfo[i] = info;
                bg.gameObject.SetActive(false);
            }
            _listHeader.text = "PLAYERS";
        }

        // ---------------------------------------------------------------- settings

        void LoadSettings()
        {
            _crossStyle = Mathf.Clamp(PlayerPrefs.GetInt(SetPrefix + "cross", 0), 0, CrossNames.Length - 1);
            _crossColor = Mathf.Clamp(PlayerPrefs.GetInt(SetPrefix + "crosscolor", 0), 0, CrossColors.Length - 1);
            _btnOpacity = Mathf.Clamp(PlayerPrefs.GetFloat(SetPrefix + "opacity", 0.85f), 0.2f, 1f);
            _volume = Mathf.Clamp01(PlayerPrefs.GetFloat(SetPrefix + "volume", 0.8f));
            _vibration = PlayerPrefs.GetInt(SetPrefix + "vibration", 1) == 1;
#if RWS_RELEASE
            _showDebug = false;   // store builds never show the developer text
#else
            _showDebug = PlayerPrefs.GetInt(SetPrefix + "debug", 0) == 1;
#endif
        }

        void SaveSettings()
        {
            PlayerPrefs.SetInt(SetPrefix + "cross", _crossStyle);
            PlayerPrefs.SetInt(SetPrefix + "crosscolor", _crossColor);
            PlayerPrefs.SetFloat(SetPrefix + "opacity", _btnOpacity);
            PlayerPrefs.SetFloat(SetPrefix + "volume", _volume);
            PlayerPrefs.SetInt(SetPrefix + "vibration", _vibration ? 1 : 0);
            PlayerPrefs.SetInt(SetPrefix + "debug", _showDebug ? 1 : 0);
            PlayerPrefs.Save();
        }

        /// <summary>Applies every setting to the HUD and refreshes the panel's values.</summary>
        void ApplySettings(bool save)
        {
            ApplyCrosshair();
            ApplyOpacity();
            _debug.gameObject.SetActive(_showDebug);
            _setCross.text = CrossNames[_crossStyle];
            _setColor.text = ColorNames[_crossColor];
            _setColor.color = CrossColors[_crossColor];
            _setOpacity.text = Mathf.RoundToInt(_btnOpacity * 100f) + " %";
            _setVolume.text = _volume <= 0.001f ? "MUTE" : Mathf.RoundToInt(_volume * 100f) + " %";
            _setVibration.text = _vibration ? "ON" : "OFF";
            if (_setDebug != null) _setDebug.text = _showDebug ? "ON" : "OFF";
            if (save) { SaveSettings(); SettingsChanged?.Invoke(); }
        }

        public void ShowSettings(bool on)
        {
            _settingsRoot.SetActive(on);
            if (!on) SaveSettings();
        }

        void BuildSettings()
        {
            _settingsRoot = new GameObject("Settings", typeof(RectTransform));
            _settingsRoot.transform.SetParent(transform, false);
            Stretch(_settingsRoot.GetComponent<RectTransform>());

            var dim = Img("Dim", _settingsRoot.transform, _white, new Color(0, 0, 0, 0.55f));
            dim.raycastTarget = true;   // swallow touches so nothing behind fires
            Stretch(dim.rectTransform);

            var panelEdge = Img("PanelEdge", _settingsRoot.transform, _white, Ds.DialogLine);
            IconFactory.Round(panelEdge, 1.4f);
            panelEdge.raycastTarget = false;
            Place(panelEdge.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1124, 864));
            var panel = Img("Panel", _settingsRoot.transform, _white, Ds.DialogBg);
            IconFactory.Round(panel, 1.4f);
            panel.raycastTarget = true;
            Place(panel.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1120, 860));
            var pt = panel.transform;

            var title = Txt("Title", pt, "SETTINGS", 44, TextAnchor.MiddleCenter, FontStyle.Bold);
            TextButton("Leave", "LEAVE MATCH", pt, new Vector2(0, 1), new Vector2(0, 1), new Vector2(24, -22), new Vector2(250, 66),
                Ds.KickBg, 24, () => { ShowSettings(false); LeavePressed?.Invoke(); });
            Place(title.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -24), new Vector2(800, 60));

            float y = -120f;
            _setCross = Stepper(pt, "CROSSHAIR", y, d => { _crossStyle = (_crossStyle + d + CrossNames.Length) % CrossNames.Length; ApplySettings(true); }); y -= 96f;
            _setColor = Stepper(pt, "CROSSHAIR COLOUR", y, d => { _crossColor = (_crossColor + d + CrossColors.Length) % CrossColors.Length; ApplySettings(true); }); y -= 96f;
            _setOpacity = Stepper(pt, "BUTTON OPACITY", y, d => { _btnOpacity = Mathf.Clamp(Mathf.Round((_btnOpacity + d * 0.1f) * 10f) / 10f, 0.2f, 1f); ApplySettings(true); }); y -= 96f;
            _setVolume = Stepper(pt, "SOUND VOLUME", y, d => { _volume = Mathf.Clamp01(Mathf.Round((_volume + d * 0.1f) * 10f) / 10f); ApplySettings(true); }); y -= 96f;
            _setVibration = Stepper(pt, "VIBRATION", y, d => { _vibration = !_vibration; ApplySettings(true); }); y -= 96f;
#if !RWS_RELEASE
            _setDebug = Stepper(pt, "DEBUG INFO", y, d => { _showDebug = !_showDebug; ApplySettings(true); });
#endif
            y -= 110f;

            var bottom = new Vector2(0.5f, 0f);
            TextButton("EditLayout", "EDIT BUTTON LAYOUT", pt, bottom, bottom, new Vector2(-230, 36), new Vector2(420, 84),
                Ds.ButtonBg, 28, () => { ShowSettings(false); SetEditing(true); });
            TextButton("Close", "CLOSE", pt, bottom, bottom, new Vector2(230, 36), new Vector2(420, 84),
                Ds.Lime, 30, () => ShowSettings(false));

            _settingsRoot.SetActive(false);
        }

        /// <summary>One settings row: label on the left, [ < ] value [ > ] on the right. Returns the value text.</summary>
        Text Stepper(Transform parent, string label, float y, Action<int> step)
        {
            var top = new Vector2(0.5f, 1f);
            var l = Txt(label + "_label", parent, label, 26, TextAnchor.MiddleLeft, FontStyle.Bold);
            l.color = Ds.Muted; MonoTag(l);
            Place(l.rectTransform, top, top, new Vector2(0.5f, 0.5f), new Vector2(-250, y), new Vector2(520, 70));

            var grey = Ds.ButtonBg;
            TextButton(label + "_minus", "<", parent, top, new Vector2(0.5f, 0.5f), new Vector2(110, y), new Vector2(90, 74), grey, 40, () => step(-1));
            TextButton(label + "_plus", ">", parent, top, new Vector2(0.5f, 0.5f), new Vector2(470, y), new Vector2(90, 74), grey, 40, () => step(1));
            var v = Txt(label + "_value", parent, "", 30, TextAnchor.MiddleCenter, FontStyle.Bold);
            v.color = Ds.Lime;
            Place(v.rectTransform, top, top, new Vector2(0.5f, 0.5f), new Vector2(290, y), new Vector2(260, 70));
            return v;
        }

        /// <summary>Rectangular button reacting on touch-down.</summary>
        GameObject TextButton(string name, string label, Transform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size,
                              Color color, int fontSize, Action onDown)
        {
            var img = Img(name, parent, _white, color);
            IconFactory.Round(img, size.y < 70f ? 0.7f : 1f);
            var line = img.gameObject.AddComponent<Outline>();
            line.effectDistance = new Vector2(2f, -2f);
            line.effectColor = color == Ds.Lime ? Ds.Lime : color == Ds.KickBg ? Ds.KickLine : Ds.H("45524f");
            Place(img.rectTransform, anchor, anchor, pivot, pos, size);
            var hold = img.gameObject.AddComponent<HoldButton>();
            hold.Down += () => Clicked?.Invoke();
            hold.Down += onDown;

            var txt = Txt(name + "_txt", img.transform, label, fontSize, TextAnchor.MiddleCenter, FontStyle.Bold);
            txt.color = color == Ds.Lime ? Ds.OnLime : color == Ds.KickBg ? Ds.KickText : Ds.Ink;
            if (color == Ds.Lime) { var o = txt.GetComponent<Outline>(); if (o != null) o.enabled = false; }
            Stretch(txt.rectTransform);
            return img.gameObject;
        }

        void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null) return;
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
#if ENABLE_INPUT_SYSTEM
            var module = es.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
            module.AssignDefaultActions(); // a module created in code has no touch/pointer actions until this
#else
            es.AddComponent<StandaloneInputModule>();
#endif
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>Framed horizontal bar with a centred text label. Returns the fill image.</summary>
        Image Bar(string name, Vector2 anchor, Vector2 pos, Vector2 size, Color fillColor, out Text label, int fontSize)
        {
            var frame = Img(name + "_frame", _safe, _white, Ds.Line);
            IconFactory.Round(frame, 0.35f);
            frame.raycastTarget = false;
            Place(frame.rectTransform, anchor, anchor, new Vector2(anchor.x, 0f), pos, size);

            var back = Img(name + "_back", frame.transform, _white, new Color(Ds.Bg.r, Ds.Bg.g, Ds.Bg.b, 0.92f));
            IconFactory.Round(back, 0.3f);
            back.raycastTarget = false;
            Stretch(back.rectTransform);
            back.rectTransform.offsetMin = new Vector2(2, 2);
            back.rectTransform.offsetMax = new Vector2(-2, -2);

            var fill = Img(name + "_fill", back.transform, _white, fillColor);
            fill.raycastTarget = false;
            fill.type = Image.Type.Filled;
            fill.fillMethod = Image.FillMethod.Horizontal;
            fill.fillOrigin = 0;
            Stretch(fill.rectTransform);
            fill.rectTransform.offsetMin = new Vector2(3, 3);
            fill.rectTransform.offsetMax = new Vector2(-3, -3);

            label = Txt(name + "_label", back.transform, "", fontSize, TextAnchor.MiddleCenter, FontStyle.Bold);
            Stretch(label.rectTransform);
            return fill;
        }

        Graphic Mark(string name, Vector2 pos, Vector2 size, Color color)
        {
            var img = Img(name, _safe, _white, color);
            img.raycastTarget = false;
            Place(img.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, size);
            return img;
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

        /// <summary>The small spaced-out mono caption style of the Figma file (ARMOR, PLAYER, KILLS ...).</summary>
        static Text MonoTag(Text t)
        {
            t.font = Ds.Mono;
            // the letter spacing must run before the outline copies the glyphs, so the outline is re-added after it
            var outline = t.GetComponent<Outline>();
            if (outline != null) outline.enabled = false;
            t.gameObject.AddComponent<LetterSpacing>().Spacing = 0.08f * t.fontSize;
            var o2 = t.gameObject.AddComponent<Outline>();
            o2.effectColor = new Color(Ds.Bg.r, Ds.Bg.g, Ds.Bg.b, 0.85f);
            o2.effectDistance = new Vector2(1.2f, -1.2f);
            return t;
        }

        Text Txt(string name, Transform parent, string text, int size, TextAnchor align, FontStyle style)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            bool bold = style == FontStyle.Bold;
            t.font = bold ? (size >= 44 ? Ds.Grotesk : Ds.InterBold) : Ds.Inter;
            t.text = text;
            t.fontSize = size;
            t.fontStyle = FontStyle.Normal;   // the bold weight is its own font file (no fake bold)
            t.alignment = align;
            t.color = Ds.Ink;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = new Color(Ds.Bg.r, Ds.Bg.g, Ds.Bg.b, 0.85f);   // keeps text readable over the camera picture
            outline.effectDistance = new Vector2(1.2f, -1.2f);
            return t;
        }

        static void Place(RectTransform rt, Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        /// <summary>White square (ringThickness 0) or anti-aliased circle / ring sprite generated in code.</summary>
        static Sprite MakeSprite(int size, float ringThickness)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
            var px = new Color32[size * size];
            float r = size / 2f;
            bool square = size <= 4;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float a = 1f;
                    if (!square)
                    {
                        float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r));
                        a = Mathf.Clamp01(r - d);
                        if (ringThickness > 0f) a *= Mathf.Clamp01(d - r * (1f - ringThickness));
                    }
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }
    }
}
