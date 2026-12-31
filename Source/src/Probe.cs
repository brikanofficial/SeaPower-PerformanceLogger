using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;

namespace ModPerfLog
{
    /// <summary>Where in Unity's frame the time was spent.</summary>
    public static class G
    {
        public const int Fixed = 0, PhysX = 1, Update = 2, Late = 3, Co = 4, Other = 5, Count = 6;
        public static readonly string[] Names = { "physics scripts", "PhysX engine", "Update", "LateUpdate", "coroutines", "rest (rendering, waiting...)" };
    }

    /// <summary>Timers around methods. Self time = without the timed methods called inside, so times of nested mods never count twice.</summary>
    public static class Probe
    {
        public const int MaxProbes = 12000, MaxDepth = 256;
        public static bool On;
        public static int MainThread;
        public static int Group = G.Other;

        // of the running frame, index = probe * G.Count + group
        public static readonly long[] FSelf = new long[MaxProbes * G.Count];
        public static readonly long[] FIncl = new long[MaxProbes * G.Count];
        public static readonly long[] FMax = new long[MaxProbes * G.Count];
        public static readonly int[] FCalls = new int[MaxProbes * G.Count];
        public static readonly int[] FKids = new int[MaxProbes * G.Count];
        public static readonly int[] Touched = new int[MaxProbes * G.Count];
        public static int TouchedN;
        /// <summary>true = called so often that timing it would cost more than it does: only counted</summary>
        public static readonly bool[] CountOnly = new bool[MaxProbes];

        static readonly int[] _id = new int[MaxDepth], _key = new int[MaxDepth];
        static readonly long[] _start = new long[MaxDepth];
        static readonly int[] _hit0 = new int[MaxDepth];

        // Memory clean-ups stop everything, so they land in the middle of whichever method is running. A stretch of time with one in it is
        // noted here and corrected at the end of the frame, when the pause has been measured.
        public struct Hit { public int Key; public long From, To, Pause; }
        struct Call { public int Key, First, End; public long Time; }
        const int MaxHits = 64, MaxCalls = 1024;
        public static readonly Hit[] Hits = new Hit[MaxHits];      // Key -1: outside of every timed method
        static readonly int[] _hitGroup = new int[MaxHits];
        static readonly Call[] _calls = new Call[MaxCalls];
        static int _callsN, _gcSeen; public static int HitsN;
        /// <summary>length of the pauses in each part of the frame, in ticks</summary>
        public static readonly long[] FPause = new long[G.Count];
        static readonly long Long = Stopwatch.Frequency / 1000;    // only a stretch of 1 ms or more is checked for a clean-up
        static long _last;
        static int _sp;
        public static long Leaks, TooDeep;
        /// <summary>calls of a method that ended with an exception (its caller's time after that lands on it until the caller ends)</summary>
        public static readonly int[] LeaksOf = new int[MaxProbes];

        /// <summary>cost of the timer itself in ticks: inside the timed method, and in the one that calls it</summary>
        public static double InnerCost, OuterCost;

        public static int Depth => _sp;
        /// <summary>the timed methods that are running, innermost first</summary>
        public static IEnumerable<int> Open(int max) { for (int i = _sp - 1; i >= 0 && max-- > 0; i--) yield return _id[i]; }

        public static void Enter(int id)
        {
            if (!On || Environment.CurrentManagedThreadId != MainThread) return;
            int k = id * G.Count + Group;
            if (FCalls[k]++ == 0) Touched[TouchedN++] = k;
            if (CountOnly[id]) return;
            if (_sp >= MaxDepth) { TooDeep++; return; }
            long t = Stopwatch.GetTimestamp();
            if (t - _last >= Long) Check(t);
            if (_sp > 0) { int p = _key[_sp - 1]; FSelf[p] += t - _last; FKids[p]++; }
            _id[_sp] = id; _key[_sp] = k; _start[_sp] = t; _hit0[_sp] = HitsN; _sp++;
            _last = t;
        }

        public static void Exit(int id)
        {
            if (!On || _sp == 0 || Environment.CurrentManagedThreadId != MainThread || CountOnly[id]) return;
            int p = _sp - 1;
            while (p >= 0 && _id[p] != id) p--;
            if (p < 0) return;
            long t = Stopwatch.GetTimestamp();
            if (t - _last >= Long) Check(t);
            FSelf[_key[_sp - 1]] += t - _last;
            for (int i = _sp - 1; i > p; i--) { Leaks++; LeaksOf[_id[i]]++; }      // methods that ended with an exception never reach their Exit
            _sp = p;
            _last = t;
            bool nested = false;       // a method inside itself: its inclusive time counts once
            for (int i = 0; i < p; i++) if (_id[i] == id) { nested = true; break; }
            if (nested) return;
            int k = _key[p]; long d = t - _start[p];
            FIncl[k] += d;
            if (HitsN > _hit0[p] && _callsN < MaxCalls) _calls[_callsN++] = new Call { Key = k, First = _hit0[p], End = HitsN, Time = d };
            else if (d > FMax[k]) FMax[k] = d;
        }

        /// <summary>A long stretch without a timer ends: was there a memory clean-up in it?</summary>
        static void Check(long t)
        {
            int n = GC.CollectionCount(0); if (n == _gcSeen) return; _gcSeen = n;
            if (HitsN >= MaxHits) return;
            _hitGroup[HitsN] = Group; Hits[HitsN++] = new Hit { Key = _sp > 0 ? _key[_sp - 1] : -1, From = _last, To = t };
        }

        /// <summary>A new step of Unity's frame: nothing can still be running.</summary>
        public static void SwitchGroup(int g)
        {
            long t = Stopwatch.GetTimestamp(); if (On && t - _last >= Long) Check(t); _last = t;
            while (_sp > 0) { _sp--; Leaks++; LeaksOf[_id[_sp]]++; }
            Group = g;
        }

        /// <summary>At the end of the frame, before it is added up: takes the pauses out of the methods they fell into.</summary>
        public static void TakePausesOut()
        {
            for (int i = 0; i < HitsN; i++)
            {
                long p = Pauses.Length(Hits[i].From, Hits[i].To); Hits[i].Pause = p; FPause[_hitGroup[i]] += p;
                if (Hits[i].Key >= 0) FSelf[Hits[i].Key] = Math.Max(0, FSelf[Hits[i].Key] - p);
            }
            for (int i = 0; i < _callsN; i++)
            {
                var c = _calls[i]; long p = 0; for (int h = c.First; h < c.End; h++) p += Hits[h].Pause;
                FIncl[c.Key] = Math.Max(0, FIncl[c.Key] - p); FMax[c.Key] = Math.Max(FMax[c.Key], c.Time - p);
            }
            _callsN = 0;
        }

        public static void ClearFrame()
        {
            for (int i = 0; i < TouchedN; i++) { int k = Touched[i]; FSelf[k] = 0; FIncl[k] = 0; FMax[k] = 0; FCalls[k] = 0; FKids[k] = 0; }
            TouchedN = 0; _sp = 0; HitsN = 0; _callsN = 0; Array.Clear(FPause, 0, G.Count);
            _gcSeen = GC.CollectionCount(0); _last = Stopwatch.GetTimestamp();
        }

        /// <summary>Measures the timer with the timer (call before the first real frame; id must be unused).</summary>
        public static void Calibrate(int outer, int inner)
        {
            bool was = On; On = true; MainThread = Environment.CurrentManagedThreadId;
            double bestIn = double.MaxValue, bestOut = double.MaxValue; const int N = 20000;
            for (int r = 0; r < 7; r++)
            {
                ClearFrame();
                Enter(outer);
                for (int i = 0; i < N; i++) { Enter(inner); Exit(inner); }
                Exit(outer);
                bestIn = Math.Min(bestIn, FSelf[inner * G.Count + Group] / (double)N);
                bestOut = Math.Min(bestOut, FSelf[outer * G.Count + Group] / (double)N);
            }
            ClearFrame(); Leaks = 0; On = was; InnerCost = bestIn; OuterCost = bestOut;
        }
    }

    /// <summary>Measures how long a memory clean-up stops the game: a thread that wakes up every millisecond is stopped with everything else.</summary>
    public static class Pauses
    {
        const int Size = 64;
        static readonly long[] From = new long[Size], To = new long[Size];
        static int _n; static volatile bool _run; static long _lastLength;
        static double _stepSum; static long _steps;
        /// <summary>usual time between two wake-ups in ms = how exact the pauses are</summary>
        public static double StepMs => _steps == 0 ? 0 : _stepSum / _steps * 1000 / Stopwatch.Frequency;
        public static int Seen => Volatile.Read(ref _n);

        public static void Start()
        {
            if (_run) return; _run = true;
            new Thread(Watch) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Mod Performance Logger" }.Start();
        }
        public static void Stop() => _run = false;

        static void Watch()
        {
            long last = Stopwatch.GetTimestamp(); int c = GC.CollectionCount(0);
            while (_run)
            {
                Thread.Sleep(1);
                long t = Stopwatch.GetTimestamp(); int k = GC.CollectionCount(0);
                if (k != c) { c = k; int i = _n % Size; From[i] = last; To[i] = t; Volatile.Write(ref _n, _n + 1); }
                else { _stepSum += t - last; _steps++; }
                last = t;
            }
        }

        /// <summary>Pause inside this stretch of the main thread. The clean-up lies in the stretch and in the thread's long sleep, so in what both share.</summary>
        public static long Length(long from, long to)
        {
            long sum = 0; int n = Volatile.Read(ref _n);
            for (int i = Math.Max(0, n - Size); i < n; i++) sum += Math.Max(0, Math.Min(to, To[i % Size]) - Math.Max(from, From[i % Size]));
            if (sum > 0) return _lastLength = sum;
            return Math.Min(to - from, _lastLength > 0 ? _lastLength : to - from);      // the thread did not wake up yet: as long as the last one
        }
    }

    /// <summary>Puts Enter/Exit into a method through Harmony.</summary>
    public static class Weaver
    {
        static readonly Dictionary<MethodBase, int> Ids = new Dictionary<MethodBase, int>();
        static readonly MethodInfo EnterM = typeof(Probe).GetMethod(nameof(Probe.Enter)), ExitM = typeof(Probe).GetMethod(nameof(Probe.Exit));
        static readonly FieldInfo StepF = typeof(Weaver).GetField(nameof(Steps));
        /// <summary>last call reached in the methods of Exact, index = probe</summary>
        public static readonly int[] Steps = new int[Probe.MaxProbes];
        /// <summary>"SeaPower.ObjectBase::HandleEngageTasks": methods that also note which call they have reached, so an error in them can be pinned to one instruction</summary>
        public static readonly HashSet<string> Exact = new HashSet<string>();
        static readonly Dictionary<string, KeyValuePair<int, string[]>> StepText = new Dictionary<string, KeyValuePair<int, string[]>>();
        static readonly HarmonyMethod Fin = new HarmonyMethod(typeof(Errors).GetMethod(nameof(Errors.Caught))) { priority = Priority.First };
        static readonly HarmonyMethod Trans = new HarmonyMethod(typeof(Weaver).GetMethod(nameof(Transpile), BindingFlags.Static | BindingFlags.NonPublic)) { priority = Priority.Last };

        public static bool Has(MethodBase m) => Ids.ContainsKey(m);

        public static bool Usable(MethodBase m, out string why)
        {
            why = null;
            if (m == null) why = "none";
            else if (m.IsAbstract) why = "abstract";
            else if (m.IsGenericMethodDefinition || m.ContainsGenericParameters || (m.DeclaringType != null && (m.DeclaringType.IsGenericType || m.DeclaringType.ContainsGenericParameters))) why = "generic";
            else if ((m.GetMethodImplementationFlags() & (MethodImplAttributes.InternalCall | MethodImplAttributes.Native | MethodImplAttributes.Runtime)) != 0 || (m.Attributes & MethodAttributes.PinvokeImpl) != 0) why = "native";
            return why == null;
        }

        public static int Size(MethodBase m) { try { var b = m.GetMethodBody(); return b == null ? 0 : b.GetILAsByteArray().Length; } catch { return 0; } }

        public static string FullName(MethodBase m) => (m.DeclaringType == null ? "?" : m.DeclaringType.FullName) + "::" + m.Name;

        /// <summary>watch = also look at the errors that leave the method</summary>
        public static void Weave(Harmony h, MethodBase m, int id, bool watch = false)
        {
            Ids[m] = id;
            try { h.Patch(m, transpiler: Trans, finalizer: watch ? Fin : null); } catch { Ids.Remove(m); throw; }
        }
        public static void Watch(Harmony h, MethodBase m) => h.Patch(m, finalizer: Fin);

        public static string StepOf(string method)
        {
            if (!StepText.TryGetValue(method, out var s)) return "";
            int i = Steps[s.Key]; return i < 0 || i >= s.Value.Length ? "before the first call" : "instruction " + i + " of " + s.Value.Length + ", " + s.Value[i];
        }

        static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            if (!Ids.TryGetValue(original, out int id)) { foreach (var c in code) yield return c; yield break; }
            yield return new CodeInstruction(OpCodes.Ldc_I4, id);
            yield return new CodeInstruction(OpCodes.Call, EnterM);
            string name = FullName(original); bool exact = Exact.Contains(name), prefix = false; int n = 0;
            if (exact)
            {
                var all = new List<CodeInstruction>(code); code = all; var text = new string[all.Count];
                for (int i = 0; i < text.Length; i++) text[i] = all[i].opcode + " " + (all[i].operand is MethodBase mb ? FullName(mb) : all[i].operand);
                for (int i = text.Length - 2; i >= 0; i--) if (all[i].opcode.OpCodeType == OpCodeType.Prefix) text[i] += " " + text[i + 1];
                StepText[name] = new KeyValuePair<int, string[]>(id, text);
                foreach (var x in Note(id, -1)) yield return x;
            }
            foreach (var c in code)
            {
                if (exact)
                {   // noted before the call and before a prefix such as constrained.; not at the edge of a try block
                    bool pre = c.opcode.OpCodeType == OpCodeType.Prefix;
                    if (!prefix && c.blocks.Count == 0 && (pre || c.opcode == OpCodes.Call || c.opcode == OpCodes.Callvirt || c.opcode == OpCodes.Newobj))
                    {
                        bool top = true; foreach (var x in Note(id, n)) { if (top) x.MoveLabelsFrom(c); top = false; yield return x; }
                    }
                    prefix = pre; n++;
                }
                if (c.opcode == OpCodes.Ret)
                {   // jumps to the ret (and the end of a try block) must pass the Exit
                    yield return new CodeInstruction(OpCodes.Ldc_I4, id).MoveLabelsFrom(c).MoveBlocksFrom(c);
                    yield return new CodeInstruction(OpCodes.Call, ExitM);
                }
                yield return c;
            }
        }

        static IEnumerable<CodeInstruction> Note(int id, int step)
        {
            yield return new CodeInstruction(OpCodes.Ldsfld, StepF);
            yield return new CodeInstruction(OpCodes.Ldc_I4, id);
            yield return new CodeInstruction(OpCodes.Ldc_I4, step);
            yield return new CodeInstruction(OpCodes.Stelem_I4);
        }
    }
}
