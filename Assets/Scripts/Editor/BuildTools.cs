using System.Linq;
#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Callbacks;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.Management;
using RWS.Game;

namespace RWS.EditorTools
{
    /// <summary>
    /// One-click project setup + iOS build, also callable headless:
    ///   Unity -batchmode -projectPath . -buildTarget iOS -executeMethod RWS.EditorTools.BuildTools.BuildIOS -quit
    /// Menu: RWS > Setup Project, RWS > Build iOS.
    /// </summary>
    public static class BuildTools
    {
        public const string ScenePath = "Assets/Scenes/Main.unity";
        public const string BundleId = "com.rws.realworldshooter";
        const string ModelPath = "Assets/Models/pose_landmarker_lite.bytes";
        const string PhoneModelPath = "Assets/Models/efficientdet_lite2.bytes";
        const string FullPoseModelPath = "Assets/Models/pose_landmarker_full.bytes";   // precise body model for scanning

        // ---------------------------------------------------------------- release (store) builds
        //   RWS_RELEASE=1          store build: Android App Bundle (.aab), signed; no developer text
        //   RWS_SOLO=1             the old one-phone test build (no rooms); every other build plays in rooms
        //   Rooms are hosted on the admin's phone and joined over the same Wi-Fi or the admin's hotspot: no server needed.
        //   RWS_VERSION=1.0.0      version shown in the stores        RWS_BUILD_NUMBER=1   must go up with every upload
        //   Android signing:       RWS_KEYSTORE (path), RWS_KEYSTORE_PASS, RWS_KEY_ALIAS, RWS_KEY_PASS
        static string Env(string name) => System.Environment.GetEnvironmentVariable(name);
        static bool Release => Env("RWS_RELEASE") == "1";
        const int AndroidTargetApi = 36;   // Google Play: new apps and updates must target Android 16 (API 36) from 31 Aug 2026

        static void Fail(string why)
        {
            Debug.LogError("[RWS] " + why);
            if (Application.isBatchMode) EditorApplication.Exit(1);
            throw new BuildFailedException(why);
        }

        [MenuItem("RWS/Setup Project")]
        public static void Setup()
        {
            ConfigurePlayer();
            ConfigureXr(BuildTargetGroup.iOS, "UnityEngine.XR.ARKit.ARKitLoader", "UNITY_XR_ARKIT_LOADER_ENABLED", NamedBuildTarget.iOS);
            ConfigureXr(BuildTargetGroup.Android, "UnityEngine.XR.ARCore.ARCoreLoader", null, NamedBuildTarget.Android);
            CreateScene();
            AssetDatabase.SaveAssets();
            Debug.Log("[RWS] Setup complete.");
        }

        [MenuItem("RWS/Build iOS")]
        public static void BuildIOS()
        {
            Setup();

            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = "Builds/iOS",
                target = BuildTarget.iOS,
                options = BuildOptions.None
            };

            ForceArKitLoaderEnabled();
            BuildReport report = BuildPipeline.BuildPlayer(options);
            Debug.Log($"[RWS] iOS build result: {report.summary.result}, errors: {report.summary.totalErrors}, output: {report.summary.outputPath}");
            if (report.summary.result != BuildResult.Succeeded && Application.isBatchMode)
                EditorApplication.Exit(1);
        }

        /// <summary>The ARKit build processor only knows its loader is on after an editor tick; set it by hand for headless builds.</summary>
        static void ForceArKitLoaderEnabled()
        {
            foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
            {
                foreach (var type in asm.GetTypes())
                {
                    if (type.Name != "ARKitBuildProcessor") continue;
                    var field = type.GetField("loaderEnabled", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    if (field == null) continue;
                    field.SetValue(null, true);
                    Debug.Log("[RWS] ARKit loaderEnabled forced to true.");
                    return;
                }
            }
            Debug.LogWarning("[RWS] Could not find ARKitBuildProcessor.loaderEnabled; ARKit may be missing from the build.");
        }

        [MenuItem("RWS/Build Android")]
        public static void BuildAndroid()
        {
            Setup();
            EditorUserBuildSettings.buildAppBundle = Release;   // Google Play takes App Bundles (.aab), not APKs
            EditorUserBuildSettings.androidBuildSystem = AndroidBuildSystem.Gradle;

            if (Release)
            {
                // upload key: created once by you with keytool (see release/RELEASE.md); passwords come from your shell, never the code
                string ks = Env("RWS_KEYSTORE");
                if (string.IsNullOrEmpty(ks) || !File.Exists(ks)) Fail("Release builds need RWS_KEYSTORE pointing to your upload keystore");
                PlayerSettings.Android.useCustomKeystore = true;
                PlayerSettings.Android.keystoreName = ks;
                PlayerSettings.Android.keystorePass = Env("RWS_KEYSTORE_PASS");
                PlayerSettings.Android.keyaliasName = Env("RWS_KEY_ALIAS");
                PlayerSettings.Android.keyaliasPass = Env("RWS_KEY_PASS");
            }
            else PlayerSettings.Android.useCustomKeystore = false;

            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = Release ? "Builds/Android/RealStrike.aab" : "Builds/Android/RWShooter.apk",
                target = BuildTarget.Android,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            Debug.Log($"[RWS] Android build result: {report.summary.result}, errors: {report.summary.totalErrors}, output: {report.summary.outputPath}");
            if (report.summary.result != BuildResult.Succeeded && Application.isBatchMode)
                EditorApplication.Exit(1);
        }

        const string IconPath = "Assets/Icons/app_icon.png";
        const string IconBgPath = "Assets/Icons/app_icon_bg.png";   // Android adaptive icon: background layer
        const string IconFgPath = "Assets/Icons/app_icon_fg.png";   // Android adaptive icon: foreground layer
        const string IconMonoPath = "Assets/Icons/app_icon_mono.png"; // Android 13+ themed icon: one-colour shape
        const string GunArtFolder = "Assets/Resources/Guns";

        /// <summary>App icon (one 1024 px picture; Unity makes every size) and crisp, uncompressed gun pictures.</summary>
        static void ConfigureArt()
        {
            foreach (var path in new[] { IconPath, IconBgPath, IconFgPath, IconMonoPath }.Concat(Directory.GetFiles(GunArtFolder, "*.png")))
            {
                var imp = AssetImporter.GetAtPath(path.Replace('\\', '/')) as TextureImporter;
                if (imp == null) continue;
                imp.textureType = TextureImporterType.Default;
                imp.mipmapEnabled = false;
                imp.alphaIsTransparency = true;
                imp.npotScale = TextureImporterNPOTScale.None;
                imp.textureCompression = TextureImporterCompression.Uncompressed;
                imp.SaveAndReimport();
            }
            // Figma design: icons stay crisp (uncompressed, no mipmaps); the big photos are compressed to keep the app small
            foreach (var path in Directory.GetFiles("Assets/Resources/Figma/Icons", "*.png"))
            {
                var imp = AssetImporter.GetAtPath(path.Replace('\\', '/')) as TextureImporter;
                if (imp == null) continue;
                imp.textureType = TextureImporterType.Default;
                imp.mipmapEnabled = false;
                imp.alphaIsTransparency = true;
                imp.npotScale = TextureImporterNPOTScale.None;
                imp.textureCompression = TextureImporterCompression.Uncompressed;
                imp.SaveAndReimport();
            }
            foreach (var path in Directory.GetFiles("Assets/Resources/Figma/Photos", "*.png"))
            {
                var imp = AssetImporter.GetAtPath(path.Replace('\\', '/')) as TextureImporter;
                if (imp == null) continue;
                imp.textureType = TextureImporterType.Default;
                imp.mipmapEnabled = false;
                imp.alphaIsTransparency = false;
                imp.npotScale = TextureImporterNPOTScale.None;
                imp.maxTextureSize = 1280;
                imp.textureCompression = TextureImporterCompression.CompressedHQ;
                imp.SaveAndReimport();
            }

            var icon = AssetDatabase.LoadAssetAtPath<Texture2D>(IconPath);
            if (icon != null) PlayerSettings.SetIcons(NamedBuildTarget.Unknown, new[] { icon }, IconKind.Any);
            else Debug.LogWarning("[RWS] App icon missing at " + IconPath);
            ConfigureAndroidIcons(icon);
        }

        /// <summary>
        /// Android launchers cut icons into their own shape (circle, squircle, rounded square). An "adaptive" icon gives them two
        /// layers: a full-bleed background and a foreground kept inside the safe middle, so nothing is clipped and no white plate
        /// is added around it. (This Unity version only has adaptive icons for Android; it makes the older formats from them.)
        /// </summary>
        static void ConfigureAndroidIcons(Texture2D full)
        {
            var bg = AssetDatabase.LoadAssetAtPath<Texture2D>(IconBgPath);
            var fg = AssetDatabase.LoadAssetAtPath<Texture2D>(IconFgPath);
            var mono = AssetDatabase.LoadAssetAtPath<Texture2D>(IconMonoPath);
            var android = NamedBuildTarget.Android;
            if (bg != null && fg != null)
            {
                var adaptive = PlayerSettings.GetPlatformIcons(android, UnityEditor.Android.AndroidPlatformIconKind.Adaptive);
                foreach (var ic in adaptive)
                {
                    // layers: background, foreground, and (Android 13 themed icons) a one-colour version
                    if (ic.minLayerCount >= 3) ic.SetTextures(bg, fg, mono != null ? mono : fg);
                    else ic.SetTextures(bg, fg);
                }
                PlayerSettings.SetPlatformIcons(android, UnityEditor.Android.AndroidPlatformIconKind.Adaptive, adaptive);
            }
            Debug.Log("[RWS] Android icons set: adaptive " + (bg != null && fg != null));
        }

        static void ConfigurePlayer()
        {
            ConfigureArt();
            PlayerSettings.productName = "RealStrike";
            PlayerSettings.companyName = "RWS";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.iOS, BundleId);
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, BundleId);

            // the game is landscape; scanning turns the screen upright. Both must be allowed or iOS refuses the turn.
            // The game itself picks which one (Screen.orientation), so the phone never rotates on its own.
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true;
            PlayerSettings.allowedAutorotateToLandscapeRight = false;
            PlayerSettings.allowedAutorotateToPortrait = true;
            PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;

            PlayerSettings.SetScriptingBackend(NamedBuildTarget.iOS, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetArchitecture(NamedBuildTarget.iOS, 1); // ARM64
            PlayerSettings.iOS.targetOSVersionString = "15.0";
            PlayerSettings.iOS.cameraUsageDescription = "RealStrike uses the camera as your weapon's scope, to see and aim at the other players. The video stays on your phone and is never uploaded.";
            PlayerSettings.iOS.appleEnableAutomaticSigning = true;
            PlayerSettings.iOS.appleDeveloperTeamID = "SV9BLZKSLT"; // your personal team; change if you use another Apple ID
            // phones talk to each other directly on the local network (plain TCP, not HTTP): no web exceptions needed
            PlayerSettings.insecureHttpOption = InsecureHttpOption.NotAllowed;

            PlayerSettings.bundleVersion = string.IsNullOrEmpty(Env("RWS_VERSION")) ? "1.0.0" : Env("RWS_VERSION");
            int buildNumber = int.TryParse(Env("RWS_BUILD_NUMBER"), out int bn) ? bn : 1;
            PlayerSettings.Android.bundleVersionCode = buildNumber;
            PlayerSettings.iOS.buildNumber = buildNumber.ToString();

            // the game cannot work without AR: only offer it to phones that have ARKit / ARCore
            UnityEditor.XR.ARKit.ARKitSettings.GetOrCreateSettings().requirement = UnityEditor.XR.ARKit.ARKitSettings.Requirement.Required;
            UnityEditor.XR.ARCore.ARCoreSettings.GetOrCreateSettings().requirement = UnityEditor.XR.ARCore.ARCoreSettings.Requirement.Required;

            foreach (var t in new[] { NamedBuildTarget.iOS, NamedBuildTarget.Android })
            {
                var list = new System.Collections.Generic.List<string>(PlayerSettings.GetScriptingDefineSymbols(t).Split(';'));
                list.RemoveAll(d => d == "RWS_RELEASE" || d.Length == 0);
                if (Release) list.Add("RWS_RELEASE");
                PlayerSettings.SetScriptingDefineSymbols(t, string.Join(";", list));
            }
            PlayerSettings.allowUnsafeCode = true;

            // Android defaults, for later
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel24;
            PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)AndroidTargetApi;
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.forceInternetPermission = true;   // WebSocket to the relay server
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { UnityEngine.Rendering.GraphicsDeviceType.OpenGLES3 }); // what ARCore camera background expects
        }

        /// <summary>Turns on an AR provider (what you would tick under XR Plug-in Management) for one platform.</summary>
        static void ConfigureXr(BuildTargetGroup group, string loaderType, string loaderDefine, NamedBuildTarget target)
        {
            if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perBuild) || perBuild == null)
            {
                Directory.CreateDirectory("Assets/XR");
                perBuild = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                AssetDatabase.CreateAsset(perBuild, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perBuild, true);
            }

            if (!perBuild.HasSettingsForBuildTarget(group)) perBuild.CreateDefaultSettingsForBuildTarget(group);
            if (!perBuild.HasManagerSettingsForBuildTarget(group)) perBuild.CreateDefaultManagerSettingsForBuildTarget(group);

            perBuild.SettingsForBuildTarget(group).InitManagerOnStart = true;

            var manager = perBuild.ManagerSettingsForBuildTarget(group);
            bool ok = XRPackageMetadataStore.AssignLoader(manager, loaderType, group);
            Debug.Log($"[RWS] {loaderType} assigned: {ok}");

            // The AR package normally adds its define from an editor tick, which never runs in batch mode.
            // Without it the native plug-in is left out of the build and the camera never starts.
            if (!string.IsNullOrEmpty(loaderDefine))
            {
                string defines = PlayerSettings.GetScriptingDefineSymbols(target);
                if (!defines.Contains(loaderDefine))
                    PlayerSettings.SetScriptingDefineSymbols(target, string.IsNullOrEmpty(defines) ? loaderDefine : defines + ";" + loaderDefine);
            }

            EditorUtility.SetDirty(perBuild);
        }

        static void CreateScene()
        {
            Directory.CreateDirectory("Assets/Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var session = new GameObject("AR Session");
            session.AddComponent<ARSession>();

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 50f;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<ARCameraManager>();
            camGo.AddComponent<ARCameraBackground>();


            var game = new GameObject("Game");
            var bootstrap = game.AddComponent<GameBootstrap>();
            // rooms on the local network (hosted by the admin's phone); RWS_SOLO=1 builds the old one-phone test instead
            bootstrap.mode = Env("RWS_SOLO") == "1" ? RWS.Game.PlayMode.SoloTest : RWS.Game.PlayMode.Online;

            var model = AssetDatabase.LoadAssetAtPath<TextAsset>(ModelPath);
            bootstrap.phoneModel = AssetDatabase.LoadAssetAtPath<TextAsset>(PhoneModelPath);
            bootstrap.poseModelFull = AssetDatabase.LoadAssetAtPath<TextAsset>(FullPoseModelPath);
#if RWS_MEDIAPIPE
            bootstrap.poseModel = model;
            bootstrap.useMockPose = model == null;
#else
            bootstrap.poseModel = model;
            bootstrap.useMockPose = true;
#endif

            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        }

        /// <summary>Adds the local-network permission text iOS needs for phones to connect to each other on the Wi-Fi / hotspot.</summary>
        [PostProcessBuild]
        public static void OnPostProcessBuild(BuildTarget target, string path)
        {
            if (target != BuildTarget.iOS) return;
            string plistPath = Path.Combine(path, "Info.plist");
            var plist = new UnityEditor.iOS.Xcode.PlistDocument();
            plist.ReadFromFile(plistPath);
            // the phones in a match connect to each other over the Wi-Fi or the admin's hotspot: iOS asks the player once
            plist.root.SetString("NSLocalNetworkUsageDescription", "RealStrike connects the phones in your match to each other over your Wi-Fi or the host's hotspot.");
            // only standard HTTPS/TLS encryption: exempt from export paperwork (App Store Connect asks otherwise on every upload)
            plist.root.SetBoolean("ITSAppUsesNonExemptEncryption", false);
            plist.WriteToFile(plistPath);

            // Xcode 15+ sandboxes build scripts (blocks Unity's IL2CPP step) and Xcode 26+ verifies framework
            // modules (fails on Unity's headers). Turn both off in every build configuration.
            string pbx = Path.Combine(path, "Unity-iPhone.xcodeproj", "project.pbxproj");
            if (File.Exists(pbx))
            {
                string text = File.ReadAllText(pbx);
                text = text.Replace("ENABLE_USER_SCRIPT_SANDBOXING = YES;", "ENABLE_USER_SCRIPT_SANDBOXING = NO;");
                text = text.Replace("ENABLE_MODULE_VERIFIER = YES;", "ENABLE_MODULE_VERIFIER = NO;");
                if (!text.Contains("ENABLE_USER_SCRIPT_SANDBOXING"))
                    text = text.Replace("buildSettings = {\n", "buildSettings = {\n\t\t\t\tENABLE_USER_SCRIPT_SANDBOXING = NO;\n");
                if (!text.Contains("ENABLE_MODULE_VERIFIER"))
                    text = text.Replace("buildSettings = {\n", "buildSettings = {\n\t\t\t\tENABLE_MODULE_VERIFIER = NO;\n");
                File.WriteAllText(pbx, text);
            }
        }
    }
}
#endif
