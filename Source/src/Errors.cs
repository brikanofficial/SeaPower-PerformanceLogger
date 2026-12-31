using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace ModPerfLog
{
    /// <summary>Where errors start. A mod's finalizer that passes an error on throws it again, and that erases the place it came from; one that
    /// swallows it leaves nothing in any log. The logger's own finalizer runs before theirs and reads the stack trace while it is still whole.</summary>
    public static class Errors
    {
        public sealed class Series { public DateTime From, To; public long Count; }
        public sealed class Place
        {
            public string Type, Message, Trace, Method, Step, Callers, State; public long Count;
            public readonly List<Series> When = new List<Series>(); public int MoreSeries;
            public readonly Dictionary<string, long> Units = new Dictionary<string, long>();
        }
        public static readonly Dictionary<string, Place> Places = new Dictionary<string, Place>();
        public static long Total, Untraced; public static int Version;
        /// <summary>name of the object the method belongs to (a ship, a missile), set by the plugin</summary>
        public static Func<object, string> Describe = o => o.ToString();
        public static Func<int, string> NameOf = id => "#" + id;
        /// <summary>"SeaPower.ObjectBase::HandleEngageTasks" -> the mods with a finalizer there</summary>
        public static readonly Dictionary<string, string> Finalizers = new Dictionary<string, string>();
        const int MaxPlaces = 300, MaxPerSecond = 1000, MaxAlike = 60, MaxSeries = 20;
        static Exception _last; static long _second; static int _inSecond; static readonly Dictionary<KeyValuePair<Type, int>, int> _alike = new Dictionary<KeyValuePair<Type, int>, int>();
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        /// <summary>The finalizer. void: Harmony then passes the error on unchanged.</summary>
        public static void Caught(Exception __exception, object __instance) { if (__exception != null) Note(__exception, __instance); }

        static void Note(Exception e, object o)
        {
            // the same error on its way up through more methods with finalizers: noted where it was caught first
            if (!Probe.On || Environment.CurrentManagedThreadId != Probe.MainThread || ReferenceEquals(e, _last)) return;
            try
            {
                _last = e; Total++; var now = DateTime.Now; long s = now.Ticks / TimeSpan.TicksPerSecond;
                if (s != _second) { _second = s; _inSecond = 0; _alike.Clear(); }
                // a flood from one method must not hide the others: limited per kind of error and running method
                var a = new KeyValuePair<Type, int>(e.GetType(), Probe.Open(1).DefaultIfEmpty(-1).First()); _alike.TryGetValue(a, out int alike); _alike[a] = alike + 1;
                if (alike >= MaxAlike || ++_inSecond > MaxPerSecond) { Untraced++; return; }
                string trace = e.StackTrace ?? "(no stack trace)", method = MethodIn(trace), step = Weaver.StepOf(method), key = e.GetType().FullName + "\n" + step + "\n" + trace;
                if (!Places.TryGetValue(key, out var p))
                {
                    if (Places.Count >= MaxPlaces) { Untraced++; return; }
                    Places[key] = p = new Place { Type = e.GetType().FullName, Message = (e.Message ?? "").Replace("\r", "").Replace("\n", " "), Trace = trace.TrimEnd(), Method = method, Step = step, Callers = string.Join(" < ", Probe.Open(8).Select(NameOf)), State = StateOf(o) };
                }
                p.Count++; Version++;
                var w = p.When.Count > 0 ? p.When[p.When.Count - 1] : null;
                if (w != null && (now - w.To).TotalSeconds <= 1.5) { w.To = now; w.Count++; }
                else if (p.When.Count < MaxSeries) p.When.Add(new Series { From = now, To = now, Count = 1 });
                else p.MoreSeries++;
                if (o != null) { string n; try { n = Describe(o) ?? "?"; } catch { n = o.GetType().Name; } if (p.Units.ContainsKey(n) || p.Units.Count < 20) p.Units[n] = p.Units.TryGetValue(n, out long c) ? c + 1 : 1; }
            }
            catch { Untraced++; }
        }

        /// <summary>The method whose finalizers saw the error = the last one in the trace: "DMD&lt;SeaPower.ObjectBase::HandleEngageTasks&gt;".</summary>
        static string MethodIn(string trace) { var m = Regex.Match(trace, @"DMD<(.+?)>\(", RegexOptions.RightToLeft); return m.Success ? m.Groups[1].Value.TrimStart('?', ' ') : ""; }

        /// <summary>How full the object's lists are, for errors that come from a list.</summary>
        static string StateOf(object o)
        {
            if (o == null) return "";
            try
            {
                var l = new List<string>();
                for (var t = o.GetType(); t != null && t != typeof(object) && !t.FullName.StartsWith("UnityEngine."); t = t.BaseType)
                    foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (typeof(ICollection).IsAssignableFrom(f.FieldType) && !f.Name.Contains("<")) l.Add(f.Name + "=" + (f.GetValue(o) is ICollection c ? c.Count.ToString(C) : "null"));
                return string.Join(", ", l.Take(150));
            }
            catch (Exception e) { return "not readable: " + e.GetType().Name; }
        }

        static string Time(DateTime t) => t.ToString("HH:mm:ss.fff", C);
        static string Short(Place p) { var l = p.Trace.Split('\n'); return string.Join(" < ", l.Take(3).Select(x => Regex.Replace(x.Trim(), @"^at |\s*\(.*?\)\s*\[.*$|\s*\[0x.*$", ""))); }

        /// <summary>The section in the report.</summary>
        public static string Summary()
        {
            var b = new StringBuilder();
            if (Total == 0) return "  none\n";
            b.AppendFormat(C, "  {0} errors from {1} places, seen in the methods where a mod has a finalizer (it can swallow the error or erase its origin). Everything about them is in the errors file.\n", Total, Places.Count);
            foreach (var p in Places.Values.OrderByDescending(p => p.Count).Take(15)) b.AppendFormat(C, "  {0,7}x  {1}, first {2}: {3}\n", p.Count, p.Type.Substring(p.Type.LastIndexOf('.') + 1), Time(p.When[0].From), Short(p));
            if (Untraced > 0) b.AppendFormat(C, "  {0} more were only counted (too many at once)\n", Untraced);
            return b.ToString();
        }

        /// <summary>The errors file.</summary>
        public static string Details()
        {
            var b = new StringBuilder("ERRORS AND WHERE THEY START (the first line of a stack trace is the place)\n");
            foreach (var p in Places.Values.OrderBy(p => p.When[0].From))
            {
                b.AppendFormat(C, "\n{0}x {1}: {2}\n", p.Count, p.Type, p.Message);
                foreach (var w in p.When) b.AppendFormat(C, "  {0} to {1}: {2}x\n", Time(w.From), Time(w.To), w.Count);
                if (p.MoreSeries > 0) b.AppendFormat(C, "  and {0} more after that\n", p.MoreSeries);
                b.Append("  stack trace:\n    ").Append(p.Trace.Replace("\r", "").Replace("\n", "\n    ")).Append('\n');
                if (p.Step.Length > 0) b.Append("  exact place in ").Append(p.Method).Append(": ").Append(p.Step).Append('\n');
                if (p.Units.Count > 0) b.Append("  object: ").Append(string.Join(", ", p.Units.OrderByDescending(u => u.Value).Select(u => u.Key + " (" + u.Value.ToString(C) + "x)"))).Append('\n');
                if (Finalizers.TryGetValue(p.Method, out var f)) b.Append("  finalizers there: ").Append(f).Append('\n');
                if (p.Callers.Length > 0) b.Append("  timed methods running: ").Append(p.Callers).Append('\n');
                if (p.State.Length > 0) b.Append("  its lists, at the first one: ").Append(p.State).Append('\n');
            }
            return b.ToString();
        }
    }
}
