// Runtime stand-in for UnityEngine.CoreModule, used only by the test harness: the NuGet Unity reference
// assemblies are compile-only (their method bodies throw). Same layout as UnityEngine.Color.
namespace UnityEngine
{
    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public Color(float r, float g, float b) : this(r, g, b, 1f) { }
        public static Color gray => new Color(0.5f, 0.5f, 0.5f, 1f);
    }
}
