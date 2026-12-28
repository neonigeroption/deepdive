using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace DeepDive.Play
{
    internal sealed class Decision
    {
        private const int MaxSay = 1000, MaxMemo = 200;
        private const string Fence = "\u0060\u0060\u0060";
        public string Say, Scene, Act, Memo;
        public int X, Y;

        public static Decision Parse(string raw, int w, int h, bool chatOnly)
        {
            string s = Unwrap(raw);
            CheckSingleObject(s);
            object obj;
            try { obj = new JavaScriptSerializer().DeserializeObject(s); }
            catch (Exception) { throw Bad(); }
            IDictionary<string, object> d = obj as IDictionary<string, object>;
            if (d == null || d.Count != 6) throw Bad();
            string say = AsString(Get(d, "say")), scene = AsString(Get(d, "scene"));
            string act = AsString(Get(d, "act")), memo = AsString(Get(d, "memo"));
            int x = AsInt(Get(d, "x")), y = AsInt(Get(d, "y"));
            if (String.IsNullOrWhiteSpace(say) || say.Length > MaxSay || memo.Length > MaxMemo) throw Bad();
            if (w <= 0 || h <= 0 || x < 0 || y < 0 || x >= w || y >= h) throw Bad();
            switch (scene)
            {
                case "table": case "dialog": case "menu": case "room": case "wait": case "unknown": break;
                default: throw Bad();
            }
            switch (act)
            {
                case "click": case "hover": case "wait": case "ask": case "enter": case "space":
                case "walk": case "interact": case "up": case "down": case "left": case "right": break;
                default: throw Bad();
            }
            if ((chatOnly || scene == "unknown" || scene == "wait") && act != "ask" && act != "wait") throw Bad();
            if (act=="walk" && scene!="room") throw Bad();
            if (scene=="menu" && act!="ask" && act!="wait" && act!="down" && act!="enter") throw Bad();
            Decision r = new Decision();
            r.Say = say; r.Scene = scene; r.Act = act; r.Memo = memo; r.X = x; r.Y = y;
            return r;
        }

        private static string Unwrap(string raw)
        {
            if (raw == null || raw.Length>4096) throw Bad();
            string s = raw.Trim();
            if (s.StartsWith(Fence, StringComparison.Ordinal))
            {
                if (s.Length < 6 || !s.EndsWith(Fence, StringComparison.Ordinal)) throw Bad();
                s = s.Substring(3, s.Length - 6).Trim();
                if (s.StartsWith("json", StringComparison.OrdinalIgnoreCase))
                {
                    if (s.Length > 4 && !char.IsWhiteSpace(s[4])) throw Bad();
                    s = s.Substring(4).Trim();
                }
                if (s.StartsWith(Fence, StringComparison.Ordinal) || s.EndsWith(Fence, StringComparison.Ordinal)) throw Bad();
            }
            else if (s.EndsWith(Fence, StringComparison.Ordinal)) throw Bad();
            return s;
        }

        private static void CheckSingleObject(string s)
        {
            if (s.Length < 2 || s[0] != '{' || s[s.Length - 1] != '}') throw Bad();
            int d = 0; char q = '\0'; bool e = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (q != '\0') { if (e) e = false; else if (c == '\\') e = true; else if (c == q) q = '\0'; continue; }
                if (c == '"' || c == '\'') { q = c; continue; }
                if (c == '{' || c == '[') d++;
                else if (c == '}' || c == ']') { if (--d < 0 || (d == 0 && i != s.Length - 1)) throw Bad(); }
            }
            if (d != 0 || q != '\0') throw Bad();
        }

        private static object Get(IDictionary<string, object> d, string key)
        { if (!d.ContainsKey(key)) throw Bad(); return d[key]; }
        private static string AsString(object v)
        { string s = v as string; if (s == null) throw Bad(); return s; }
        private static int AsInt(object v)
        { if (!(v is int)) throw Bad(); return (int)v; }
        private static FormatException Bad()
        { return new FormatException("这步返回了无法验证的操作，已暂停。"); }
    }
}
