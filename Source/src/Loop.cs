using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine.LowLevel;

namespace ModPerfLog
{
    /// <summary>Markers between the steps of Unity's frame: how long the physics scripts, the PhysX engine, Update... take.</summary>
    static class Loop
    {
        struct Marker { }
        public static readonly double[] FrameMs = new double[G.Count];
        public static int Steps; public static Action<double> EndFrame; public static int Installed;
        static long _t, _frame; static int _cur = G.Other;

        static int GroupOf(string phase, string step)
        {
            if (step == "ScriptRunBehaviourFixedUpdate") return G.Fixed;
            if (step == "PhysicsFixedUpdate") return G.PhysX;
            if (step == "ScriptRunBehaviourUpdate") return G.Update;
            if (step == "ScriptRunBehaviourLateUpdate") return G.Late;
            if (step.StartsWith("ScriptRunDelayed", StringComparison.Ordinal)) return G.Co;
            return G.Other;
        }

        static void Lap(int next, bool step)
        {
            long t = Stopwatch.GetTimestamp();
            if (_t != 0) FrameMs[_cur] += (t - _t) * Stats.Ms;
            _t = t; _cur = next; if (step) Steps++;
            Probe.SwitchGroup(next);
        }

        static void First()
        {
            try
            {
                Lap(G.Other, false); Probe.TakePausesOut();
                long t = _t; if (_frame != 0) EndFrame?.Invoke((t - _frame) * Stats.Ms);
                _frame = t;
            }
            catch (Exception e) { Probe.On = false; Plugin.Log.LogError("stopped measuring: " + e); EndFrame = null; }
            Array.Clear(FrameMs, 0, G.Count); Steps = 0; Probe.ClearFrame();
        }

        static PlayerLoopSystem Mark(PlayerLoopSystem.UpdateFunction f) => new PlayerLoopSystem { type = typeof(Marker), updateDelegate = f };

        public static bool Present()
        {
            foreach (var p in PlayerLoop.GetCurrentPlayerLoop().subSystemList ?? new PlayerLoopSystem[0])
                if (p.subSystemList != null) foreach (var s in p.subSystemList) if (s.type == typeof(Marker)) return true;
            return false;
        }

        public static string Install()
        {
            var loop = PlayerLoop.GetCurrentPlayerLoop(); bool first = true; int n = 0; bool fixedSeen = false, physSeen = false;
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                var phase = loop.subSystemList[i]; if (phase.subSystemList == null) continue; string pn = phase.type == null ? "" : phase.type.Name; var list = new List<PlayerLoopSystem>();
                foreach (var s in phase.subSystemList)
                {
                    if (s.type == typeof(Marker)) continue;
                    string sn = s.type == null ? "" : s.type.Name; int g = GroupOf(pn, sn); bool stp = g == G.Fixed; fixedSeen |= stp; physSeen |= g == G.PhysX;
                    if (first) { list.Add(Mark(First)); first = false; }
                    list.Add(Mark(() => Lap(g, stp))); list.Add(s); n++;
                }
                if (list.Count > 0) list.Add(Mark(() => Lap(G.Other, false)));
                phase.subSystemList = list.ToArray(); loop.subSystemList[i] = phase;
            }
            if (first || !fixedSeen || !physSeen) return "Unity's frame looks different from what the logger knows (physics step not found)";
            PlayerLoop.SetPlayerLoop(loop); Installed++; _t = 0; _frame = 0;
            Plugin.Log.LogInfo("markers set between " + n + " steps of Unity's frame");
            return null;
        }

        public static void Remove()
        {
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                var phase = loop.subSystemList[i]; if (phase.subSystemList == null) continue;
                phase.subSystemList = Array.FindAll(phase.subSystemList, s => s.type != typeof(Marker)); loop.subSystemList[i] = phase;
            }
            PlayerLoop.SetPlayerLoop(loop);
        }
    }
}
