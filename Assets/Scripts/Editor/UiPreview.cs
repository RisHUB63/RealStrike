#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using RWS.UI;

namespace RWS.EditorTools
{
    /// <summary>
    /// Renders the lobby screens (splash, dashboard, loadout, room lobby, dialog) to PNG files with the real game code, so the
    /// layout can be compared with the Figma file without a phone. Run:  Unity -executeMethod RWS.EditorTools.UiPreview.Render
    /// (not with -nographics). Output folder: env RWS_PREVIEW_DIR.
    /// </summary>
    public static class UiPreview
    {
        const int Scale = 3;   // 852 x 393 design px -> 2556 x 1179

        public static void Render()
        {
            string dir = Environment.GetEnvironmentVariable("RWS_PREVIEW_DIR") ?? "Builds/Preview";
            Directory.CreateDirectory(dir);
            int W = 852 * Scale, H = 393 * Scale;

            var camGo = new GameObject("PreviewCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.magenta;   // anything not covered by a screen shows up loudly
            cam.orthographic = true;
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;

            // RWS_PREVIEW_NOTCH=1: pretend to be an iPhone in landscape (47 pt of notch / corner on each side of 844 pt)
            if (Environment.GetEnvironmentVariable("RWS_PREVIEW_NOTCH") == "1") LobbyController.PreviewSideInsets = new Vector2(47f / 844f, 47f / 844f);
            var lobby = LobbyController.Create();
            foreach (var c in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                c.renderMode = RenderMode.ScreenSpaceCamera;
                c.worldCamera = cam;
                c.planeDistance = 1f;
                var sc = c.GetComponent<CanvasScaler>();
                if (sc != null) { sc.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize; sc.scaleFactor = Scale; }
            }

            Shot(cam, rt, dir, "01_splash", () => lobby.ShowSplash());
            Shot(cam, rt, dir, "02_dashboard", () => { lobby.SetMyScan(null); lobby.ShowHome(); });
            Shot(cam, rt, dir, "02b_dashboard_scan", () => { lobby.ShowHome(); lobby.SetMyScan("My scan: saved 2 h ago, good for 10 h more"); });
            Shot(cam, rt, dir, "03_loadout_assault", () => lobby.OpenLoadout(null));
            Shot(cam, rt, dir, "07_notice", () => { lobby.ShowHome(); lobby.ShowNotice("UNABLE TO JOIN", "Room full", "This room already has 5 players. Try another room code."); });

            var host = new List<LobbyRow>
            {
                new LobbyRow { Id = "a", Label = "Nova", IsMe = true, IsAdmin = true, Ready = true, Synced = true, Scanned = true },
                new LobbyRow { Id = "b", Label = "Vex", Ready = true, Synced = true, Scanned = true, CanKick = true },
                new LobbyRow { Id = "c", Label = "Lumen", Ready = true, Synced = true, Scanned = true, CanKick = true },
                new LobbyRow { Id = "d", Label = "Ash", Ready = true, Synced = true, Scanned = true, CanKick = true },
            };
            Shot(cam, rt, dir, "10_lobby_host_ready", () => { lobby.ShowHome(); lobby.ShowRoom("Q7M2", host, true, true, true, "4/4 scanned  ·  4/4 ready", true); });

            var guest = new List<LobbyRow>
            {
                new LobbyRow { Id = "a", Label = "Nova", IsAdmin = true, Ready = true, Synced = true, Scanned = true },
                new LobbyRow { Id = "b", Label = "Vex", IsMe = true, Ready = false, Synced = true, Scanned = true },
                new LobbyRow { Id = "c", Label = "Lumen", Ready = true, Synced = true, Scanned = true },
                new LobbyRow { Id = "d", Label = "Ash", Ready = false, Synced = true, Scanned = false },
                new LobbyRow { Id = "e", Label = "Kira", Ready = false, Synced = false, Scanned = true },
            };
            Shot(cam, rt, dir, "11_lobby_guest", () => { lobby.ShowHome(); lobby.ShowRoom("Q7M2", guest, false, false, false, "All players must scan and be ready (4/5 scanned  ·  2/5 ready).", false); });

            Debug.Log("[RWS] UI preview written to " + Path.GetFullPath(dir));
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        /// <summary>Renders the in-match HUD (and its settings and leaderboard) over a grey stand-in for the camera picture.</summary>
        public static void RenderHud()
        {
            string dir = Environment.GetEnvironmentVariable("RWS_PREVIEW_DIR") ?? "Builds/Preview";
            Directory.CreateDirectory(dir);
            int W = 1920, H = 1080;
            var camGo = new GameObject("PreviewCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.36f, 0.35f, 0.32f);   // stands in for the camera picture
            cam.orthographic = true;
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;

            var hud = HudController.Create();
            foreach (var c in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                c.renderMode = RenderMode.ScreenSpaceCamera;
                c.worldCamera = cam;
                c.planeDistance = 1f;
                var sc = c.GetComponent<CanvasScaler>();
                if (sc != null) { sc.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize; sc.scaleFactor = 1f; }
            }

            var list = new List<PlayerRow>
            {
                new PlayerRow { Name = "Nova", IsMe = true, Alive = true, Health = 420, Kills = 2, Scanned = true },
                new PlayerRow { Name = "Vex", Alive = true, Health = 180, Kills = 1, Scanned = true },
                new PlayerRow { Name = "Lumen", Alive = false, Health = 0, Kills = 0, Scanned = true },
            };
            Shot(cam, rt, dir, "20_hud", () =>
            {
                hud.SetPlayer(380f, 120f, 18, 30, 999, "Falcon AR30");
                hud.SetWeapons(0, 4);
                hud.SetTimer(172f);
                hud.SetPlayerList(list);
                hud.SetEnemy(true, 260f, "VEX");
                hud.SetTag(0, new Vector2(1100, 640), "Vex", Color.red);
                hud.AddKillFeed("Nova", "Lumen", true);
                hud.AddKillFeed("Vex", "Kira", false);
            });
            Shot(cam, rt, dir, "21_hud_low", () => { hud.SetPlayer(70f, 0f, 0, 30, 999, "Falcon AR30"); hud.SetTimer(21f); });
            Shot(cam, rt, dir, "22_settings", () => hud.ShowSettings(true));
            Shot(cam, rt, dir, "23_results", () =>
            {
                hud.ShowSettings(false);
                hud.ShowResults(new List<ResultRow>
                {
                    new ResultRow { Name = "Nova", Kills = 7, Deaths = 2, IsMe = true },
                    new ResultRow { Name = "Vex", Kills = 5, Deaths = 4 },
                    new ResultRow { Name = "Lumen", Kills = 3, Deaths = 6 },
                }, true);
            });
            Debug.Log("[RWS] HUD preview written to " + Path.GetFullPath(dir));
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        static void Shot(Camera cam, RenderTexture rt, string dir, string name, Action setup)
        {
            setup();
            for (int i = 0; i < 3; i++)   // layout groups and text sizes need a couple of passes
            {
                Canvas.ForceUpdateCanvases();
                foreach (var r in UnityEngine.Object.FindObjectsByType<RectTransform>(FindObjectsSortMode.None))
                    if (r.GetComponent<LayoutGroup>() != null) LayoutRebuilder.ForceRebuildLayoutImmediate(r);
            }
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }
}
#endif
