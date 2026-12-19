#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.Build;

namespace RWS.EditorTools
{
    /// <summary>
    /// Detects the MediaPipe Unity Plugin and adds the RWS_MEDIAPIPE scripting define for iOS, Android and
    /// desktop, which switches MediaPipePoseProvider on. Uses reflection so it compiles without the plugin.
    /// </summary>
    [InitializeOnLoad]
    static class MediaPipeDefineSetter
    {
        const string Define = "RWS_MEDIAPIPE";
        const string PluginType = "Mediapipe.Tasks.Vision.PoseLandmarker.PoseLandmarker";

        static MediaPipeDefineSetter()
        {
            if (!PluginPresent()) return;

            foreach (var target in new[] { NamedBuildTarget.Android, NamedBuildTarget.iOS, NamedBuildTarget.Standalone })
            {
                string current = PlayerSettings.GetScriptingDefineSymbols(target);
                if (current.Contains(Define)) continue;
                PlayerSettings.SetScriptingDefineSymbols(target, string.IsNullOrEmpty(current) ? Define : current + ";" + Define);
            }
        }

        static bool PluginPresent()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetType(PluginType, false) != null) return true;
            }
            return false;
        }
    }
}
#endif
