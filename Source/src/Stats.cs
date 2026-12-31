using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ModPerfLog
{
    public sealed class ProbeInfo { public int Mod; public string Name, Kind; public long Calls; public double Self, Incl, Max, PhysSelf, SlowSelf; public long WinCalls; public double WinSelf, HotAvg; public long HotCalls; public int Pauses; }
    public sealed class ModInfo
    {
        public string Name; public int Probes;
        public readonly double[] Total = new double[G.Count]; public double Worst, WorstFrameAt, Slow, Win;
        internal readonly double[] F = new double[G.Count];
        public double Phys => Total[G.Fixed] + Total[G.PhysX];
    }

    /// <summary>Adds the frames up and writes the report. No Unity in here, so it can be tested outside the game.</summary>
    public sealed class Stats
    {
        public const int Game = 0;
        public readonly List<ProbeInfo> Probes = new List<ProbeInfo>();
        public readonly List<ModInfo> Mods = new List<ModInfo> { new ModInfo { Name = "Sea Power itself" } };
        readonly Dictionary<string, int> _modIx = new Dictionary<string, int>();
        public double SlowPhysicsMs = 25, SlowFrameMs = 80;
        public static readonly double Ms = 1000.0 / Stopwatch.Frequency;

        public long Frames, Steps, PhysFrames, SlowPhys, SlowFrames, Gcs, TimerCalls;
        public double Seconds, LowTickSeconds, LateSeconds, SlowPhysMs, SlowUnassigned;
        public readonly double[] GroupMs = new double[G.Count], Covered = new double[G.Count], PauseMs = new double[G.Count];
        public int Pauses, PausesOutside; public long SlowByPause; public double PauseMax;
        readonly List<float> _phys = new List<float>(), _frame = new List<float>();
        public readonly StringBuilder Hitches = new StringBuilder(); public int HitchCount;
        public string Colliders = "", Setup = "", Header = "";
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public int Mod(string name)
        {
            if (!_modIx.TryGetValue(name, out int i)) { i = Mods.Count; Mods.Add(new ModInfo { Name = name }); _modIx[name] = i; }
            return i;
        }
        public int Add(int mod, string kind, string name)
        {
            if (Probes.Count >= Probe.MaxProbes) return -1;
            Probes.Add(new ProbeInfo { Mod = mod, Kind = kind, Name = name }); Mods[mod].Probes++;
            return Probes.Count - 1;
        }

        static double SelfTicks(int k) => Math.Max(0, Probe.FSelf[k] - Probe.FCalls[k] * Probe.InnerCost - Probe.FKids[k] * Probe.OuterCost);

        /// <summary>One frame of a running mission. groupMs = how long each part of Unity's frame took.</summary>
        public void Frame(double frameMs, double[] groupMs, int steps, int gcs, double atSeconds, string where)
        {
            foreach (var m in Mods) Array.Clear(m.F, 0, G.Count);
            double pause = 0; for (int g = 0; g < G.Count; g++) pause += Probe.FPause[g] * Ms;
            double phys = Math.Max(0, groupMs[G.Fixed] + groupMs[G.PhysX] - (Probe.FPause[G.Fixed] + Probe.FPause[G.PhysX]) * Ms);
            bool slowPhys = steps > 0 && phys >= SlowPhysicsMs, slow = slowPhys || frameMs >= SlowFrameMs;
            for (int i = 0; i < Probe.TouchedN; i++)
            {
                int k = Probe.Touched[i], id = k / G.Count, g = k - id * G.Count;
                var p = Probes[id]; int n = Probe.FCalls[k];
                p.Calls += n; p.WinCalls += n;
                if (Probe.CountOnly[id]) { p.HotCalls += n; continue; }
                TimerCalls += n;
                double s = SelfTicks(k) * Ms;
                p.Self += s; p.WinSelf += s; p.Incl += Probe.FIncl[k] * Ms; p.Max = Math.Max(p.Max, Probe.FMax[k] * Ms);
                if (g <= G.PhysX) { p.PhysSelf += s; if (slowPhys) p.SlowSelf += s; }
                var m = Mods[p.Mod]; m.F[g] += s; m.Total[g] += s; Covered[g] += s;
            }
            Frames++; Steps += steps; if (frameMs > 33.4) LateSeconds += (frameMs - 33.4) / 1000; Seconds += frameMs / 1000; Gcs += gcs;
            for (int g = 0; g < G.Count; g++) { double pg = Probe.FPause[g] * Ms; PauseMs[g] += pg; GroupMs[g] += Math.Max(0, groupMs[g] - pg); }
            for (int i = 0; i < Probe.HitsN; i++)
            {
                double p = Probe.Hits[i].Pause * Ms; int k = Probe.Hits[i].Key; Pauses++; PauseMax = Math.Max(PauseMax, p);
                if (k < 0) PausesOutside++; else Probes[k / G.Count].Pauses++;
            }
            if (_frame.Count < 2000000) _frame.Add((float)frameMs);
            if (steps > 0) { PhysFrames++; if (_phys.Count < 2000000) _phys.Add((float)(phys / steps)); }
            double sum = 0;
            foreach (var m in Mods)
            {
                double f = m.F[G.Fixed] + m.F[G.PhysX]; sum += f; m.Win += f;
                if (f > m.Worst) { m.Worst = f; m.WorstFrameAt = atSeconds; }
                if (slowPhys) m.Slow += f;
            }
            if (slowPhys) { SlowPhys++; SlowPhysMs += phys; SlowUnassigned += Math.Max(0, phys - sum); }
            if (frameMs >= SlowFrameMs) { SlowFrames++; if (frameMs - pause < SlowFrameMs) SlowByPause++; }
            if (slow && HitchCount < 3000) WriteHitch(frameMs, groupMs, steps, gcs, atSeconds, where, pause);
        }

        void WriteHitch(double frameMs, double[] g, int steps, int gcs, double at, string where, double pause)
        {
            HitchCount++;
            var b = Hitches; g = g.Select((x, i) => Math.Max(0, x - Probe.FPause[i] * Ms)).ToArray();
            b.AppendFormat(C, "[{0:0.0} s] frame {1:0} ms: physics scripts {2:0.0}, PhysX {3:0.0}, Update {4:0.0}, LateUpdate {5:0.0}, coroutines {6:0.0}, rest {7:0.0}, memory clean-up {11:0.0}; {8} physics step(s), {9} garbage collection(s){10}\n",
                at, frameMs, g[0], g[1], g[2], g[3], g[4], g[5], steps, gcs, where, pause);
            for (int i = 0; i < Probe.HitsN; i++) { var h = Probe.Hits[i]; var hp = h.Key < 0 ? null : Probes[h.Key / G.Count]; b.AppendFormat(C, "    {0,7:0.0} ms  memory clean-up, hit {1}\n", h.Pause * Ms, hp == null ? "outside of the timed methods" : Mods[hp.Mod].Name + ": " + hp.Name); }
            var top = new List<KeyValuePair<double, int>>();
            for (int i = 0; i < Probe.TouchedN; i++) { double s = SelfTicks(Probe.Touched[i]) * Ms; if (s >= 1) top.Add(new KeyValuePair<double, int>(s, Probe.Touched[i])); }
            top.Sort((x, y) => y.Key.CompareTo(x.Key));
            foreach (var t in top.Take(10))
            {
                var p = Probes[t.Value / G.Count];
                b.AppendFormat(C, "    {0,7:0.0} ms  {1,-12} {2}: {3} ({4}x)\n", t.Key, G.Names[t.Value % G.Count].Split(' ')[0], Mods[p.Mod].Name, p.Name, Probe.FCalls[t.Value]);
            }
        }

        /// <summary>Every few seconds: methods called so often that the timer would cost more than they do are only counted from now on.</summary>
        public int CalmHot(double seconds)
        {
            int n = 0;
            for (int i = 0; i < Probes.Count; i++)
            {
                var p = Probes[i];
                if (!Probe.CountOnly[i] && p.WinCalls > 20000 * seconds && p.WinSelf / p.WinCalls < 0.0008) { p.HotAvg = p.WinSelf / p.WinCalls; Probe.CountOnly[i] = true; n++; }
                p.WinCalls = 0; p.WinSelf = 0;
            }
            return n;
        }

        public string TopNow()
        {
            var t = Mods.Skip(1).OrderByDescending(m => m.Win).Take(3).Where(m => m.Win > 0).Select(m => m.Name + "=" + m.Win.ToString("0.0", C)).ToArray();
            foreach (var m in Mods) m.Win = 0;
            return string.Join(" | ", t);
        }

        static float Pct(List<float> sorted, double p) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(p * sorted.Count))];
        static string Pc(double part, double all) => all <= 0 ? "-" : (100 * part / all).ToString("0.0", C) + " %";

        public string Report()
        {
            var b = new StringBuilder(); double st = Math.Max(1, Steps), phys = GroupMs[G.Fixed] + GroupMs[G.PhysX];
            b.AppendLine("MOD PERFORMANCE LOGGER - who uses the physics time").AppendLine(Header);
            if (Steps == 0) { b.AppendLine().AppendLine("No physics step measured yet: load a mission and let it run (unpaused).").AppendLine(Setup); return b.ToString(); }
            var ps = new List<float>(_phys); ps.Sort(); var fs = new List<float>(_frame); fs.Sort();
            b.AppendFormat(C, "\nMeasured: {0:0} s of running mission, {1} frames ({2:0.0} fps), {3} physics steps ({4:0.0} per second), {5} garbage collections\n", Seconds, Frames, Frames / Math.Max(0.001, Seconds), Steps, Steps / Math.Max(0.001, Seconds), Gcs);
            b.AppendLine("All times are without the pauses of memory clean-ups, except the frame times in the next lines; the pauses have their own section, 6.");
            b.AppendFormat(C, "A physics step takes {0:0.00} ms on average; half are under {1:0.0}, 95 % under {2:0.0}, 99 % under {3:0.0}, the worst {4:0} ms\n", phys / st, Pct(ps, .5), Pct(ps, .95), Pct(ps, .99), Pct(ps, 1));
            b.AppendFormat(C, "A frame takes {0:0.0} ms on average; 95 % under {1:0.0}, 99 % under {2:0.0}, the worst {3:0} ms\n", 1000 * Seconds / Math.Max(1, Frames), Pct(fs, .95), Pct(fs, .99), Pct(fs, 1));

            b.AppendFormat(C, "The game ran its slow physics tick (30 instead of 60 steps per second, used under 30 fps) for {0:0} s of {1:0} s; long frames held the mission up by {2:0.0} s in all\n", LowTickSeconds, Seconds, LateSeconds);
            b.AppendLine("\n1. PHYSICS TIME PER MOD (mod code run in the physics step; ms per step, share of all physics time, worst single frame)");
            foreach (var m in Mods.Skip(1).Where(m => m.Phys > 0).OrderByDescending(m => m.Phys))
                b.AppendFormat(C, "  {0,8:0.000} ms {1,7}  worst {2,7:0.0} ms (at {3:0} s)  {4}\n", m.Phys / st, Pc(m.Phys, phys), m.Worst, m.WorstFrameAt, m.Name);
            double mods = Mods.Skip(1).Sum(m => m.Phys);
            b.AppendFormat(C, "  {0,8:0.000} ms {1,7}  = all mods together\n", mods / st, Pc(mods, phys));
            b.AppendFormat(C, "  {0,8:0.000} ms {1,7}  Sea Power's own code (can still be more work because of a mod: more units, more weapons)\n", Mods[0].Phys / st, Pc(Mods[0].Phys, phys));
            double px = Math.Max(0, GroupMs[G.PhysX] - Covered[G.PhysX]), un = Math.Max(0, GroupMs[G.Fixed] - Covered[G.Fixed]);
            b.AppendFormat(C, "  {0,8:0.000} ms {1,7}  the PhysX engine (collisions; grows with colliders, see 5)\n", px / st, Pc(px, phys));
            b.AppendFormat(C, "  {0,8:0.000} ms {1,7}  not assigned (Unity itself and scripts without a timer)\n", un / st, Pc(un, phys));
            b.AppendFormat(C, "  {0,8:0.000} ms          on top of that: memory clean-ups that fell into the physics step\n", (PauseMs[G.Fixed] + PauseMs[G.PhysX]) / st);

            b.AppendFormat(C, "\n2. SLOW PHYSICS: {0} frames with {1:0} ms or more of physics, together {2:0} ms\n", SlowPhys, SlowPhysicsMs, SlowPhysMs);
            foreach (var m in Mods.Where(m => m.Slow >= 0.01 * SlowPhysMs && m.Slow > 0).OrderByDescending(m => m.Slow)) b.AppendFormat(C, "  {0,8:0} ms {1,7}  {2}\n", m.Slow, Pc(m.Slow, SlowPhysMs), m.Name);
            if (SlowPhys > 0) b.AppendFormat(C, "  {0,8:0} ms {1,7}  PhysX engine and not assigned\n", SlowUnassigned, Pc(SlowUnassigned, SlowPhysMs));

            b.AppendLine("\n3. THE WHOLE FRAME PER MOD (ms per frame: physics, Update, LateUpdate, coroutines, rest)");
            double fr = Math.Max(1, Frames);
            foreach (var m in Mods.OrderByDescending(m => m.Total.Sum()).Take(25)) b.AppendFormat(C, "  {0,8:0.000}   {1,7:0.000} {2,7:0.000} {3,7:0.000} {4,7:0.000} {5,7:0.000}  {6}\n", m.Total.Sum() / fr, m.Phys / fr, m.Total[2] / fr, m.Total[3] / fr, m.Total[4] / fr, m.Total[5] / fr, m.Name);
            b.AppendFormat(C, "  {0,8:0.000}   {1,7:0.000} {2,7:0.000} {3,7:0.000} {4,7:0.000} {5,7:0.000}  = the whole frame without clean-ups, measured in Unity's loop\n", GroupMs.Sum() / fr, phys / fr, GroupMs[2] / fr, GroupMs[3] / fr, GroupMs[4] / fr, GroupMs[5] / fr);
            b.AppendFormat(C, "  {0,8:0.000}   {1,7:0.000} {2,7:0.000} {3,7:0.000} {4,7:0.000} {5,7:0.000}  memory clean-ups\n", PauseMs.Sum() / fr, (PauseMs[0] + PauseMs[1]) / fr, PauseMs[2] / fr, PauseMs[3] / fr, PauseMs[4] / fr, PauseMs[5] / fr);

            b.AppendLine("\n4. METHODS WITH THE MOST PHYSICS TIME (own ms per step; calls per step; longest call; with everything inside, ms per step over all of the frame)");
            foreach (var p in Probes.Where(p => p.PhysSelf > 0).OrderByDescending(p => p.PhysSelf).Take(45)) Line(b, p, p.PhysSelf / st, st);
            b.AppendLine("\n   In slow physics frames (own ms in all of them):");
            foreach (var p in Probes.Where(p => p.SlowSelf > 0).OrderByDescending(p => p.SlowSelf).Take(20)) b.AppendFormat(C, "  {0,8:0} ms {1,7}  {2}: {3} [{4}]\n", p.SlowSelf, Pc(p.SlowSelf, SlowPhysMs), Mods[p.Mod].Name, p.Name, p.Kind);
            b.AppendLine("\n   Over the whole frame (own ms per frame; calls per frame):");
            foreach (var p in Probes.Where(p => p.Self > 0).OrderByDescending(p => p.Self).Take(30)) Line(b, p, p.Self / fr, fr);
            var hot = Probes.Where(p => p.HotCalls > 0).OrderByDescending(p => p.HotCalls * p.HotAvg).Take(15).ToList();
            if (hot.Count > 0)
            {
                b.AppendLine("\n   Called so often that they are only counted (estimated ms per frame; their time sits in the method that calls them):");
                foreach (var p in hot) b.AppendFormat(C, "  ~{0,7:0.000}  {1,8:0}x  {2}: {3} [{4}]\n", p.HotCalls * p.HotAvg / fr, p.HotCalls / fr, Mods[p.Mod].Name, p.Name, p.Kind);
            }
            b.AppendLine("\n5. COLLIDERS (what the PhysX engine works on)").AppendLine(Colliders.Length == 0 ? "  not counted yet" : Colliders);
            b.AppendLine("\n6. MEMORY CLEAN-UPS (garbage collections: everything stops until one is over)");
            if (Pauses == 0) b.AppendLine("  none measured");
            else
            {
                b.AppendFormat(C, "  {0} pauses, {1:0.0} ms on average, the longest {2:0} ms, one every {3:0.0} s, {4:0} ms in all\n", Pauses, PauseMs.Sum() / Pauses, PauseMax, Seconds / Pauses, PauseMs.Sum());
                b.AppendFormat(C, "  {0} of the {1} frames with {2:0} ms or more were that slow only because of a clean-up\n", SlowByPause, SlowFrames, SlowFrameMs);
                b.AppendLine("  What was running when one started. The pause is not its fault alone: whoever creates garbage is hit more often, but it needs many hits to mean something.");
                foreach (var m in Probes.Where(p => p.Pauses > 0).GroupBy(p => p.Mod).OrderByDescending(x => x.Sum(p => p.Pauses))) b.AppendFormat(C, "  {0,5}x  {1}: {2}\n", m.Sum(p => p.Pauses), Mods[m.Key].Name, string.Join(", ", m.OrderByDescending(p => p.Pauses).Take(3).Select(p => p.Name + " " + p.Pauses + "x")));
                if (PausesOutside > 0) b.AppendFormat(C, "  {0,5}x  outside of the timed methods\n", PausesOutside);
            }
            b.AppendLine("\n7. ERRORS AND WHERE THEY START").Append(Errors.Summary());
            b.AppendFormat(C, "\n8. ABOUT THE MEASUREMENT\n  The timer costs {0:0} ns a call, about {1:0.00} ms a frame in all; it is already taken off the times above. {2} calls ended with an exception.\n", (Probe.InnerCost + Probe.OuterCost) * Ms * 1e6, TimerCalls * (Probe.InnerCost + Probe.OuterCost) * Ms / fr, Probe.Leaks);
            b.AppendFormat(C, "  The pauses of memory clean-ups are exact to about {0:0.0} ms. {1} of {2} clean-ups were measured, the others fell into the logger's own work or were too short.\n", ModPerfLog.Pauses.StepMs, Pauses, Gcs);
            for (int i = 0; i < Probes.Count; i++) if (Probe.LeaksOf[i] > 0) b.AppendFormat(C, "    {0} exceptions in {1}: {2}; times around it are less exact\n", Probe.LeaksOf[i], Mods[Probes[i].Mod].Name, Probes[i].Name);
            b.AppendLine("  Mod code that the game calls through events, without a Harmony patch or a script of its own, counts as Sea Power's.").AppendLine(Setup);
            return b.ToString();
        }

        void Line(StringBuilder b, ProbeInfo p, double own, double per) => b.AppendFormat(C, "  {0,8:0.000}  {1,8:0.0}x  max {2,7:0.0}  incl {3,8:0.000}  {4}: {5} [{6}]\n", own, p.Calls / per, p.Max, p.Incl / per, Mods[p.Mod].Name, p.Name, p.Kind);
    }
}
