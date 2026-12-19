using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using RWS.Audio;
using RWS.CameraIO;
using RWS.Combat;
using RWS.Net;
using RWS.Pose;
using RWS.UI;

namespace RWS.Game
{
    public enum PlayMode
    {
        /// <summary>Solo test: shots land on a local training dummy. No network needed.</summary>
        SoloTest,
        /// <summary>Two phones through the relay server (iPhone and Android can mix).</summary>
        Online
    }

    /// <summary>
    /// Add this ONE component to any GameObject in the scene (next to the AR Session / XR Origin).
    /// It builds the HUD and wires camera -> pose -> shot -> network -> damage -> HUD.
    /// </summary>
    public class GameBootstrap : MonoBehaviour
    {
        [Header("Mode")]
        public PlayMode mode = PlayMode.SoloTest;
        [Tooltip("Relay server, e.g. ws://192.168.1.20:8080 (your laptop's Wi-Fi IP).")]
        public string serverUrl = "ws://192.168.1.20:8080";
        public string room = "ARENA1";

        [Header("Pose detection")]
        [Tooltip("ON: fake walking target (editor / solo test). OFF: real MediaPipe pose detection on the camera feed.")]
        public bool useMockPose = true;
        [Tooltip("pose_landmarker_lite.task renamed to pose_landmarker_lite.bytes and placed in Assets/.")]
        public TextAsset poseModel;
        [Tooltip("efficientdet_lite0.tflite renamed to efficientdet_lite0.bytes: finds phones, so only a person holding one can be hit.")]
        public TextAsset phoneModel;
        [Tooltip("pose_landmarker_full: more precise body points, used only while scanning a player")]
        public TextAsset poseModelFull;
        [Tooltip("Mock target stands behind a table: legs/hips/arms are hidden.")]
        public bool mockHideLegs;

        // runtime
        string _myId;
        PlayerState _self;
        PlayerState _opponent;   // the training dummy in SoloTest

        /// <summary>Everything this phone knows about another player.</summary>
        sealed class Remote
        {
            public string Id;
            public int Number;
            public string Name = "";
            public bool Marked;       // marked themselves ready (lobby)
            public bool Synced;       // their phone holds every scan of the room
            public PlayerState State;
            public Vector3? Pos;      // phone position in the shared frame (as last received)
            public float PosTime;
            public Vector3 Vel;       // smoothed walking velocity, metres per second

            /// <summary>Where that phone is at time t: the last report moved along their velocity (at most 0.4 s ahead).</summary>
            public Vector3 PosAt(float realtime)
            {
                float ahead = Mathf.Clamp(realtime - PosRealTime, 0f, 0.4f);
                return Pos.Value + Vel * ahead;
            }
            public float PosRealTime;
            public float Trim;             // self-calibrated: degrees to turn my view of this player (heading mismatch between our two frames)
            public int TrimSamples;
            public int Kills;
            public int Deaths;
        }

        readonly Dictionary<string, Remote> _remotes = new Dictionary<string, Remote>();
        readonly List<PlayerPos> _candidates = new List<PlayerPos>();

        // Buddy scan: every phone keeps every player's clothing look (front/back views), so any phone can tell who it is aiming at.
        // Position sharing (sync, radar, calibration) is switched off: identity comes from the look, not from coordinates.
        const bool UseCoordinates = false;

        // ---- scope
        AimZoom _aimZoom;
        float _zoom = 1f;            // current scope zoom (1 = none)
        int _lastWeaponId = -1;
        const float CropZoom = 1.4f;   // from this zoom on, detection runs on the zoomed part of the full-resolution image

        // ---- lobby (before the battle): name, mode, room code, scanning, admin start
        LobbyController _lobby;
        bool _inMatch, _creating, _awaitingRoster, _expectDisconnect, _mySynced, _myMarked;
        (bool marked, bool synced)? _myReadySent;
        string _roomCode = "", _myName = "", _joinError;
        float _connectStarted;
        int _createTries;
        readonly HashSet<string> _ownScans = new HashSet<string>();   // players THIS phone has scanned (its own camera)
        readonly Dictionary<string, string> _scannedBy = new Dictionary<string, string>();   // player -> name of who scanned them

        // ---- my saved scan: reused in later matches for 12 hours (clothes are usually different the next day)
        const string MyLookPref = "rws.mylook";
        const int LookVersion = 4;            // chest/stomach/legs/head, 16 hues + 4 greys, 4 sides
        const double SavedScanHours = 12.0;
        bool _savedLookSent;
        // looks this phone learned itself from confident hits: its own camera's view of each player, on top of the shared scan
        readonly Dictionary<string, List<LookView>> _learned = new Dictionary<string, List<LookView>>();
        const int LearnedMax = 4;
        const string CodeChars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // no 0/O or 1/I mix-ups
        readonly Dictionary<string, List<LookView>> _looks = new Dictionary<string, List<LookView>>();
        Coroutine _scanRoutine;
        int _rescanCursor;
        int _lookFrame = -1;
        CameraFrame _lookFrameData;
        bool _lookFrameOk;
        Vector4 _lookRegion;
        readonly PlayerTracker _tracker = new PlayerTracker();   // who is who, worked out ~15 times a second
        int _poseSeq;
        float _poseLatencyMs, _identifyMs;
        const float MatchScore = 0.80f;      // a phone holder must look at least this much like a scanned player
        const float FarMatchScore = 0.87f;   // stricter when no phone is visible (far away)
        const float MatchMargin = 0.08f;     // and clearly more like that player than like anyone else

        // my own camera pose over the last second, so a shot is judged with the pose of the frame that was analysed
        struct PoseSample { public float T; public Vector3 Pos; public Quaternion Rot; }
        readonly PoseSample[] _poseHist = new PoseSample[90];
        int _poseHead, _poseCount;

        void RecordPose()
        {
            if (_camT == null) return;
            _poseHist[_poseHead] = new PoseSample { T = Time.realtimeSinceStartup, Pos = _camT.position, Rot = _camT.rotation };
            _poseHead = (_poseHead + 1) % _poseHist.Length;
            _poseCount = Mathf.Min(_poseCount + 1, _poseHist.Length);
        }

        /// <summary>My camera pose at a past time (interpolated between the two nearest samples).</summary>
        bool PoseAt(float t, out Vector3 pos, out Quaternion rot)
        {
            pos = default; rot = Quaternion.identity;
            if (_camT == null) return false;
            if (_poseCount < 2) { pos = _camT.position; rot = _camT.rotation; return true; }

            PoseSample newer = _poseHist[(_poseHead - 1 + _poseHist.Length) % _poseHist.Length];
            if (t >= newer.T) { pos = newer.Pos; rot = newer.Rot; return true; }
            for (int i = 2; i <= _poseCount; i++)
            {
                PoseSample older = _poseHist[(_poseHead - i + _poseHist.Length * 2) % _poseHist.Length];
                if (t >= older.T)
                {
                    float k = newer.T > older.T ? (t - older.T) / (newer.T - older.T) : 0f;
                    pos = Vector3.Lerp(older.Pos, newer.Pos, k);
                    rot = Quaternion.Slerp(older.Rot, newer.Rot, k);
                    return true;
                }
                newer = older;
            }
            pos = newer.Pos; rot = newer.Rot;   // older than we remember: the oldest we have
            return true;
        }
        int _myNumber;
        string _adminId = "";
        int _myKills, _myDeaths;

        // ---- rounds: 5 minutes, then the leaderboard; the admin starts the next one
        const float RoundSeconds = LocalRoomHost.RoundSeconds;
        // joined while a round is being played: wait in the room (get scanned) and join the next round
        bool _roundRunningInRoom;
        float _roundLeftAt, _roundLeftSeen, _nextLobbyTick;
        float _roundEnd;
        bool _roundOver;
        int _lastTick = -1;
        string _lastTargetId = "";
        Coroutine _syncRoutine;
        bool IsAdmin => !string.IsNullOrEmpty(_adminId) && _adminId == _myId;
        ShotController _shots;
        HitValidator _validator;
        NetBus _bus;
        INetTransport _transport;
        LanTransport _lan;
        LocalRoomHost _host;   // runs only on the admin's phone

        // ---- portrait scanning: the phone is held upright; frames are sharper and turned upright for the body detector
        bool _portraitScan;
        bool _rotCW = true;      // which way to turn the camera image (fixed automatically if the person comes out upside down)
        int _noPersonStreak;
        const int ScanWidth = 720;
        string _netInfo = "";  // this phone's address and the room's address, shown while joining and in the room
        readonly List<System.Net.IPAddress> _hostTries = new List<System.Net.IPAddress>();
        int _hostTry;
        readonly HashSet<string> _unreachable = new HashSet<string>();   // addresses that answered "no route to host"
        float _lastAttempt;
        bool _hostPaused;
        DateTime _pausedAt;
        HudController _hud;
        SfxPlayer _sfx;
        IPoseProvider _pose;
        MockPoseProvider _mock;
        CameraFrameGrabber _grabber;
        bool _respawning;
        IPhoneProvider _phones;
        readonly SharedFrame _frame = new SharedFrame();
        Transform _camT;
        float _nextPing, _nextDebug, _nextFov, _nextCal;
        readonly List<RadarDot> _radarDots = new List<RadarDot>();
        string _lastShotInfo = "-";
        static string FormatXZ(Vector3 v) { return v.x.ToString("0.0") + "," + v.z.ToString("0.0"); }
#if RWS_MEDIAPIPE
        PhoneDetector _phoneDetector;
#endif
        bool _usingRealPose;
#if RWS_MEDIAPIPE
        MediaPipePoseProvider _mediaPipe;
        MediaPipePoseProvider _mediaPipeScan;   // the full (more precise, slower) body model, created for the first scan
#endif

        void Start()
        {
            Screen.orientation = ScreenOrientation.LandscapeLeft;   // the game is played in landscape; only scanning is upright
            Application.targetFrameRate = 60;
            Screen.orientation = ScreenOrientation.LandscapeLeft;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;

            _myId = Guid.NewGuid().ToString("N").Substring(0, 8);
            _validator = new HitValidator();

            _self = new PlayerState(WeaponRegistry.Rifle);
            LobbyController.SavedLoadout(out int loadA, out int loadB);
            _self.SetLoadout(loadA, loadB);
            _opponent = new PlayerState(WeaponRegistry.Rifle);

            // --- camera + pose
            var cam = FindFirstObjectByType<ARCameraManager>();
            if (cam != null) _grabber = new CameraFrameGrabber(cam);
#if UNITY_ANDROID
            // ARCore's default CPU image is only 640x480: a phone in someone's hands is a few pixels. Ask for a bigger one.
            if (cam != null) StartCoroutine(RaiseCameraResolution(cam));
#endif
            else Debug.LogWarning("[RWS] No ARCameraManager in the scene. Add an XR Origin (Mobile AR) for the camera view.");

            _mock = new MockPoseProvider();
            _pose = _mock;
            if (!useMockPose)
            {
                var real = CreateRealPose();
                if (real != null)
                {
                    _pose = real;
                    _usingRealPose = true;
                }
            }

            _camT = cam != null ? cam.transform : (Camera.main != null ? Camera.main.transform : null);
            // The AR Input Manager starts the device-pose (position tracking) subsystem; without it the camera never moves.
            if (FindFirstObjectByType<ARInputManager>() == null)
            {
                var sess = FindFirstObjectByType<ARSession>();
                (sess != null ? sess.gameObject : gameObject).AddComponent<ARInputManager>();
            }
            // The pose driver moves the camera with the phone (position AND rotation). Without it the camera stays at the origin,
            // every phone thinks it never moves, and no coordinate ever changes. This is the supported setup from AR Foundation.
            if (cam != null && cam.GetComponent<UnityEngine.InputSystem.XR.TrackedPoseDriver>() == null)
            {
                var driver = cam.gameObject.AddComponent<UnityEngine.InputSystem.XR.TrackedPoseDriver>();
                driver.enabled = false;   // bind first, then enable, so the actions start with their bindings
                var posAction = new UnityEngine.InputSystem.InputAction("Position", binding: "<XRHMD>/centerEyePosition", expectedControlType: "Vector3");
                UnityEngine.InputSystem.InputActionSetupExtensions.AddBinding(posAction, "<HandheldARInputDevice>/devicePosition");
                var rotAction = new UnityEngine.InputSystem.InputAction("Rotation", binding: "<XRHMD>/centerEyeRotation", expectedControlType: "Quaternion");
                UnityEngine.InputSystem.InputActionSetupExtensions.AddBinding(rotAction, "<HandheldARInputDevice>/deviceRotation");
                driver.positionInput = new UnityEngine.InputSystem.InputActionProperty(posAction);
                driver.rotationInput = new UnityEngine.InputSystem.InputActionProperty(rotAction);
                driver.enabled = true;
            }

            // --- phone detector: only a person holding a phone can be hit (needs real pose detection)
#if RWS_MEDIAPIPE
            if (_usingRealPose && phoneModel != null)
            {
                try
                {
                    _phoneDetector = new PhoneDetector(phoneModel.bytes);
                    _phones = _phoneDetector;
                }
                catch (Exception e)
                {
                    Debug.LogError("[RWS] Phone detector failed to start, anyone can be hit: " + e);
                }
            }
#endif

            // --- HUD
            _sfx = SfxPlayer.Create();
            _hud = HudController.Create();
            _hud.Clicked += _sfx.Click;
            _hud.SettingsChanged += ApplyAudioSettings;
            ApplyAudioSettings();

            // AIM button: tap to look through the weapon's scope; adjustable scopes take their zoom from the slider
            if (cam != null) _aimZoom = cam.gameObject.AddComponent<AimZoom>();
            _hud.AimChanged += _ => ApplyZoom();
            _hud.ZoomChanged += _ => ApplyZoom();
            _hud.FirePressed += () => { if (!_roundOver) _shots.Fire(); };
            _hud.PlayAgainPressed += () =>
            {
                if (!IsAdmin || _bus == null) return;
                if (!AllScanned(out string who)) { _hud.ShowBanner("Scan " + who + " first", 2.5f); return; }
                _bus.Send(MsgType.Start, new StartMsg());
            };
            _hud.ResultsScanPressed += OnScanPressed;
            _hud.ReloadPressed += () => _shots.StartReload();
            _hud.SwapPressed += () =>
            {
                _shots.CancelReload();
                _self.Swap(_self.NextOwned());
                _hud.SetAiming(false);
            };

            // --- shooting
            _shots = new ShotController
            {
                Pose = _pose,
                Self = _self,
                SelfId = _myId,
                TargetId = mode == PlayMode.SoloTest ? "dummy" : "",
                HorizontalFovDeg = _grabber != null ? _grabber.HorizontalFovDeg : 65f,
                Phones = _phones
            };
            if (mode == PlayMode.Online)
            {
                // a held phone belongs to the player whose position matches it; every other phone is an NPC
                // a person holding a phone is a player only if their clothes match that player's scan; anyone else is an NPC
                _shots.PhoneCheck = (PosePerson person, PhoneBox box, float t, out string who) => IdentifyByLook(person, MatchScore, out who);
                _shots.PersonCheck = (PosePerson person, float t, out string who) => IdentifyByLook(person, FarMatchScore, out who);
            }
            _shots.Rejected += reason =>
            {
                _lastShotInfo = reason;
                int bar = reason.IndexOf(" | ");
                // a shot that does not count shows nothing (only the debug line, if switched on, says why)
            };
            _hud.SyncPressed += OnScanPressed;

            _hud.SetSyncVisible(false);   // only the admin gets the button; shown once the roster says so
            _shots.Claim += OnLocalClaim;
            _shots.Fired += () =>
            {
                _sfx.Shot();
                if (_self.Weapon.fireInterval >= 0.9f && _self.Mag > 0) StartCoroutine(BoltSoundSoon());   // sniper: work the bolt
            };
            _shots.ReloadStarted += () => _sfx.Reload();   // the magazine bar shows the reload
            _shots.DryFired += () => _sfx.Dry();

            _self.Changed += RefreshHud;
            _self.Regenerated += SendState;
            _self.Died += OnSelfDied;
            _opponent.Changed += RefreshHud;

            // --- network
            if (mode == PlayMode.Online)
            {
                // the room is hosted on the admin's own phone; players join over the same Wi-Fi or the admin's hotspot
                _lan = new LanTransport();
                _transport = _lan;
                _host = new LocalRoomHost();
                _bus = new NetBus(_transport);
                _bus.RosterReceived += OnRoster;
                _bus.HitClaimReceived += OnRemoteClaim;
                _bus.HitResultReceived += OnHitResult;
                _bus.StateReceived += OnState;
                _bus.SyncReceived += OnSyncReceived;
                _bus.PosReceived += OnPosReceived;
                _bus.LookReceived += OnLookReceived;
                _bus.StartReceived += OnStartReceived;
                _bus.ErrorReceived += OnJoinError;
                _transport.ConnectionChanged += OnConnectionChanged;

                // nothing connects yet: the lobby asks for a name and a room first
                _lobby = LobbyController.Create();
                _lobby.Clicked += _sfx.Click;
                _lobby.CreatePressed += name => { _createTries = 0; JoinRoom(name, NewCode(), true); };
                _lobby.JoinPressed += (name, code) => JoinRoom(name, code, false);
                _lobby.ScanPlayerPressed += id => { if (_remotes.TryGetValue(id, out var r)) StartScan(r); };
                _lobby.ScanCancelled += CancelScan;
                _lobby.StartPressed += OnStartPressed;
                _lobby.LeavePressed += LeaveRoom;
                _lobby.ClearScanPressed += () =>
                {
                    ClearMyLook();
                    _lobby.SetMyScan(null);
                    _lobby.ShowHome("Your saved scan is cleared. Get scanned again in the next room");
                };
                _lobby.HomeShown += () => _lobby.SetMyScan(MyScanStatus());
                _lobby.ReadyToggled += marked => { _myMarked = marked; SendReadyIfChanged(); RefreshLobby(); };
                _lobby.KickPressed += id => { if (IsAdmin && _bus != null) _bus.Send(MsgType.Kick, new KickMsg { id = id }); };
                _lobby.CopyCodePressed += () => { GUIUtility.systemCopyBuffer = _roomCode; _lobby.Toast("Room code copied"); };
                _lobby.LoadoutClosedToRoom += RefreshLobby;
                _hud.LeavePressed += LeaveRoom;
                _hud.gameObject.SetActive(false);
                // the lobby opens on the splash screen (Enter game -> dashboard)
                LanAddress.AskLocalNetworkPermission(LanAddress.Find(out _));   // iOS: "allow local network?" now, not mid-join
            }
            else
            {
                _hud.SetStatus(_usingRealPose
                    ? "SOLO TEST (real pose): point at a person and shoot; zones come from the camera"
                    : "SOLO TEST (fake target): shoot the walking target (head = critical)");
            }

            RefreshHud();
        }

        void Update()
        {
            _transport?.Poll();
            // keep retrying for a while: the very first try often fails while iOS shows its local network question
            if (_awaitingRoster && _lan != null && !_lan.IsConnected && !_lan.Busy && Time.unscaledTime - _lastAttempt > 1.5f
                && Time.unscaledTime - _connectStarted < 14f)
            {
                _lastAttempt = Time.unscaledTime;
                if (_lan.LastError != null && _lan.LastError.Contains("cannot be reached")) _unreachable.Add(_lan.Host);
                if (!_creating && _hostTries.Count > 1)
                {
                    _hostTry = (_hostTry + 1) % _hostTries.Count;   // try the next place the room could be
                    _lan.Host = _hostTries[_hostTry].ToString();
                    _netInfo = _netInfo.Split(new[] { ", room at" }, StringSplitOptions.None)[0] + ", room at " + _lan.Host;
                }
                _lobby.ShowBusy((_creating ? "Opening room " : "Joining room ") + _roomCode + " ...\n<size=24>" + _netInfo
                                + (_lan.LastError != null ? "\nlast try: " + _lan.LastError : "") + "</size>");
                _transport.Connect(_roomCode, _myId);
            }
            if (_awaitingRoster && Time.unscaledTime - _connectStarted > 15f)
            {
                _awaitingRoster = false;
                _expectDisconnect = true;
                _transport.Disconnect();
                StopHosting();
                string why = _lan != null && _lan.LastError != null ? " (" + _lan.LastError + ")" : "";
                bool blocked = !_creating && _hostTries.Count > 0 && _unreachable.Contains(_hostTries[0].ToString());
                _lobby.ShowHome(_joinError ?? (_creating
                    ? "Could not open the room on this phone" + why + ". Try again"
                    : blocked
                        ? "This Wi-Fi does not let phones reach each other (the router blocks it). Use the admin's phone hotspot instead, or switch off \"AP / client isolation\" in the router"
                        : "Could not reach room " + _roomCode + why + ". Be on the admin's Wi-Fi or hotspot; on iPhone allow Local Network in Settings > RealStrike"));
            }
            _self?.Tick(Time.deltaTime);
            RecordPose();
            if (_grabber != null && _shots != null && Time.unscaledTime >= _nextFov)
            {
                _nextFov = Time.unscaledTime + 1f;   // the lens data is only available once the camera runs; keep it fresh
                _shots.HorizontalFovDeg = _grabber.HorizontalFovDeg;
            }
            if (mode == PlayMode.Online && _camT != null && _hud.DebugOn && Time.unscaledTime >= _nextDebug)
            {
                _nextDebug = Time.unscaledTime + 0.25f;
                _hud.SetRadar(false, 10f, 65f, null);
                _hud.SetDebug("looks: " + DescribeLooks() + "   tracking " + _tracker.Tracks.Count
                              + "   detect " + _poseLatencyMs.ToString("0") + " ms   identify " + _identifyMs.ToString("0.0") + " ms"
                              + "\nlast shot: " + _lastShotInfo);
            }
            if (UseCoordinates && mode == PlayMode.Online && _frame.Synced && Time.unscaledTime >= _nextCal)
            {
                _nextCal = Time.unscaledTime + 0.2f;
                AutoCalibrate();
            }
            if (UseCoordinates && _bus != null && _frame.Synced && _camT != null && _remotes.Count > 0 && Time.unscaledTime >= _nextPing)
            {
                _nextPing = Time.unscaledTime + 0.1f;   // 10 position updates a second
                Vector3 p = _frame.ToShared(_camT.position);
                _bus.Send(MsgType.Pos, new PosePing { playerId = _myId, x = p.x, y = p.y, z = p.z });
            }
            if (_shots != null)
            {
                _shots.Tick();
                _hud.SetReload(_shots.Reloading ? _shots.ReloadProgress : -1f);
                float bolt = _shots.BoltProgress;
                _hud.SetBolt(bolt < 0f ? -1f : 1f - bolt);   // the dark veil shrinks to nothing when the next shot is ready
            }
            _mock.HideLegs = mockHideLegs;
            FeedPoseDetector();
            ManagePower();
            TrackPlayers();
            UpdateRound();
            if (!_inMatch && _roundRunningInRoom && Time.unscaledTime >= _nextLobbyTick) { _nextLobbyTick = Time.unscaledTime + 1f; RefreshLobby(); }
            if (_hud != null && _inMatch && !_roundOver) ShowTags(); else _hud?.HideTags();
        }

        IPoseProvider CreateRealPose()
        {
#if RWS_MEDIAPIPE
            if (poseModel == null)
            {
                Debug.LogWarning("[RWS] Pose model missing: assign pose_landmarker_lite.bytes to GameBootstrap > Pose Model. Using the fake target.");
                return null;
            }
            if (_grabber == null)
            {
                Debug.LogWarning("[RWS] Real pose needs an AR camera (XR Origin). Using the fake target.");
                return null;
            }
            try
            {
                _mediaPipe = new MediaPipePoseProvider(poseModel.bytes, numPoses: 3);   // up to 3 people at once (side by side)
                return _mediaPipe;
            }
            catch (Exception e)
            {
                Debug.LogError("[RWS] MediaPipe failed to start, using the fake target: " + e);
                return null;
            }
#else
            Debug.LogWarning("[RWS] MediaPipe plugin not imported yet (RWS_MEDIAPIPE not defined). Using the fake target.");
            return null;
#endif
        }

        /// <summary>Real pose only: hand the newest camera frame to MediaPipe (throttled inside the provider).</summary>
#if UNITY_ANDROID
        /// <summary>Switches the AR camera to the largest configuration (up to 1920 wide) with the same shape as the current one.</summary>
        IEnumerator RaiseCameraResolution(ARCameraManager cam)
        {
            for (int i = 0; i < 300 && cam.subsystem == null; i++) yield return null;
            if (cam.subsystem == null) yield break;
            yield return new WaitForSeconds(1f);   // let the AR session start first

            try
            {
                var current = cam.currentConfiguration;
                if (!current.HasValue) yield break;
                float aspect = (float)current.Value.width / current.Value.height;

                UnityEngine.XR.ARSubsystems.XRCameraConfiguration? best = null;
                using (var configs = cam.GetConfigurations(Unity.Collections.Allocator.Temp))
                {
                    for (int i = 0; i < configs.Length; i++)
                    {
                        var c = configs[i];
                        if (c.width > 1920 || Mathf.Abs((float)c.width / c.height - aspect) > 0.02f) continue;
                        if (!best.HasValue || c.width * c.height > best.Value.width * best.Value.height) best = c;
                    }
                }
                if (best.HasValue && best.Value.width > current.Value.width)
                {
                    cam.currentConfiguration = best.Value;
                    Debug.Log("[RWS] Camera image " + current.Value.width + "x" + current.Value.height + " -> " + best.Value.width + "x" + best.Value.height);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[RWS] Could not raise the camera resolution: " + e.Message);
            }
        }
#endif

        float _smoothDt = 1f / 60f;

        // ---------------------------------------------------------------- battery
        const float IdleAfter = 3f;          // seconds without anybody in sight before detection relaxes
        const float CameraOffDelay = 4f;     // camera stays on this long after it stops being needed (quick scan -> lobby -> scan)
        float _lastActive;
        float _cameraNotNeededSince = -1f;
        bool _everTracked;                   // the camera permission has been dealt with and AR ran once
        int _appliedFps;
        ARSession _arSession;

        /// <summary>
        /// Saves battery without touching the detection or the match:
        /// - 60 fps only while a round is live; the menus, lobby, scan screen and leaderboard run at 30 fps;
        /// - the AR camera and motion tracking are switched off while nobody needs a picture (menus, lobby, leaderboard) and
        ///   switched on again at once for a scan or a round.
        /// </summary>
        void ManagePower()
        {
            bool live = mode != PlayMode.Online || (_inMatch && !_roundOver && !_portraitScan);
            int fps = live ? 60 : 30;
            if (fps != _appliedFps) { _appliedFps = fps; Application.targetFrameRate = fps; }

            if (_arSession == null) _arSession = FindFirstObjectByType<ARSession>();
            if (_arSession == null || mode != PlayMode.Online) return;
            if (!_everTracked)
            {
                if (ARSession.state == ARSessionState.SessionTracking) _everTracked = true;   // the first start also asks for the camera permission
                else return;
            }

            // marked ready = the round is about to start: warm the camera up so it is there at "FIGHT!"
            bool needCamera = (_inMatch && !_roundOver) || _portraitScan || _scanRoutine != null || (_myMarked && !_inMatch);
            if (needCamera)
            {
                _cameraNotNeededSince = -1f;
                if (!_arSession.enabled) { _arSession.enabled = true; Debug.Log("[RWS] camera on"); }
            }
            else if (_arSession.enabled)
            {
                if (_cameraNotNeededSince < 0f) _cameraNotNeededSince = Time.unscaledTime;
                else if (Time.unscaledTime - _cameraNotNeededSince > CameraOffDelay) { _arSession.enabled = false; Debug.Log("[RWS] camera off (idle)"); }
            }
        }

        void FeedPoseDetector()
        {
#if RWS_MEDIAPIPE
            if (_mediaPipe == null || _grabber == null) return;
            if (_portraitScan) return;   // the scan sends its own upright frames
            if (mode == PlayMode.Online && (!_inMatch || _roundOver)) return;   // lobby, menus, leaderboard: nothing to detect

            // If the frame rate drops, run the detectors less often instead of making the whole game stutter.
            _smoothDt = Mathf.Lerp(_smoothDt, Time.unscaledDeltaTime, 0.05f);
            float throttle = Mathf.Clamp(_smoothDt / (1f / 55f), 1f, 4f);

            // Nobody in sight for a few seconds and not aiming: look a little less often (full speed again the moment someone
            // appears or the player aims, so shots are judged exactly the same).
            if (_tracker.Tracks.Count > 0 || _hud.Aiming || _zoom > 1.05f) _lastActive = Time.unscaledTime;
            bool idle = Time.unscaledTime - _lastActive > IdleAfter;
            _mediaPipe.Throttle = throttle * (idle ? 1.5f : 1f);
            if (_phoneDetector != null) _phoneDetector.Throttle = throttle * (idle ? 2f : 1f);

            bool poseDue = _mediaPipe.Due;
            bool phoneDue = _phoneDetector != null && _phoneDetector.Due;
            if (!poseDue && !phoneDue) return;   // nothing needs a frame: skip the (expensive) camera image conversion

            // phone detection on a zoomed crop of the full-resolution image (only when there is a person to zoom on)
            bool phoneDone = false;
            if (phoneDue && _phoneDetector.WantsCrop && !_cropBroken)
            {
                AimedPersonCrop(_mediaPipe.GetAt(Time.realtimeSinceStartup - 0.05f), _mediaPipe.ImageAspect, out Vector2? center, out float side);
                if (center.HasValue) phoneDone = SubmitPhoneCrop(center.Value, side);
            }

            // scoped in: the body detector looks at the zoomed part of the full-resolution image (far people stay big enough)
            if (poseDue && _zoom >= CropZoom && !_cropBroken)
            {
                try
                {
                    if (_grabber.TryGrabRegion(0.5f, 0.5f, 1f / _zoom, 480, out var crop, out Vector4 rect)
                        && _mediaPipe.SubmitRegion(crop.Pixels, crop.Width, crop.Height, rect))
                        poseDue = false;
                }
                catch (Exception e)
                {
                    _cropBroken = true;
                    Debug.LogWarning("[RWS] Zoomed body detection unavailable, using whole frames: " + e.Message);
                }
            }

            if (poseDue || (phoneDue && !phoneDone))
            {
                if (_grabber.TryGrab(out var frame))
                {
                    if (poseDue) _mediaPipe.Submit(frame.Pixels, frame.Width, frame.Height);
                    if (phoneDue && !phoneDone) _phoneDetector.SubmitFull(frame.Pixels, frame.Width, frame.Height);
                }
            }
#endif
        }

        bool _cropBroken;   // this phone cannot convert a part of the camera image: use whole frames

#if RWS_MEDIAPIPE

        bool SubmitPhoneCrop(Vector2 center, float side)
        {
            try
            {
                if (_grabber.TryGrabRegion(center.x, center.y, side, 384, out var region, out Vector4 rect))
                    return _phoneDetector.SubmitRegion(region.Pixels, region.Width, rect);
            }
            catch (Exception e)
            {
                // some devices cannot convert a sub-region: fall back to whole-frame phone detection for the rest of the session
                _cropBroken = true;
                Debug.LogWarning("[RWS] Zoomed phone detection unavailable, using whole frames: " + e.Message);
            }
            return false;
        }

        /// <summary>
        /// Picks the person closest to the crosshair and returns a square crop (normalized centre, side as a fraction of the image width)
        /// around their hands and upper body: that is where the phone is, and zooming there makes it many times bigger for the detector.
        /// </summary>
        static void AimedPersonCrop(IReadOnlyList<PosePerson> people, float aspect, out Vector2? center, out float side)
        {
            center = null;
            side = 0f;
            if (people == null) return;

            float best = float.MaxValue;
            for (int i = 0; i < people.Count; i++)
            {
                var p = people[i];
                if (p.Points[Idx.LeftShoulder].Visibility < 0.3f || p.Points[Idx.RightShoulder].Visibility < 0.3f) continue;
                Vector2 ls = p.Points[Idx.LeftShoulder].Pos, rs = p.Points[Idx.RightShoulder].Pos;
                Vector2 chest = (ls + rs) * 0.5f;
                float d = Vector2.Distance(new Vector2(chest.x, chest.y * aspect), new Vector2(0.5f, 0.5f * aspect));
                if (d >= best) continue;
                best = d;

                // average of chest and any visible wrists
                Vector2 sum = chest; int n = 1;
                int[] wrists = { Idx.LeftWrist, Idx.RightWrist };
                for (int w = 0; w < wrists.Length; w++)
                    if (p.Points[wrists[w]].Visibility >= 0.3f) { sum += p.Points[wrists[w]].Pos; n++; }
                center = sum / n;
                side = Mathf.Clamp(Mathf.Abs(ls.x - rs.x) * 3.2f, 0.2f, 1f);
            }
        }
#endif

        // ---------------- shooting ----------------

        void OnLocalClaim(HitClaim claim)
        {
            if (mode == PlayMode.SoloTest)
            {
                // the dummy is "the victim": run the exact same validation path
                claim.targetId = "dummy";
                var result = _validator.Process(claim, _opponent);
                OnHitResult(result);
                if (!_opponent.IsAlive) StartCoroutine(ReviveDummy());
            }
            else
            {
                if (string.IsNullOrEmpty(claim.targetId)) return;   // no player matched this phone
                _lastTargetId = claim.targetId;
                _bus.Send(MsgType.HitClaim, claim);
            }
        }

        IEnumerator ReviveDummy()
        {
            yield return new WaitForSeconds(2f);
            _opponent.Respawn();
        }

        // ---------------- incoming network ----------------

        /// <summary>The server tells us who is in the room, everybody's unique number, and who the admin is.</summary>
        void OnRoster(RosterMsg m)
        {
            _adminId = m.admin ?? "";
            _awaitingRoster = false;
            var seen = new HashSet<string>();
            bool joined = false;
            if (m.players != null)
            {
                foreach (var p in m.players)
                {
                    if (p.id == _myId) { _myNumber = p.n; _myName = p.name ?? _myName; continue; }
                    seen.Add(p.id);
                    if (!_remotes.TryGetValue(p.id, out var r))
                    {
                        r = new Remote { Id = p.id, Number = p.n, State = new PlayerState(WeaponRegistry.Rifle) };
                        r.State.Changed += RefreshHud;
                        _remotes[p.id] = r;
                        joined = true;
                    }
                    else r.Number = p.n;
                    r.Name = p.name ?? "";
                    r.Marked = p.ready; r.Synced = p.synced;
                }
            }

            var gone = new List<string>();
            foreach (var id in _remotes.Keys) if (!seen.Contains(id)) gone.Add(id);
            foreach (var id in gone) { _remotes.Remove(id); _looks.Remove(id); _ownScans.Remove(id); _scannedBy.Remove(id); _learned.Remove(id); if (id == _lastTargetId) _lastTargetId = ""; }

            UseSavedLook();   // my saved scan from an earlier match (12 h): nobody needs to scan me again
            UpdateResultsScan();
            if (joined) { SendState(); ResendLooks(); }   // newcomers learn my health and every look I know
            SendReadyIfChanged();
            UpdateScanButton();
            UpdateStatusText();
            RefreshHud();
            if (!_inMatch && _lobby != null)
            {
                // a round already being played: no joining half-way (unscanned, on a different clock). Wait here.
                _roundRunningInRoom = m.started;
                _roundLeftSeen = m.roundLeft;
                _roundLeftAt = Time.realtimeSinceStartup;
                RefreshLobby();
            }
        }

        // ---------------- lobby ----------------

        string NewCode()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 4; i++) sb.Append(CodeChars[UnityEngine.Random.Range(0, CodeChars.Length)]);
            return sb.ToString();
        }

        /// <summary>Everyone is shown by their own name; two players with the same name get their number added.</summary>
        string Label(Remote r)
        {
            string n = string.IsNullOrEmpty(r.Name) ? "Player" + r.Number : r.Name;
            bool clash = n == _myName;
            foreach (var o in _remotes.Values) if (o != r && o.Name == r.Name) clash = true;
            return clash ? n + " " + r.Number : n;
        }
        string MyLabel => string.IsNullOrEmpty(_myName) ? "Player" + _myNumber : _myName;

        void ResetRoomState()
        {
            if (_scanRoutine != null) CancelScan();
            _remotes.Clear(); _looks.Clear(); _ownScans.Clear(); _scannedBy.Clear(); _learned.Clear();
            _savedLookSent = false;
            _roundRunningInRoom = false;
            _tracker.Clear();
            _inMatch = false; _myReadySent = null; _mySynced = false; _myMarked = false;
            _lastTargetId = ""; _myKills = 0; _myDeaths = 0; _myNumber = 0; _adminId = "";
            _roundOver = false;
            _hud?.HideResults();
            _hud?.HideTimer();
        }

        /// <summary>
        /// CREATE: this phone becomes the room (works on Wi-Fi, or on mobile data with the hotspot on); the code is made from
        /// this phone's address on that network. JOIN: the code says where the admin's phone is on the network this phone
        /// is on, so players must be on the admin's Wi-Fi or connected to the admin's hotspot.
        /// </summary>
        void JoinRoom(string name, string code, bool create)
        {
            ResetRoomState();
            StopHosting();
            _myName = name; _creating = create; _joinError = null;

            var mine = LanAddress.Find(out string iface);
            if (mine == null)
            {
                _lobby.ShowHome(create
                    ? "To host a room, connect to Wi-Fi or turn on your phone's hotspot (mobile data alone cannot host)"
                    : "Connect to the admin's Wi-Fi or hotspot first, then join");
                return;
            }

            if (create)
            {
                _hostTries.Clear();
                code = LanAddress.MakeCode(mine);
                try { _host.Start(code, LanAddress.Port); }
                catch (Exception e)
                {
                    _lobby.ShowHome("Could not open the room on this phone: " + e.Message);
                    return;
                }
                _lan.Host = "127.0.0.1";   // the admin joins their own room like everyone else
            }
            else
            {
                if (!LanAddress.TryHostFor(code, mine, out _)) { _lobby.ShowHome("A room code has 4 letters or digits"); return; }
                _hostTries.Clear();
                _hostTries.AddRange(LanAddress.Candidates(code, mine));
                _hostTry = 0;
                _unreachable.Clear();
                _lan.Host = _hostTries.Count > 0 ? _hostTries[0].ToString() : "127.0.0.1";
            }
            LanAddress.AskLocalNetworkPermission(mine);
            _netInfo = "this phone " + mine + " (" + iface + ")" + (create ? ", hosting" : ", room at " + _lan.Host);
            Debug.Log($"[RWS] {(create ? "hosting" : "joining")} {code}: {_netInfo}");

            _roomCode = code;
            _lan.Port = LanAddress.Port;
            _lan.Name = name ?? "";
            _expectDisconnect = false;
            _transport.Connect(code, _myId);
            _awaitingRoster = true;
            _connectStarted = Time.unscaledTime;
            _lastAttempt = Time.unscaledTime;
            _lobby.ShowBusy((create ? "Opening room " : "Joining room ") + code + " ...\n<size=24>" + _netInfo + "</size>");
        }

        void StopHosting()
        {
            if (_host != null && _host.Running) _host.Stop();
        }

        void OnJoinError(ErrorMsg e)
        {
            string reason = e != null ? e.reason : "";
            _awaitingRoster = false;
            _expectDisconnect = true;
            _transport.Disconnect();
            _lobby.ShowHome(reason == "NO SUCH ROOM" ? "No room " + _roomCode + " on this network. Check the code, and that you are on the admin's Wi-Fi or hotspot"
                          : reason == "ROOM FULL" ? "That room is full (5 players max)"
                          : reason == "BAD CODE" ? "A room code has 4 letters or digits"
                          : reason == "KICKED" ? "You were removed from the room by the host"
                          : "Could not join: " + reason);
        }

        void OnConnectionChanged(bool connected)
        {
            if (connected) return;
            if (_expectDisconnect) { _expectDisconnect = false; return; }
            if (_awaitingRoster) return;   // the timeout or an error message explains it
            bool wasHost = _host != null && _host.Running;
            StopHosting();
            ResetRoomState();
            _hud.gameObject.SetActive(false);
            _lobby.ShowHome(wasHost ? "The room closed" : "Lost the room: the admin left, or this phone left the admin's Wi-Fi / hotspot");
        }

        void LeaveRoom()
        {
            _awaitingRoster = false;
            _expectDisconnect = _transport != null && _transport.IsConnected;
            _transport?.Disconnect();
            StopHosting();   // the admin leaving closes the room for everyone
            ResetRoomState();
            _hud.gameObject.SetActive(false);
            _lobby.ShowHome();
        }

        /// <summary>
        /// Ready = this phone knows the look of every player in the room, me included. A player is scanned once, by any phone,
        /// and that scan reaches every phone, so nobody is scanned twice.
        /// </summary>
        void SendReadyIfChanged()
        {
            bool synced = _remotes.Count > 0 && _looks.ContainsKey(_myId);
            foreach (var r in _remotes.Values) if (!_looks.ContainsKey(r.Id)) { synced = false; break; }
            _mySynced = synced;
            var now = (_myMarked, synced);
            if (_bus == null || (_myReadySent.HasValue && _myReadySent.Value == now)) return;
            _myReadySent = now;
            _bus.Send(MsgType.Ready, new ReadyMsg { ready = _myMarked, synced = synced });
        }

        /// <summary>Every player in the room has a scan (fresh or saved); who = the first one still missing.</summary>
        bool AllScanned(out string who)
        {
            who = null;
            if (!_looks.ContainsKey(_myId)) { who = MyLabel; return false; }
            foreach (var r in SortedRemotes()) if (!_looks.ContainsKey(r.Id)) { who = Label(r); return false; }
            return true;
        }

        /// <summary>Everyone is in the room, scanned, holds every scan and has marked themselves ready.</summary>
        bool EveryoneReady()
        {
            if (!_mySynced || !_myMarked || _remotes.Count == 0) return false;
            foreach (var r in _remotes.Values) if (!r.Marked || !r.Synced) return false;
            return AllScanned(out _);
        }

        readonly List<LobbyRow> _lobbyRows = new List<LobbyRow>();

        void RefreshLobby()
        {
            if (_lobby == null || _inMatch || _myNumber == 0) return;
            _lobbyRows.Clear();
            var all = new List<(int n, LobbyRow row)>();
            all.Add((_myNumber, new LobbyRow { Id = _myId, Label = MyLabel, IsMe = true, IsAdmin = IsAdmin, Ready = _myMarked, Synced = _mySynced,
                Scanned = _looks.ContainsKey(_myId), ScannedBy = _scannedBy.TryGetValue(_myId, out var mb) ? mb : null }));
            foreach (var r in _remotes.Values)
                all.Add((r.Number, new LobbyRow { Id = r.Id, Label = Label(r), IsAdmin = r.Id == _adminId, Ready = r.Marked, Synced = r.Synced, CanKick = IsAdmin,
                    Scanned = _looks.ContainsKey(r.Id), ScannedBy = _scannedBy.TryGetValue(r.Id, out var sb) ? sb : null }));
            all.Sort((a, b) => a.n.CompareTo(b.n));
            foreach (var x in all) _lobbyRows.Add(x.row);

            int total = _lobbyRows.Count, scanned = 0, ready = 0;
            foreach (var row in _lobbyRows) { if (row.Scanned) scanned++; if (row.Ready) ready++; }
            bool everyone = EveryoneReady();

            if (_roundRunningInRoom)
            {
                float left = Mathf.Max(0f, _roundLeftSeen - (Time.realtimeSinceStartup - _roundLeftAt));
                int sec = Mathf.CeilToInt(left);
                string wait = "A round is being played (" + (sec / 60) + ":" + (sec % 60).ToString("00") + " left). You join the next round"
                            + (_looks.ContainsKey(_myId) ? "." : ": ask a player to scan you meanwhile.");
                _lobby.ShowRoom(_roomCode, _lobbyRows, false, false, _myMarked, wait, false);
                return;
            }

            string requirement;
            bool ok = false;
            if (_remotes.Count == 0)
                requirement = IsAdmin ? "Waiting for players: they join this phone's Wi-Fi or hotspot, then enter " + _roomCode : "Waiting for players";
            else if (everyone) { requirement = scanned + "/" + total + " scanned  ·  " + ready + "/" + total + " ready"; ok = true; }
            else requirement = "All players must scan and be ready (" + scanned + "/" + total + " scanned  ·  " + ready + "/" + total + " ready).";

            _lobby.ShowRoom(_roomCode, _lobbyRows, IsAdmin, IsAdmin && everyone, _myMarked, requirement, ok);
        }

        /// <summary>"start" from the admin: the first round (from the lobby), or the next round after the leaderboard.</summary>
        void OnStartReceived()
        {
            if (!_inMatch) EnterMatch();
            else if (_roundOver) { StartRound(); _hud.ShowBanner("NEW ROUND", 1.5f); }
        }

        void StartRound()
        {
            _roundOver = false;
            _roundEnd = Time.realtimeSinceStartup + RoundSeconds;
            _lastTick = -1;
            _myKills = 0; _myDeaths = 0;
            foreach (var r in _remotes.Values) { r.Kills = 0; r.Deaths = 0; }
            _self.Respawn();
            SendState();
            _hud.HideResults();
            RefreshHud();
        }

        /// <summary>The clock: last-minute warning, a tick each of the last 10 seconds, then the leaderboard.</summary>
        void UpdateRound()
        {
            if (!_inMatch || mode != PlayMode.Online) { _hud?.HideTimer(); return; }
            if (_roundOver) return;
            float left = _roundEnd - Time.realtimeSinceStartup;
            _hud.SetTimer(left);
            int whole = Mathf.CeilToInt(left);
            if (whole != _lastTick)
            {
                _lastTick = whole;
                if (whole == 60) _hud.ShowBanner("1 MINUTE LEFT", 2f);
                if (whole <= 10 && whole > 0) _sfx.Click();
            }
            if (left <= 0f) EndRound();
        }

        void EndRound()
        {
            _roundOver = true;
            _shots.CancelReload();
            _sfx.Kill();
            var rows = new List<ResultRow> { new ResultRow { Name = MyLabel, Kills = _myKills, Deaths = _myDeaths, IsMe = true } };
            foreach (var r in _remotes.Values) rows.Add(new ResultRow { Name = Label(r), Kills = r.Kills, Deaths = r.Deaths });
            // ranking: most kills first; on a tie, fewer deaths; then by name
            rows.Sort((a, b) => a.Kills != b.Kills ? b.Kills.CompareTo(a.Kills)
                              : a.Deaths != b.Deaths ? a.Deaths.CompareTo(b.Deaths)
                              : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _hud.HideTimer();
            _hud.ShowResults(rows, IsAdmin);
            UpdateResultsScan();
        }

        /// <summary>On the leaderboard: a newcomer waiting to play gets a SCAN button, so they can be scanned before PLAY AGAIN.</summary>
        void UpdateResultsScan()
        {
            if (_hud == null || !_hud.ResultsOpen) return;
            Remote next = null;
            foreach (var r in SortedRemotes()) if (!_looks.ContainsKey(r.Id)) { next = r; break; }
            _hud.SetResultsScan(next != null ? "SCAN " + Label(next).ToUpper() : null);
        }

        /// <summary>Every phone records every kill the same way: the killer's kills, the victim's deaths, and the kill feed.</summary>
        void RecordKill(string shooterId, string targetId)
        {
            if (shooterId == _myId) _myKills++;
            else if (_remotes.TryGetValue(shooterId, out var sr)) sr.Kills++;
            if (targetId == _myId) _myDeaths++;
            else if (_remotes.TryGetValue(targetId, out var tr)) tr.Deaths++;
            _hud.AddKillFeed(NameOf(shooterId), NameOf(targetId), shooterId == _myId || targetId == _myId);
            RefreshHud();
        }

        string NameOf(string id) => id == _myId ? MyLabel : _remotes.TryGetValue(id, out var r) ? Label(r) : "?";

        void OnStartPressed()
        {
            if (_bus == null || !IsAdmin || !EveryoneReady()) return;   // only once every player is scanned
            _bus.Send(MsgType.Start, new StartMsg());   // the server sends "start" back to everyone, me included
        }

        void EnterMatch()
        {
            if (_inMatch) return;
            _inMatch = true;
            _lastActive = Time.unscaledTime;   // full detection speed for the first seconds of a round
            _roundRunningInRoom = false;
            if (_scanRoutine != null) CancelScan();
            _self.SetLoadout(_lobby.LoadoutA, _lobby.LoadoutB);
            StartRound();
            _lobby.HideScreens();
            _hud.gameObject.SetActive(true);
            _hud.ShowBanner("FIGHT!", 1.5f);
            UpdateScanButton();
            UpdateStatusText();
            RefreshHud();
        }

        /// <summary>The match only starts once everybody has scanned everybody, so no scan instructions are shown during it.</summary>
        void UpdateStatusText()
        {
            if (mode == PlayMode.Online) _hud.SetStatus("");
        }

        /// <summary>Someone claims they hit ME. I'm the authority.</summary>
        void OnRemoteClaim(HitClaim c)
        {
            if (c.targetId != _myId) return;
            if (_roundOver) return;   // the round is over: no more hits
            var result = _validator.Process(c, _self);
            _bus.Send(MsgType.HitResult, result);
            if (result.accepted && result.killed) RecordKill(c.shooterId, _myId);
            if (result.accepted)
            {
                _hud.ShowDamageTaken();
                _sfx.Hurt();
            }
            SendState();
        }

        /// <summary>
        /// Result of a hit. Everybody hears every result (so all phones keep every player's health right), but only the
        /// shooter gets the hit feedback. In SoloTest this is the answer to my own claim.
        /// </summary>
        void OnHitResult(HitResult r)
        {
            if (!r.accepted) return;

            PlayerState target = null;
            if (mode == PlayMode.SoloTest) target = _opponent;
            else if (_remotes.TryGetValue(r.targetId, out var tr)) target = tr.State;
            target?.SetRemote(r.targetHealth, r.targetArmor);

            if (r.killed) RecordKill(r.shooterId, r.targetId);

            if (r.shooterId != _myId) { RefreshHud(); return; }

            string who = _remotes.TryGetValue(r.targetId, out var t2) ? " " + Label(t2) : "";
            _hud.ShowHit(Mathf.RoundToInt(r.damage).ToString(), r.critical);   // only the damage number (yellow for a headshot)
            if (r.killed) { _sfx.Kill(); _hud.ShowBanner("ELIMINATED" + who, 2f); }
            else if (r.critical) _sfx.Headshot();
            else _sfx.Hit();
            RefreshHud();
        }

        // ---------------- shared frame ----------------

        /// <summary>Admin only: asks every phone (including this one) to capture the shared frame after a short countdown.</summary>
        List<Remote> SortedRemotes()
        {
            var list = new List<Remote>(_remotes.Values);
            list.Sort((a, b) => a.Number.CompareTo(b.Number));
            return list;
        }

        /// <summary>Whom the SCAN button scans next: the first player nobody has scanned yet, else each player in turn.</summary>
        Remote NextScanTarget(out bool rescan)
        {
            rescan = false;
            var list = SortedRemotes();
            if (list.Count == 0) return null;
            foreach (var r in list) if (!_looks.ContainsKey(r.Id)) return r;
            rescan = true;
            return list[_rescanCursor % list.Count];
        }

        void UpdateScanButton()
        {
            if (mode != PlayMode.Online || _remotes.Count == 0) { _hud.SetScanButton(false, "", false); return; }
            if (_scanRoutine != null) { _hud.SetScanButton(true, "SCANNING", false); return; }
            var target = NextScanTarget(out bool rescan);
            if (rescan) { _hud.SetScanButton(false, "", true); return; }   // everyone scanned: no button needed in the match
            _hud.SetScanButton(true, "SCAN " + Label(target), false);
        }

        void OnScanPressed()
        {
            if (mode != PlayMode.Online || _scanRoutine != null) return;
            if (!_usingRealPose || _grabber == null) { _hud.ShowHit("NO CAMERA", false); return; }
            var target = NextScanTarget(out bool rescan);
            if (target == null) { _hud.ShowHit("NO PLAYERS YET", false); return; }
            if (rescan) _rescanCursor++;
            StartScan(target);
        }

        void StartScan(Remote target)
        {
            if (_scanRoutine != null || target == null) return;
            if (!_usingRealPose || _grabber == null) { _lobby?.ShowHome("No camera: scanning needs the phone camera"); return; }
            _scanRoutine = StartCoroutine(ScanRoutine(target));
            UpdateScanButton();
        }

        void CancelScan()
        {
            if (_scanRoutine != null) StopCoroutine(_scanRoutine);
            _scanRoutine = null;
            EndScanMode();
            UpdateScanButton();
        }

        void BeginScanMode()
        {
            _portraitScan = true;
            _noPersonStreak = 0;
            Screen.orientation = ScreenOrientation.Portrait;
            if (_hud != null) _hud.gameObject.SetActive(false);
        }

        /// <summary>Back to the landscape game after a scan (finished, failed or cancelled).</summary>
        void EndScanMode()
        {
            _lobby?.HideScan();
            if (!_portraitScan) return;
            _portraitScan = false;
            Screen.orientation = ScreenOrientation.LandscapeLeft;
            if (_inMatch) _hud.gameObject.SetActive(true);
            else RefreshLobby();
        }

        /// <summary>
        /// Buddy scan in the scanning window: point at the player, read their clothes from the front, then (after they turn)
        /// from the back. Live tips say what is wrong (nobody, too many people, top not visible) until 6 good frames are in.
        /// </summary>
        IEnumerator ScanRoutine(Remote target)
        {
            string who = Label(target);
            const int need = 6;
            BeginScanMode();
            _lobby.ShowScan(who, true);
            _lobby.SetScan(0, false, 0, need, "Hold your phone upright (portrait) and point at " + who, false);
#if RWS_MEDIAPIPE
            // the precise body model for scanning (loads once, the first time)
            if (_mediaPipeScan == null && poseModelFull != null)
            {
                _lobby.SetScan(0, false, 0, need, "Loading the precise scanner...", false);
                yield return null;
                try { _mediaPipeScan = new MediaPipePoseProvider(poseModelFull.bytes); }
                catch (Exception e) { Debug.LogWarning("[RWS] precise scanner unavailable, using the fast one: " + e.Message); }
            }
            var scanner = _mediaPipeScan ?? _mediaPipe;
#endif
            yield return new WaitForSeconds(0.8f);   // let the screen turn
            var views = new List<LookView>();
            // four sides: front, left side, back, right side (the player turns a quarter to their right each time)
            for (int side = 0; side < 4; side++)
            {
                if (side > 0)
                    for (int k = 3; k >= 1; k--)
                    {
                        _lobby.SetScan(side, true, 0, need, who + ": TURN A QUARTER TO YOUR RIGHT   " + k, false);
                        yield return new WaitForSeconds(1f);
                    }

                var samples = new List<LookView>();
                float end = Time.unscaledTime + (side == 0 ? 12f : 8f);   // the front matters most; the other sides are a bonus
                while (Time.unscaledTime < end && samples.Count < need)
                {
                    yield return new WaitForSeconds(0.15f);
                    IReadOnlyList<PosePerson> people = null;
                    CameraFrame f = default;
                    bool haveFrame = false;
#if RWS_MEDIAPIPE
                    // a sharp, upright frame straight to the body detector; wait for that very frame's answer
                    if (scanner != null && _grabber.TryGrabUpright(ScanWidth, _rotCW, out f) && scanner.Submit(f.Pixels, f.Width, f.Height))
                    {
                        haveFrame = true;
                        float t = scanner.LastSubmitTime, giveUp = Time.realtimeSinceStartup + 1.2f;
                        while ((people = scanner.GetExact(t)) == null && Time.realtimeSinceStartup < giveUp) yield return null;
                    }
#else
                    people = _pose.GetAt(Time.realtimeSinceStartup);
                    haveFrame = _grabber.TryGrab(out f);
#endif
                    int n = people != null ? people.Count : 0;

                    // turned the wrong way? nobody is found (sideways) or the person comes out upside down: turn the other way
                    if (haveFrame && n == 0 && ++_noPersonStreak >= 5) { _rotCW = !_rotCW; _noPersonStreak = 0; }
                    if (n > 0) _noPersonStreak = 0;
                    if (n == 1 && UpsideDown(people[0])) { _rotCW = !_rotCW; continue; }

                    string hint;
                    bool good = false;
                    if (!haveFrame) hint = "Camera busy...";
                    else if (n == 0) hint = "No one in view. Hold the phone upright and point at " + who;
                    else if (n > 1) hint = "Only " + who + " should be in the frame";
                    else if (!Appearance.TryCompute(people[0], f, f.Height / (float)Mathf.Max(1, f.Width), out LookView v))
                        hint = "Show the whole top, shoulders to hips. Step back";
                    else
                    {
                        samples.Add(v);
                        good = true;
                        hint = v.Legs == null ? "Good. Step back a bit so the legs are in the frame" : "Good, hold still...";
                    }
                    _lobby.SetScan(side, false, samples.Count, need, hint, good);
                }

            if (samples.Count >= 3) views.Add(Appearance.Average(samples));
                else if (side == 0)
                {
                    _lobby.SetScan(0, false, samples.Count, need, "Scan failed. Only " + who + " in the frame, whole top visible, good light", false);
                    yield return new WaitForSeconds(2.5f);
                    _scanRoutine = null;
                    EndScanMode();
                    UpdateScanButton();
                    yield break;
                }
            }

            _ownScans.Add(target.Id);
            _learned.Remove(target.Id);   // a fresh scan replaces what was learned before (new clothes?)
            _scannedBy[target.Id] = MyLabel;
            StoreLook(target.Id, views);
            SendLook(target.Id, views);

            // warn if this player looks too much like someone already scanned
            string warn = null;
            foreach (var other in SortedRemotes())
            {
                if (other.Id == target.Id || !_looks.TryGetValue(other.Id, out var ov)) continue;
                if (Appearance.Compare(views[0], ov) > 0.86f) warn = who + " looks like " + Label(other) + ": one of you should wear a different top";
            }
            _lobby.SetScan(4, false, need, need, warn ?? (who + " SCANNED  (" + views.Count + " of 4 sides)"), warn == null);
            yield return new WaitForSeconds(warn != null ? 3.5f : 1.2f);

            _scanRoutine = null;
            EndScanMode();
            UpdateResultsScan();
            SendReadyIfChanged();
            UpdateScanButton();
            UpdateStatusText();
            RefreshLobby();
        }

        /// <summary>Nose below the hips in the picture: the frame was turned the wrong way round.</summary>
        static bool UpsideDown(PosePerson p)
        {
            var nose = p.Points[Idx.Nose]; var lh = p.Points[Idx.LeftHip]; var rh = p.Points[Idx.RightHip];
            if (nose.Visibility < 0.5f || lh.Visibility < 0.4f || rh.Visibility < 0.4f) return false;
            return nose.Pos.y > (lh.Pos.y + rh.Pos.y) * 0.5f;   // image y grows downwards
        }

        void StoreLook(string playerId, List<LookView> views)
        {
            _looks[playerId] = views;
            RefreshHud();
            UpdateScanButton();
            UpdateStatusText();
        }

        void SendLook(string playerId, List<LookView> views)
        {
            if (_bus == null) return;
            for (int i = 0; i < views.Count; i++)
                _bus.Send(MsgType.Look, new LookMsg
                {
                    playerId = playerId, view = i,
                    torso = views[i].Torso, belly = views[i].Belly ?? new float[0], legs = views[i].Legs ?? new float[0],
                    head = views[i].Head ?? new float[0],
                    scannedBy = _scannedBy.TryGetValue(playerId, out var by) ? by : MyLabel
                });
        }

        void ResendLooks()
        {
            foreach (var kv in _looks) SendLook(kv.Key, kv.Value);
        }

        void OnLookReceived(LookMsg m)
        {
            if (m == null || m.torso == null || m.torso.Length != Appearance.Bins) return;
            if (m.playerId != _myId && !_remotes.ContainsKey(m.playerId)) return;
            if (!string.IsNullOrEmpty(m.scannedBy)) _scannedBy[m.playerId] = m.scannedBy;
            bool known = _looks.ContainsKey(m.playerId);
            if (known && _ownScans.Contains(m.playerId))   // keep my own camera's scan: it matches better than one from another phone
            {
                RefreshLobby();
                return;
            }
            var v = new LookView
            {
                Torso = m.torso,
                Belly = m.belly != null && m.belly.Length == Appearance.Bins ? m.belly : null,
                Legs = m.legs != null && m.legs.Length == Appearance.Bins ? m.legs : null,
                Head = m.head != null && m.head.Length == Appearance.Bins ? m.head : null
            };
            if (m.view == 0 || !_looks.TryGetValue(m.playerId, out var list)) { list = new List<LookView>(); _looks[m.playerId] = list; }
            list.Add(v);
            if (m.playerId == _myId) SaveMyLook(list, m.scannedBy);
            UpdateResultsScan();
            RefreshHud();
            UpdateScanButton();
            UpdateStatusText();
            SendReadyIfChanged();
            RefreshLobby();
        }

        void SaveMyLook(List<LookView> views, string by)
        {
            var file = new SavedLook { version = LookVersion, savedAtUtc = DateTime.UtcNow.Ticks, scannedBy = by ?? "", views = new LookMsg[views.Count] };
            for (int i = 0; i < views.Count; i++)
                file.views[i] = new LookMsg
                {
                    playerId = "", view = i, torso = views[i].Torso,
                    belly = views[i].Belly ?? new float[0], legs = views[i].Legs ?? new float[0], head = views[i].Head ?? new float[0]
                };
            PlayerPrefs.SetString(MyLookPref, JsonUtility.ToJson(file));
            PlayerPrefs.Save();
        }

        /// <summary>My saved scan if it is still good: same format, younger than 12 hours. hoursOld says how old.</summary>
        bool TryLoadMyLook(out List<LookView> views, out string by, out double hoursOld)
        {
            views = null; by = null; hoursOld = 0;
            string json = PlayerPrefs.GetString(MyLookPref, "");
            if (string.IsNullOrEmpty(json)) return false;
            SavedLook f;
            try { f = JsonUtility.FromJson<SavedLook>(json); } catch (Exception) { return false; }
            if (f == null || f.version != LookVersion || f.views == null || f.views.Length == 0) return false;
            hoursOld = (DateTime.UtcNow - new DateTime(f.savedAtUtc, DateTimeKind.Utc)).TotalHours;
            if (hoursOld < 0 || hoursOld > SavedScanHours) return false;
            views = new List<LookView>();
            foreach (var m in f.views)
            {
                if (m.torso == null || m.torso.Length != Appearance.Bins) continue;
                views.Add(new LookView
                {
                    Torso = m.torso,
                    Belly = m.belly != null && m.belly.Length == Appearance.Bins ? m.belly : null,
                    Legs = m.legs != null && m.legs.Length == Appearance.Bins ? m.legs : null,
                    Head = m.head != null && m.head.Length == Appearance.Bins ? m.head : null
                });
            }
            by = f.scannedBy;
            return views.Count > 0;
        }

        /// <summary>Joining a room with a saved scan: everyone gets my look at once, so nobody has to scan me again.</summary>
        void UseSavedLook()
        {
            if (_savedLookSent || _looks.ContainsKey(_myId)) return;
            if (!TryLoadMyLook(out var views, out string by, out double hours)) return;
            _savedLookSent = true;
            _looks[_myId] = views;
            _scannedBy[_myId] = (string.IsNullOrEmpty(by) ? "saved" : by) + " (saved " + (hours < 1 ? Mathf.RoundToInt((float)(hours * 60)) + " min" : hours.ToString("0") + " h") + " ago)";
            SendLook(_myId, views);
            SendReadyIfChanged();
        }

        public void ClearMyLook()
        {
            PlayerPrefs.DeleteKey(MyLookPref);
            PlayerPrefs.Save();
        }

        /// <summary>For the home screen: how old my saved scan is, or null when there is none.</summary>
        string MyScanStatus()
        {
            if (!TryLoadMyLook(out _, out _, out double h)) return null;
            double left = SavedScanHours - h;
            return "My scan: saved " + (h < 1 ? Mathf.RoundToInt((float)(h * 60)) + " min" : h.ToString("0") + " h") + " ago, good for " + left.ToString("0") + " h more";
        }

        /// <summary>Which scanned player does this person look like? null = a player (who says whom), else the reason it is nobody.</summary>
        /// <summary>
        /// Every new body-detector result: read each person's clothes from that exact frame and update who they are.
        /// Runs all the time during a match, so a shot only has to look the answer up.
        /// </summary>
        void TrackPlayers()
        {
#if RWS_MEDIAPIPE
            if (_mediaPipe == null || _portraitScan || !_inMatch) return;
            if (!_mediaPipe.TryTakeNewest(ref _poseSeq, out var people, out var src, out float latency)) return;
            _poseLatencyMs = latency;
            bool any = false;
            foreach (var r in _remotes.Values) if (_looks.ContainsKey(r.Id)) { any = true; break; }
            if (!any) return;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var frame = new CameraFrame(src.Pixels, src.Width, src.Height);
            var region = src.Region;
            bool crop = region.x != 0f || region.y != 0f || region.z != 1f || region.w != 1f;
            float aspect = src.Height / (float)Mathf.Max(1, src.Width);
            _tracker.Update(Time.realtimeSinceStartup, people,
                p => (crop ? Appearance.TryCompute(p, frame, region, out LookView v1) : Appearance.TryCompute(p, frame, aspect, out v1)) ? v1 : null,
                ScoreAll);
            _tracker.AssignNames(id => _remotes.TryGetValue(id, out var rr) && rr.State.IsAlive && _looks.ContainsKey(id), 0.5f);
            _identifyMs = (float)sw.Elapsed.TotalMilliseconds;
#endif
        }

        /// <summary>How alike a sighting is to each scanned, living player (its scan, and what this phone learned of them).</summary>
        void ScoreAll(LookView seen, Dictionary<string, float> into)
        {
            foreach (var r in _remotes.Values)
            {
                if (!_looks.TryGetValue(r.Id, out var views)) continue;
                float sc = Appearance.Compare(seen, views);
                if (_learned.TryGetValue(r.Id, out var mine)) sc = Mathf.Max(sc, Appearance.Compare(seen, mine));
                into[r.Id] = sc;
            }
        }

        /// <summary>A name plate over each player the game recognises, so you know who you are aiming at.</summary>
        void ShowTags()
        {
            int i = 0;
            float aspect = _pose != null ? _pose.ImageAspect : 0.75f;
            foreach (var t in _tracker.Tracks)
            {
                if (i >= 4 || t.Person == null) break;
                if (!t.SeenNow) continue;
                Remote r = t.AssignedId != null && _remotes.TryGetValue(t.AssignedId, out var ar) ? ar : null;
                // only a player the game is sure about gets a name plate (the same rule a hit uses)
                if (r == null || !r.State.IsAlive || t.AssignedScore < MatchScore || t.AssignedMargin < MatchMargin) continue;
                var head = t.Person.Points[Idx.Nose].Visibility > 0.4f ? t.Person.Points[Idx.Nose].Pos : t.Center - new Vector2(0f, 0.1f);
                _hud.SetTag(i++, ImageToScreen(head, aspect) + new Vector2(0f, Screen.height * 0.07f), Label(r), new Color(1f, 0.32f, 0.26f));
            }
            _hud.HideTags(i);
        }

        /// <summary>Camera image point (0..1, y down) to screen pixels: the image fills the screen width, cut top and bottom.</summary>
        static Vector2 ImageToScreen(Vector2 p, float imageAspect)
        {
            float w = Screen.width, h = Screen.height;
            float shown = w * imageAspect;   // height of the whole image on screen
            return new Vector2(p.x * w, h * 0.5f + (0.5f - p.y) * shown);
        }

        void BestAlive(PlayerTracker.Track t, out Remote bestR, out float best, out float second)
        {
            bestR = null; best = 0f; second = 0f;
            foreach (var kv in t.Score)
            {
                if (!_remotes.TryGetValue(kv.Key, out var r) || !r.State.IsAlive) continue;
                if (kv.Value > best) { second = best; best = kv.Value; bestR = r; }
                else if (kv.Value > second) second = kv.Value;
            }
        }

        string IdentifyByLook(PosePerson person, float minScore, out string who)
        {
            who = null;
            bool any = false;
            foreach (var r in _remotes.Values) if (_looks.ContainsKey(r.Id)) { any = true; break; }
            if (!any) return "SCAN PLAYERS FIRST";

            // the continuous answer: averaged over the last frames, read from the exact frames (no extra latency)
            var track = _tracker.Find(person);
            if (track != null && track.Frames > 0)
            {
                // names are shared out one per person: two people side by side can never both be "Bob"
                Remote tr = track.AssignedId != null && _remotes.TryGetValue(track.AssignedId, out var ar) ? ar : null;
                BestAlive(track, out Remote topR, out float tb, out float ts);
                string info = " | " + (tr != null ? Label(tr) + " " + track.AssignedScore.ToString("0.00") + " lead " + track.AssignedMargin.ToString("0.00")
                                                  : topR != null ? "best " + Label(topR) + " " + tb.ToString("0.00") + " (taken / too low)" : "nobody")
                              + " over " + track.Frames + " frames, need " + minScore.ToString("0.00");
                if (tr == null) return "NOT A PLAYER" + info;
                if (track.AssignedScore < minScore) return "NOT A PLAYER" + info;
                if (track.AssignedMargin < MatchMargin) return "UNSURE WHO" + info;
                who = tr.Id;
                _lastShotInfo = "HIT " + Label(tr) + info;
                Learn(tr.Id, track.LastLook, track.AssignedScore, track.AssignedMargin);
                return null;
            }

            bool zoomed = _zoom >= CropZoom && !_cropBroken;
            if (_lookFrame != Time.frameCount)
            {
                _lookFrame = Time.frameCount;
                _lookRegion = new Vector4(0f, 0f, 1f, 1f);
                try
                {
                    _lookFrameOk = _grabber != null && (zoomed
                        ? _grabber.TryGrabRegion(0.5f, 0.5f, 1f / _zoom, 480, out _lookFrameData, out _lookRegion)
                        : _grabber.TryGrab(out _lookFrameData));
                }
                catch (Exception) { _lookFrameOk = false; }
            }
            LookView seen = null;
            bool read = _lookFrameOk && (zoomed
                ? Appearance.TryCompute(person, _lookFrameData, _lookRegion, out seen)
                : Appearance.TryCompute(person, _lookFrameData, _pose.ImageAspect, out seen));
            if (!read) return "CAN'T SEE CLOTHES";

            float best = 0f, second = 0f;
            Remote bestR = null, secondR = null;
            foreach (var r in _remotes.Values)
            {
                if (!r.State.IsAlive || !_looks.TryGetValue(r.Id, out var views)) continue;
                float sc = Appearance.Compare(seen, views);
                if (_learned.TryGetValue(r.Id, out var mine)) sc = Mathf.Max(sc, Appearance.Compare(seen, mine));
                if (sc > best) { second = best; secondR = bestR; best = sc; bestR = r; }
                else if (sc > second) { second = sc; secondR = r; }
            }
            string nums = bestR == null ? "" : " | best P" + bestR.Number + " " + best.ToString("0.00")
                        + (secondR != null ? "  next P" + secondR.Number + " " + second.ToString("0.00") : "")
                        + "  need " + minScore.ToString("0.00");
            if (bestR == null) return "NO TARGETS";
            if (best < minScore) return "NOT A PLAYER" + nums;
            if (best - second < MatchMargin) return "UNSURE WHO" + nums;
            who = bestR.Id;
            _lastShotInfo = "HIT P" + bestR.Number + nums;
            Learn(bestR.Id, seen, best, best - second);
            return null;
        }

        /// <summary>
        /// A very clear match is kept as this phone's own view of that player (its camera, its light), up to 4 views, so a scan
        /// taken on a different phone matches better and better the more you play.
        /// </summary>
        void Learn(string playerId, LookView seen, float score, float margin)
        {
            if (seen == null || score < 0.88f || margin < 0.15f) return;
            if (!_learned.TryGetValue(playerId, out var list)) { list = new List<LookView>(); _learned[playerId] = list; }
            foreach (var v in list) if (Appearance.Compare(seen, v) > 0.95f) return;   // already know this view
            if (list.Count >= LearnedMax) list.RemoveAt(0);
            list.Add(seen);
        }

        string DescribeLooks()
        {
            if (_remotes.Count == 0) return "no players";
            var parts = new List<string>();
            foreach (var r in SortedRemotes())
                parts.Add("P" + r.Number + (_looks.TryGetValue(r.Id, out var v) ? " " + v.Count + " view" + (v.Count == 1 ? "" : "s") : " not scanned"));
            return string.Join("   ", parts);
        }

        void OnSyncPressed()
        {
            if (_bus == null || !IsAdmin) return;
            if (_remotes.Count == 0) { _hud.ShowHit("NO PLAYERS YET", false); return; }
            const float delay = 3f;
            _bus.Send(MsgType.Sync, new SyncMsg { playerId = _myId, delay = delay });
            BeginSync(delay);
        }

        void OnSyncReceived(SyncMsg m)
        {
            if (m.playerId == _myId) return;
            if (m.playerId != _adminId) return;   // only the admin can start a sync (the server enforces this too)
            BeginSync(m.delay);
        }

        void BeginSync(float delay)
        {
            if (_syncRoutine != null) StopCoroutine(_syncRoutine);
            _syncRoutine = StartCoroutine(SyncCountdown(Mathf.Clamp(delay, 1f, 10f)));
        }

        IEnumerator SyncCountdown(float delay)
        {
            for (int left = Mathf.CeilToInt(delay); left >= 1; left--)
            {
                _hud.ShowBanner("SYNC IN " + left + "  tops of all phones pointing the same way, keep still", 1.1f);
                yield return new WaitForSeconds(1f);
            }
            DoSync();
            _syncRoutine = null;
        }

        void DoSync()
        {
            if (_camT == null) return;

            // average the last half second: one noisy frame must not decide where "forward" is for the whole game
            Vector3 sumPos = Vector3.zero, sumHead = Vector3.zero, minP = Vector3.one * 1e9f, maxP = Vector3.one * -1e9f;
            int n = 0;
            float now = Time.realtimeSinceStartup;
            for (int i = 0; i < _poseCount; i++)
            {
                var smp = _poseHist[(_poseHead - 1 - i + _poseHist.Length * 2) % _poseHist.Length];
                if (now - smp.T > 0.5f) break;
                sumPos += smp.Pos; sumHead += SharedFrame.Heading(smp.Rot);
                minP = Vector3.Min(minP, smp.Pos); maxP = Vector3.Max(maxP, smp.Pos);
                n++;
            }
            if (n < 3) _frame.Capture(_camT);
            else _frame.Capture(sumPos / n, sumHead.sqrMagnitude > 1e-4f ? sumHead.normalized : SharedFrame.Heading(_camT.rotation));
            float moved = n < 3 ? 0f : (maxP - minP).magnitude;
            if (moved > 0.05f) _hud.ShowBanner("Phone moved " + (moved * 100f).ToString("0") + " cm while syncing: sync again, keep it still", 4f);
            foreach (var r in _remotes.Values) { r.Trim = 0f; r.TrimSamples = 0; }
            foreach (var r in _remotes.Values) r.Pos = null;   // old positions belonged to the previous frame
            _hud.SetSynced(true);
            _hud.ShowHit("SYNCED", false);
            UpdateStatusText();
        }

        void OnPosReceived(PosePing p)
        {
            if (p.playerId == _myId) return;
            if (!_remotes.TryGetValue(p.playerId, out var r)) return;
            var now = new Vector3(p.x, p.y, p.z);
            float nowT = Time.realtimeSinceStartup;
            if (r.Pos.HasValue)
            {
                float dt = nowT - r.PosRealTime;
                if (dt > 0.03f && dt < 0.6f)
                {
                    Vector3 v = (now - r.Pos.Value) / dt;
                    v.y = 0f;
                    if (v.magnitude > 4f) v = v.normalized * 4f;   // nobody walks faster than a sprint; ignore tracking jumps
                    r.Vel = Vector3.Lerp(r.Vel, v, 0.4f);
                }
                else r.Vel = Vector3.zero;
            }
            r.Pos = now;
            r.PosTime = Time.unscaledTime;
            r.PosRealTime = nowT;
        }

        /// <summary>Alive players whose position we heard in the last two seconds: who a detected phone could belong to.</summary>
        /// <summary>Where that player is, with their self-calibrated heading correction applied around me.</summary>
        Vector3 Corrected(Remote r, Vector3 mineShared, float realtime)
        {
            return mineShared + Quaternion.Euler(0f, r.Trim, 0f) * (r.PosAt(realtime) - mineShared);
        }

        IReadOnlyList<PlayerPos> Candidates(float realtime)
        {
            _candidates.Clear();
            Vector3 mineS = _camT != null && _frame.Synced ? _frame.ToShared(_camT.position) : Vector3.zero;
            foreach (var r in _remotes.Values)
            {
                bool fresh = r.Pos.HasValue && Time.unscaledTime - r.PosTime < 2f && r.State.IsAlive;
                _candidates.Add(new PlayerPos { Id = r.Id, Number = r.Number, Pos = fresh ? (Vector3?)Corrected(r, mineS, realtime) : null });
            }
            return _candidates;
        }

        /// <summary>Top-down map: me in the middle facing up, every other player where the shared frame puts them.</summary>
        void UpdateRadar()
        {
            if (!_frame.Synced || _camT == null) { _hud.SetRadar(false, 10f, 65f, null); return; }

            float hfov = _shots != null ? _shots.HorizontalFovDeg : 65f;
            Vector3 mine = _frame.ToShared(_camT.position);
            float yaw = _frame.RotToShared(_camT.rotation).eulerAngles.y;
            var turn = Quaternion.Euler(0f, -yaw, 0f);
            _radarDots.Clear();
            float far = 0f;
            foreach (var r in _remotes.Values)
            {
                if (!r.Pos.HasValue) continue;
                Vector3 rel = turn * (Corrected(r, mine, Time.realtimeSinceStartup) - mine);
                float dist = new Vector2(rel.x, rel.z).magnitude;
                far = Mathf.Max(far, dist);
                float bearing = Mathf.Atan2(rel.x, rel.z) * Mathf.Rad2Deg;   // 0 = straight ahead
                _radarDots.Add(new RadarDot
                {
                    Label = "P" + r.Number,
                    Rel = new Vector2(rel.x, rel.z),
                    Fresh = Time.unscaledTime - r.PosTime < 2f,
                    InCone = rel.z > 0.3f && Mathf.Abs(bearing) <= hfov * 0.5f,
                });
            }
            _hud.SetRadar(true, Mathf.Max(5f, Mathf.Ceil(far * 1.15f)), hfov, _radarDots);
        }

        /// <summary>
        /// Self-calibration, no buttons: whenever the camera sees exactly one person holding a phone and exactly one player could be
        /// that phone, the sideways gap between where it IS and where the coordinates put that player is the heading mismatch between
        /// our two shared frames. Each sighting nudges that player's correction; it settles within a few seconds of looking at them.
        /// </summary>
        void AutoCalibrate()
        {
            if (_phones == null || _pose == null || _camT == null || _shots == null) return;
            float t = Time.realtimeSinceStartup - _shots.LatencyCompensation;
            var people = _pose.GetAt(t);
            var phones = _phones.GetAt(t);
            if (people == null || phones == null || people.Count == 0 || phones.Count == 0) return;
            if (!PoseAt(t, out Vector3 cp, out Quaternion cr)) return;

            float aspect = _pose.ImageAspect;
            PhoneBox only = default; int holders = 0;
            for (int i = 0; i < people.Count; i++)
                if (PhoneHolderCheck.Holds(people[i], phones, aspect, out PhoneBox held)) { only = held; holders++; }
            if (holders != 1 || only.Age > 0.35f) return;   // two holders: cannot tell whose phone is whose

            if (!PhoneMatcher.Observe(only, _frame, cp, cr, Candidates(Time.realtimeSinceStartup), _shots.HorizontalFovDeg, aspect,
                                      out string who, out float err)) return;
            if (!_remotes.TryGetValue(who, out var r)) return;

            // quick at first (large steps), then slow and steady
            float gain = r.TrimSamples < 6 ? 0.5f : 0.15f;
            r.Trim = Mathf.Clamp(r.Trim + err * gain, -60f, 60f);
            r.TrimSamples++;
        }

        string DescribeRemotes()
        {
            if (_remotes.Count == 0) return "no players";
            var parts = new List<string>();
            foreach (var r in _remotes.Values)
                parts.Add("P" + r.Number + " [" + r.Trim.ToString("+0.0;-0.0;0.0") + "d/" + r.TrimSamples + "] " + (r.Pos.HasValue ? FormatXZ(r.Pos.Value) + " (" + (Time.unscaledTime - r.PosTime).ToString("0.0") + "s)" : "no signal"));
            return string.Join("   ", parts);
        }

        void OnState(StateSync s)
        {
            if (s.playerId == _myId) return;
            if (_remotes.TryGetValue(s.playerId, out var r)) r.State.SetRemote(s.health, s.armor);
        }

        void SendState()
        {
            if (_bus == null) return;
            _bus.Send(MsgType.State, new StateSync { playerId = _myId, health = _self.Health, armor = _self.Armor });
        }

        // ---------------- self state ----------------

        void OnSelfDied()
        {
            _sfx.Death();
            _hud.ShowBanner("YOU DIED", 4f);
            if (!_respawning) StartCoroutine(RespawnSelf());
        }

        IEnumerator RespawnSelf()
        {
            _respawning = true;
            yield return new WaitForSeconds(5f);
            _self.Respawn();
            SendState();
            _respawning = false;
        }

        readonly List<PlayerRow> _rows = new List<PlayerRow>();

        IEnumerator BoltSoundSoon()
        {
            yield return new WaitForSeconds(0.35f);
            _sfx.Bolt();
        }

        void ApplyZoom()
        {
            _zoom = _hud.Aiming ? _hud.ScopeZoom : 1f;
            if (_aimZoom != null) _aimZoom.Target = _zoom;
        }

        void ApplyAudioSettings()
        {
            _sfx.Volume = _hud.Volume;
            _sfx.Vibration = _hud.Vibration;
        }

        void RefreshHud()
        {
            if (_hud == null || _self == null) return;
            if (_self.Weapon.id != _lastWeaponId)
            {
                _lastWeaponId = _self.Weapon.id;
                _hud.SetScope(_self.Weapon.scopeMax, _self.Weapon.scopeAdjustable);
                var other = _self.NextOwned();
                _hud.SetWeapons(_self.Weapon.id, other != null && other.id != _self.Weapon.id ? other.id : -1);
                ApplyZoom();
            }
            _hud.SetPlayer(_self.Health, _self.Armor, _self.Mag, _self.Weapon.magSize, _self.Reserve, _self.Weapon.displayName);
            if (mode == PlayMode.SoloTest)
            {
                _hud.SetEnemy(true, _opponent.Health);
                _rows.Clear();
                _rows.Add(new PlayerRow { Name = "YOU", IsMe = true, Alive = _self.IsAlive, Health = _self.Health, Kills = _myKills, Scanned = true });
                _rows.Add(new PlayerRow { Name = "DUMMY", Alive = _opponent.IsAlive, Health = _opponent.Health, Scanned = true });
                _hud.SetPlayerList(_rows);
                return;
            }

            // the bar at the top follows the player I last shot at; the line under it lists everybody
            bool showEnemy = _remotes.TryGetValue(_lastTargetId ?? "", out var target);
            _hud.SetEnemy(false, PlayerState.MaxHealth);   // nobody sees another player's health (only the damage number of a hit)

            _rows.Clear();
            _rows.Add(new PlayerRow { Name = MyLabel, IsMe = true, Alive = _self.IsAlive, Health = _self.Health, Kills = _myKills, Scanned = true });
            foreach (var r in SortedRemotes())
                _rows.Add(new PlayerRow
                {
                    Name = Label(r), Alive = r.State.IsAlive, Health = r.State.Health, Kills = r.Kills,
                    Scanned = _looks.ContainsKey(r.Id)
                });
            _hud.SetPlayerList(_rows);
        }

        void OnApplicationPause(bool paused)
        {
            // a permission question or Control Center also "pauses" the app for a moment: only a real trip to the background
            // (several seconds) breaks the connections, so only then is the room closed
            if (paused) { _hostPaused = _host != null && _host.Running; _pausedAt = DateTime.UtcNow; return; }
            bool longAway = (DateTime.UtcNow - _pausedAt).TotalSeconds > 8;
            if (_hostPaused && longAway)
            {
                _hostPaused = false;
                LeaveRoom();
                _lobby.ShowHome("The room closed because RealStrike went to the background. The host must keep the app open: create the room again");
            }
        }

        void OnDestroy()
        {
            _transport?.Disconnect();
            _host?.Stop();
#if RWS_MEDIAPIPE
            _mediaPipe?.Dispose();
            _mediaPipeScan?.Dispose();
            _phoneDetector?.Dispose();
#endif
            _grabber?.Dispose();
        }
    }
}
