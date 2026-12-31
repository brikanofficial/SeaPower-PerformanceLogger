using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;

namespace ModPerfLog
{
    /// <summary>Finds what to time: every way mod code gets called (Harmony patches, scripts, coroutines), and the game's own physics and update methods.</summary>
    sealed class Finder
    {
        public sealed class Job { public MethodBase M; public int Mod; public string Kind, Name; public bool Rewrap, Watch, Untimed; }
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        static readonly HashSet<string> Messages = new HashSet<string> { "FixedUpdate", "Update", "LateUpdate", "OnGUI", "OnCollisionEnter", "OnCollisionStay", "OnCollisionExit", "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit", "OnPreRender", "OnPostRender", "OnPreCull", "OnWillRenderObject", "OnRenderObject", "OnAnimatorMove", "OnAnimatorIK", "OnParticleCollision", "Start", "Awake", "OnEnable", "OnDisable", "OnDestroy" };
        static readonly HashSet<string> GameNames = new HashSet<string> { "FixedUpdate", "OnFixedUpdate", "onFixedUpdate", "PerformFixedUpdate", "fixedUpdate", "OnFixedStep", "CompleteFixedUpdateJobs", "StartFixedUpdateJobs", "ProcessCollision", "OnCollisionEnter", "OnCollisionStay", "OnCollisionExit", "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit", "Update", "LateUpdate", "update", "lazyUpdate", "lateUpdate", "OnUpdate", "onUpdate", "OnUpdateEveryFrame", "OnLazyUpdate", "OnLateUpdate" };

        readonly Stats _s; readonly HashSet<MethodBase> _seen = new HashSet<MethodBase>(); readonly HashSet<Assembly> _asmDone = new HashSet<Assembly>();
        readonly Dictionary<MethodBase, int> _patchCount = new Dictionary<MethodBase, int>(); Dictionary<string, string> _names;
        public readonly List<string> Detail = new List<string>(); public Assembly GameAsm; public int Skipped, Unwatched; public bool TraceErrors = true; readonly HashSet<MethodBase> _watched = new HashSet<MethodBase>();
        public Finder(Stats s) { _s = s; }

        /// <summary>DLL name -> mod name and version, from Keel's report.</summary>
        void ReadKeel()
        {
            _names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var l in File.ReadAllLines(Path.Combine(BepInEx.Paths.BepInExRootPath, "Keel-report.txt")))
                {
                    var m = Regex.Match(l, @"^\[(?!SKIPPED)[A-Z ]+\] (.+?) \([^()]*\) . .*, ([^,]+)\.dll, "); if (m.Success) _names[m.Groups[2].Value] = m.Groups[1].Value;
                }
            }
            catch (Exception e) { Plugin.Log.LogInfo("Keel's report not read (" + e.Message + "): mods are shown by their DLL name"); }
        }

        /// <summary>null = not a mod (the game, Unity, the frameworks, this logger).</summary>
        string ModOf(Assembly a)
        {
            if (a == null || a.IsDynamic || a == typeof(Finder).Assembly) return null;
            string n = a.GetName().Name, loc = ""; try { loc = a.Location ?? ""; } catch { }
            string l = loc.Replace('/', '\\');
            if (l.IndexOf(@"\Managed\", StringComparison.OrdinalIgnoreCase) >= 0 || l.IndexOf(@"\BepInEx\core\", StringComparison.OrdinalIgnoreCase) >= 0 || l.IndexOf(@"\MonoBleedingEdge\", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            if (l.Length == 0 && (n == "mscorlib" || n == "netstandard" || n.StartsWith("System") || n.StartsWith("Unity") || n.StartsWith("Mono.") || n.StartsWith("MonoMod") || n.StartsWith("Harmony") || n.StartsWith("0Harmony") || n.StartsWith("BepInEx") || n == "AnchorChain")) return null;
            string file = l.Length > 0 ? Path.GetFileNameWithoutExtension(l) : n;
            if (_names.TryGetValue(file, out var nice) || _names.TryGetValue(n, out nice)) return nice;
            return n.StartsWith("SeaPowerKeel") ? "Keel" : n;
        }

        static IEnumerable<Type> TypesOf(Assembly a) { try { return a.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); } catch { return new Type[0]; } }
        static MethodInfo[] MethodsOf(Type t) { try { return t.GetMethods(All); } catch { return new MethodInfo[0]; } }
        static string Nice(MethodBase m)
        {
            var t = m.DeclaringType; string tn = t == null ? "?" : (t.FullName ?? t.Name);
            var c = Regex.Match(tn, @"^(.*)[+/]<(\w+)>d__\d+$"); if (c.Success) return c.Groups[1].Value + "." + c.Groups[2].Value + " (coroutine)";
            return tn.Replace("SeaPower.", "") + "." + m.Name;
        }

        void Add(List<Job> jobs, MethodBase m, int mod, string kind, string name = null, bool rewrap = false)
        {
            if (m == null || !_seen.Add(m)) return;
            if (!Weaver.Usable(m, out _) || Weaver.Size(m) <= (rewrap ? 0 : 1)) { Skipped++; return; }
            jobs.Add(new Job { M = m, Mod = mod, Kind = kind, Name = name ?? Nice(m), Rewrap = rewrap });
        }

        /// <summary>New methods since the last call. The order matters: a mod's patch methods first, then the patched method, whose wrapper is built anew
        /// and so calls the timed versions even of patch methods short enough to be copied into it.</summary>
        public List<Job> Find()
        {
            var jobs = new List<Job>(); if (_names == null) ReadKeel();
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (_asmDone.Contains(a)) continue; _asmDone.Add(a);
                if (a.GetName().Name == "Seapower-Scripts") { GameAsm = a; continue; }
                string name = ModOf(a); if (name == null) continue;
                int mod = _s.Mod(name); bool detail = Detail.Any(d => string.Equals(d, a.GetName().Name, StringComparison.OrdinalIgnoreCase) || name.StartsWith(d, StringComparison.OrdinalIgnoreCase));
                foreach (var t in TypesOf(a))
                {
                    bool mono, iter; try { if (t.ContainsGenericParameters) continue; mono = typeof(MonoBehaviour).IsAssignableFrom(t); iter = t.Name.Contains(">d__") && typeof(IEnumerator).IsAssignableFrom(t); } catch { continue; }
                    if (!mono && !iter && !detail) continue;
                    foreach (var m in MethodsOf(t))
                        if (mono && Messages.Contains(m.Name) && !m.IsStatic) Add(jobs, m, mod, "script");
                        else if (iter && m.Name == "MoveNext") Add(jobs, m, mod, "coroutine");
                        else if (detail && Weaver.Size(m) > 40) Add(jobs, m, mod, "detail");
                }
            }
            var originals = new List<MethodBase>(); try { originals = Harmony.GetAllPatchedMethods().ToList(); } catch (Exception e) { Plugin.Log.LogWarning("patched methods: " + e.Message); }
            foreach (var o in originals)
            {
                Patches pi; try { pi = Harmony.GetPatchInfo(o); } catch { continue; } if (pi == null) continue;
                var list = pi.Prefixes.Select(p => (p, "prefix")).Concat(pi.Postfixes.Select(p => (p, "postfix"))).Concat(pi.Finalizers.Select(p => (p, "finalizer"))).Where(x => x.p.owner != Plugin.Id).ToList();
                int count = list.Count + pi.Transpilers.Count(p => p.owner != Plugin.Id); if (count == 0 || (_patchCount.TryGetValue(o, out int had) && had == count)) continue;
                _patchCount[o] = count; string target = Nice(o); bool small = false, foreignCode = false;
                foreach (var (p, kind) in list)
                {
                    MethodInfo pm; try { pm = p.PatchMethod; } catch { continue; } string mn = pm?.DeclaringType == null ? null : ModOf(pm.DeclaringType.Assembly); if (mn == null) continue;
                    if (!_seen.Contains(pm) && Weaver.Size(pm) < 32) small = true;
                    Add(jobs, pm, _s.Mod(mn), kind, Nice(pm) + " on " + target, true);
                }
                foreach (var p in pi.Transpilers)
                {   // calls a transpiler puts into the game go to methods of its own class as a rule
                    MethodInfo pm; try { pm = p.PatchMethod; } catch { continue; } string mn = pm?.DeclaringType == null ? null : ModOf(pm.DeclaringType.Assembly); if (mn == null) continue;
                    foreignCode = true; int mod = _s.Mod(mn);
                    foreach (var m in MethodsOf(pm.DeclaringType)) if (m != pm && m.IsStatic && !typeof(IEnumerable).IsAssignableFrom(m.ReturnType) && Weaver.Size(m) > 24 && !m.IsSpecialName) Add(jobs, m, mod, "hook", Nice(m) + " (called inside " + target + ")", true);
                }
                // a method that a mod rewrote is rebuilt only where the logger needs its time
                bool game = GameAsm != null && o.DeclaringType != null && o.DeclaringType.Assembly == GameAsm;
                int before = jobs.Count;
                if (game && (GameNames.Contains(o.Name) || (!foreignCode && (small || Weaver.Size(o) > 60)))) Add(jobs, o, Stats.Game, "patched by a mod", target);
                // a mod's finalizer can swallow an error or erase where it started: the logger looks at it first
                if (!TraceErrors || !list.Any(x => x.Item2 == "finalizer")) continue;
                Errors.Finalizers[Weaver.FullName(o)] = string.Join(", ", list.Where(x => x.Item2 == "finalizer").Select(x => { try { return ModOf(x.p.PatchMethod.DeclaringType.Assembly) ?? x.p.owner; } catch { return x.p.owner; } }).Distinct());
                if (_watched.Contains(o)) continue;
                if (jobs.Count > before) { jobs[jobs.Count - 1].Watch = true; _watched.Add(o); }
                else if (Weaver.Usable(o, out _) && !(o.DeclaringType?.IsValueType ?? false) && (!foreignCode || Weaver.Has(o))) { jobs.Add(new Job { M = o, Mod = Stats.Game, Kind = "errors only", Name = target, Watch = true, Untimed = true }); _watched.Add(o); }
                else Unwatched++;
            }
            if (GameAsm != null && !_gameDone)
            {
                _gameDone = true;
                foreach (var t in TypesOf(GameAsm))
                {
                    try { if (t.ContainsGenericParameters || t.Name.Contains("TestRecorder")) continue; } catch { continue; }
                    foreach (var m in MethodsOf(t)) if (GameNames.Contains(m.Name) && Weaver.Size(m) > 6) Add(jobs, m, Stats.Game, "game");
                }
            }
            return jobs;
        }
        bool _gameDone;
    }
}
