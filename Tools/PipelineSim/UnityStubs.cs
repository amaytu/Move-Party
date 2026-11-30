// Stand-ins mínimos da Unity, só para compilar e rodar a matemática do jogo fora do editor.
using System;
using System.Reflection;
namespace UnityEngine
{
    public struct Vector2 {
        public float x, y; public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static Vector2 zero => new Vector2(0,0); public static Vector2 up => new Vector2(0,1); public static Vector2 down => new Vector2(0,-1);
        public static Vector2 left => new Vector2(-1,0); public static Vector2 right => new Vector2(1,0); public static Vector2 one => new Vector2(1,1);
        public float magnitude => MathF.Sqrt(x*x+y*y); public float sqrMagnitude => x*x+y*y;
        public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x+b.x,a.y+b.y);
        public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x-b.x,a.y-b.y);
        public static Vector2 operator *(Vector2 a, float s) => new Vector2(a.x*s,a.y*s);
        public static Vector2 operator /(Vector2 a, float s) => new Vector2(a.x/s,a.y/s);
        public static bool operator ==(Vector2 a, Vector2 b) => (a-b).sqrMagnitude < 1e-10f;
        public static bool operator !=(Vector2 a, Vector2 b) => !(a==b);
        public override bool Equals(object o) => o is Vector2 v && v==this; public override int GetHashCode() => x.GetHashCode()^y.GetHashCode();
        public static float Distance(Vector2 a, Vector2 b) => (a-b).magnitude;
        public static float Dot(Vector2 a, Vector2 b) => a.x*b.x+a.y*b.y;
        public override string ToString() => $"({x:F2}, {y:F2})";
    }
    public struct Vector3 {
        public float x, y, z; public Vector3(float x, float y, float z) { this.x=x; this.y=y; this.z=z; }
        public static Vector3 zero => new Vector3(0,0,0); public static Vector3 right => new Vector3(1,0,0); public static Vector3 up => new Vector3(0,1,0); public static Vector3 down => new Vector3(0,-1,0);
        public float magnitude => MathF.Sqrt(x*x+y*y+z*z); public float sqrMagnitude => x*x+y*y+z*z;
        public Vector3 normalized { get { float m = magnitude; return m > 1e-6f ? this/m : zero; } }
        public void Normalize() { this = normalized; }
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);
        public static Vector3 operator -(Vector3 a) => new Vector3(-a.x,-a.y,-a.z);
        public static Vector3 operator *(Vector3 a, float s) => new Vector3(a.x*s,a.y*s,a.z*s);
        public static Vector3 operator *(float s, Vector3 a) => a*s;
        public static Vector3 operator /(Vector3 a, float s) => new Vector3(a.x/s,a.y/s,a.z/s);
        public static float Dot(Vector3 a, Vector3 b) => a.x*b.x+a.y*b.y+a.z*b.z;
        public static Vector3 Cross(Vector3 a, Vector3 b) => new Vector3(a.y*b.z-a.z*b.y, a.z*b.x-a.x*b.z, a.x*b.y-a.y*b.x);
        public static float Distance(Vector3 a, Vector3 b) => (a-b).magnitude;
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) { t = Mathf.Clamp01(t); return a + (b-a)*t; }
        public override string ToString() => $"({x:F3}, {y:F3}, {z:F3})";
    }
    public struct Vector4 { public float x,y,z,w; public Vector4(float x,float y,float z,float w){this.x=x;this.y=y;this.z=z;this.w=w;} }
    public struct Quaternion {
        public float x,y,z,w; public Quaternion(float x,float y,float z,float w){this.x=x;this.y=y;this.z=z;this.w=w;}
        public static Quaternion identity => new Quaternion(0,0,0,1);
        public static Quaternion AngleAxis(float deg, Vector3 axis) { axis = axis.normalized; float h = deg*Mathf.Deg2Rad*0.5f; float s = MathF.Sin(h); return new Quaternion(axis.x*s,axis.y*s,axis.z*s,MathF.Cos(h)); }
        public static Quaternion Euler(float x, float y, float z) => AngleAxis(y, Vector3.up) * AngleAxis(x, Vector3.right) * AngleAxis(z, new Vector3(0,0,1));
        public static Quaternion FromToRotation(Vector3 from, Vector3 to) {
            Vector3 f = from.normalized, t = to.normalized; float d = Vector3.Dot(f,t);
            if (d > 0.999999f) return identity;
            if (d < -0.999999f) { Vector3 ax = Vector3.Cross(Vector3.right, f); if (ax.sqrMagnitude < 1e-6f) ax = Vector3.Cross(Vector3.up, f); return AngleAxis(180f, ax); }
            Vector3 c = Vector3.Cross(f,t); var q = new Quaternion(c.x,c.y,c.z,1+d); return Normalize(q);
        }
        public static Quaternion Normalize(Quaternion q) { float m = MathF.Sqrt(q.x*q.x+q.y*q.y+q.z*q.z+q.w*q.w); return new Quaternion(q.x/m,q.y/m,q.z/m,q.w/m); }
        public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => t < 0.5f ? a : b;
        public static Quaternion operator *(Quaternion a, Quaternion b) => new Quaternion(
            a.w*b.x + a.x*b.w + a.y*b.z - a.z*b.y, a.w*b.y - a.x*b.z + a.y*b.w + a.z*b.x,
            a.w*b.z + a.x*b.y - a.y*b.x + a.z*b.w, a.w*b.w - a.x*b.x - a.y*b.y - a.z*b.z);
        public static Vector3 operator *(Quaternion q, Vector3 v) {
            var u = new Vector3(q.x,q.y,q.z); float s = q.w;
            return u*(2f*Vector3.Dot(u,v)) + v*(s*s - Vector3.Dot(u,u)) + Vector3.Cross(u,v)*(2f*s);
        }
    }
    public struct Color { public float r,g,b,a; public Color(float r,float g,float b,float a=1){this.r=r;this.g=g;this.b=b;this.a=a;} public static Color white=>new Color(1,1,1); public static Color black=>new Color(0,0,0); }
    public static class ColorUtility { public static string ToHtmlStringRGB(Color c) => $"{(int)(c.r*255):X2}{(int)(c.g*255):X2}{(int)(c.b*255):X2}"; }
    public static class Mathf {
        public const float PI = MathF.PI; public const float Deg2Rad = PI/180f; public const float Rad2Deg = 180f/PI;
        public static float Max(float a, float b) => MathF.Max(a,b); public static int Max(int a, int b) => Math.Max(a,b);
        public static float Max(params float[] v) { float m = v[0]; foreach (var x in v) m = MathF.Max(m,x); return m; }
        public static float Min(float a, float b) => MathF.Min(a,b); public static int Min(int a, int b) => Math.Min(a,b);
        public static float Min(params float[] v) { float m = v[0]; foreach (var x in v) m = MathF.Min(m,x); return m; }
        public static float Clamp(float v, float a, float b) => v < a ? a : v > b ? b : v; public static int Clamp(int v, int a, int b) => v < a ? a : v > b ? b : v;
        public static float Clamp01(float v) => Clamp(v,0,1);
        public static float Abs(float v) => MathF.Abs(v); public static int Abs(int v) => Math.Abs(v);
        public static float Round(float v) => MathF.Round(v); public static int RoundToInt(float v) => (int)MathF.Round(v);
        public static int CeilToInt(float v) => (int)MathF.Ceiling(v); public static int FloorToInt(float v) => (int)MathF.Floor(v);
        public static float Sqrt(float v) => MathF.Sqrt(v); public static float Sin(float v) => MathF.Sin(v); public static float Cos(float v) => MathF.Cos(v);
        public static float Tan(float v) => MathF.Tan(v); public static float Acos(float v) => MathF.Acos(v); public static float Atan2(float y, float x) => MathF.Atan2(y,x);
        public static float Exp(float v) => MathF.Exp(v);
        public static float Lerp(float a, float b, float t) => a + (b-a)*Clamp01(t);
        public static float DeltaAngle(float a, float b) { float d = (b - a) % 360f; if (d > 180f) d -= 360f; if (d < -180f) d += 360f; return d; }
        public static bool Approximately(float a, float b) => MathF.Abs(a-b) < 1e-5f;
    }
    public static class Debug {
        public static bool isDebugBuild => true;
        public static void Log(object m, object c = null) {} public static void LogWarning(object m, object c = null) => Console.WriteLine("WARN " + m);
        public static void LogError(object m, object c = null) => Console.WriteLine("ERR " + m); public static void LogException(Exception e, object c = null) => Console.WriteLine(e);
    }
    public static class Application { public static bool isEditor => true; }
    public static class JsonUtility { public static string ToJson(object o, bool p = false) => throw new NotSupportedException(); public static T FromJson<T>(string s) => throw new NotSupportedException(); }
    public class Object { public string name; public static void DestroyImmediate(Object o) {} }
    public class ScriptableObject : Object { public static T CreateInstance<T>() where T : ScriptableObject, new() => new T(); }
    public class Component : Object {} public class Behaviour : Component {} public class MonoBehaviour : Behaviour {}
    public class GameObject : Object { public GameObject(string n) { name = n; } public T AddComponent<T>() where T : Component, new() => new T(); }
    public class Sprite : Object {}
    [AttributeUsage(AttributeTargets.All)] public class SerializeField : Attribute {}
    [AttributeUsage(AttributeTargets.All)] public class TooltipAttribute : Attribute { public TooltipAttribute(string s){} }
    [AttributeUsage(AttributeTargets.All)] public class HeaderAttribute : Attribute { public HeaderAttribute(string s){} }
    [AttributeUsage(AttributeTargets.All)] public class RangeAttribute : Attribute { public RangeAttribute(float a, float b){} }
    [AttributeUsage(AttributeTargets.All)] public class MinAttribute : Attribute { public MinAttribute(float a){} }
    [AttributeUsage(AttributeTargets.All)] public class TextAreaAttribute : Attribute { public TextAreaAttribute(){} public TextAreaAttribute(int a, int b){} }
    [AttributeUsage(AttributeTargets.All)] public class AddComponentMenu : Attribute { public AddComponentMenu(string s){} }
    [AttributeUsage(AttributeTargets.All)] public class DefaultExecutionOrder : Attribute { public DefaultExecutionOrder(int o){} }
    [AttributeUsage(AttributeTargets.All)] public class CreateAssetMenuAttribute : Attribute { public string fileName, menuName; public int order; }
}
namespace UnityEditor
{
    // SerializedObject mínimo: escreve campos privados por reflexão (usado pelos testes).
    public class SerializedObject { readonly object t; public SerializedObject(object t){this.t=t;} public SerializedProperty FindProperty(string n) => new SerializedProperty(t, t.GetType().GetField(n, BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance)); public void ApplyModifiedPropertiesWithoutUndo(){} }
    public class SerializedProperty { readonly object t; readonly FieldInfo f; public SerializedProperty(object t, FieldInfo f){this.t=t;this.f=f;}
        public int intValue { set => f.SetValue(t, value); } public string stringValue { set => f.SetValue(t, value); } }
}
namespace Imitacoes.UI
{
    // Igual ao ScoreRow do GameUI.cs (o GameUI inteiro depende de TextMeshPro).
    public readonly struct ScoreRow { public readonly Imitacoes.Config.PlayerConfig Player; public readonly float Score; public readonly string Tag;
        public ScoreRow(Imitacoes.Config.PlayerConfig player, float score, string tag = "") { Player = player; Score = score; Tag = tag; } }
}
