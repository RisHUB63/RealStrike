// Minimal stand-ins for the Unity APIs the networking code uses, so it can run on the Mac.
using System.Text.Json;
namespace UnityEngine
{
    public static class JsonUtility
    {
        static readonly JsonSerializerOptions O = new JsonSerializerOptions { IncludeFields = true };
        public static T FromJson<T>(string s) => JsonSerializer.Deserialize<T>(s, O);
        public static string ToJson(object o) => JsonSerializer.Serialize(o, o.GetType(), O);
    }
    public static class Debug
    {
        public static void Log(object m) => System.Console.WriteLine("  [log] " + m);
        public static void LogWarning(object m) => System.Console.WriteLine("  [warn] " + m);
    }
    public static class Random { static readonly System.Random R = new System.Random(); public static int Range(int a, int b) => R.Next(a, b); }
    public struct Vector3 { public float x, y, z; }
}
