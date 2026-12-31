using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModPerfLog
{
    [BepInPlugin(Id, "Mod Performance Logger", "1.1.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Id = "com.brikan.seapower.modperformancelogger";
        internal static ManualLogSource Log;
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        ConfigEntry<float> _slowPhysics, _slowFrame; ConfigEntry<string> _detail, _exact; ConfigEntry<bool> _errors;
        Stats _s; Finder _f; Harmony _h; string _dir, _stamp; int _missionProbe = -1, _lastMission, _gc, _skip; double _at, _calm, _save, _check, _census = -1;
        readonly double[] _sec = new double[G.Count]; int _secFrames, _secSteps, _secGc; double _secMax, _secMs, _secPause; readonly StringBuilder _csv = new StringBuilder();
        int _done, _todo, _failed, _watching; string _note = ""; float _noteUntil; bool _mission; Note _ui;

        void Awake()
        {
            Log = Logger;
            _slowPhysics = Config.Bind("Logger", "SlowPhysicsMs", 25f, "Frames with this much physics time (ms) are written to the slow-frames file, with what ran in them.");
            _slowFrame = Config.Bind("Logger", "SlowFrameMs", 80f, "The same for frames that took this long in all (ms).");
            _detail = Config.Bind("Logger", "DetailMods", "", "Names of mods (or their DLLs), separated by ';', whose every method is timed. For a second look at a mod that turned out to be expensive.");
            _errors = Config.Bind("Logger", "TraceErrors", true, "Write down where errors start in methods where a mod has a Harmony finalizer. Such a mod can swallow an error or erase its origin, so no other log shows it.");
            _exact = Config.Bind("Logger", "ExactPlaceIn", "SeaPower.ObjectBase::HandleEngageTasks", "Game methods, separated by ';', in which errors are pinned to a single instruction.");
            StartCoroutine(Run());
        }

        IEnumerator Run()
        {
            // the other mods first: the main menu is up and nothing new was loaded for a while
            while (SceneManager.GetActiveScene().name != "main-menu" && !SceneManager.GetSceneByName("main-menu").isLoaded && Time.realtimeSinceStartup < 600) yield return new WaitForSecondsRealtime(1);
            int n = -1; while (n != AppDomain.CurrentDomain.GetAssemblies().Length) { n = AppDomain.CurrentDomain.GetAssemblies().Length; yield return new WaitForSecondsRealtime(6); }
            string err = null;
            try
            {
                _dir = Path.Combine(Paths.BepInExRootPath, "ModPerformanceLogger"); Directory.CreateDirectory(_dir); _stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm", C);
                _s = new Stats { SlowPhysicsMs = _slowPhysics.Value, SlowFrameMs = _slowFrame.Value }; _f = new Finder(_s); _h = new Harmony(Id);
                foreach (var d in _detail.Value.Split(';')) if (d.Trim().Length > 0) _f.Detail.Add(d.Trim());
                _f.TraceErrors = _errors.Value; foreach (var d in _exact.Value.Split(';')) if (d.Trim().Length > 0) Weaver.Exact.Add(d.Trim());
                Errors.Describe = NameOf; Errors.NameOf = i => _s.Mods[_s.Probes[i].Mod].Name + ": " + _s.Probes[i].Name; Pauses.Start();
                int o = _s.Add(0, "timer", "calibration"), i = _s.Add(0, "timer", "calibration inner"); Probe.Calibrate(o, i);
                _csv.AppendLine("second,frames,physics_steps,frame_ms_avg,frame_ms_max,physics_scripts_ms,physx_ms,update_ms,lateupdate_ms,coroutines_ms,rest_ms,cleanup_ms,gc,time_scale,physics_tick_ms,units,top_mods_in_physics_ms");
            }
            catch (Exception e) { err = e.ToString(); }
            if (err != null) { Log.LogError("not started: " + err); yield break; }
            _ui = gameObject.AddComponent<Note>(); _ui.P = this;
            yield return Weave();
            err = Loop.Install(); if (err != null) { Log.LogError(err); Say(err, 30); yield break; }
            _gc = GC.CollectionCount(0); Loop.EndFrame = EndFrame; Probe.On = true;
            Say("Performance logger ready: " + _done + " methods of " + (_s.Mods.Count - 1) + " mods are timed. Load a mission and play.", 20);
            while (true)
            {   // mods that patch later (at the start of a mission) are picked up too
                yield return new WaitForSecondsRealtime(30);
                _skip = 3; yield return Weave();
            }
        }

        IEnumerator Weave()
        {
            List<Finder.Job> jobs; try { jobs = _f.Find(); } catch (Exception e) { Log.LogError("search: " + e); yield break; }
            if (jobs.Count == 0) yield break;
            _todo = jobs.Count; int k = 0; var sw = Stopwatch.StartNew(); double all = 0; bool first = _done == 0;
            foreach (var j in jobs)
            {
                k++;
                if (j.Untimed)
                {
                    try { Weaver.Watch(_h, j.M); _watching++; }
                    catch (Exception e) { Log.LogDebug("errors not watched: " + j.Name + ": " + e.GetBaseException().Message); }
                }
                else
                {
                    int id = _s.Add(j.Mod, j.Kind, j.Name); if (id < 0) { Log.LogWarning("too many methods, the rest is not timed"); break; }
                    try { Weaver.Weave(_h, j.M, id, j.Watch); _done++; if (j.Watch) _watching++; if (_missionProbe < 0 && j.Name.EndsWith("GameMain.PerformFixedUpdate")) _missionProbe = id; }
                    catch (Exception e) { _failed++; Log.LogDebug("not timed: " + j.Name + ": " + e.GetBaseException().Message); }
                }
                if (sw.ElapsedMilliseconds < (first ? 40 : 8)) continue;
                all += sw.ElapsedMilliseconds; _skip = 3; if (first) Say("Performance logger is getting ready: " + k + " of " + jobs.Count, 3); yield return null; sw.Restart();
            }
            _skip = 3; Log.LogInfo("timing " + _done + " methods (" + jobs.Count + " new in " + (all + sw.ElapsedMilliseconds).ToString("0", C) + " ms, " + _failed + " not possible), watching for errors in " + _watching);
        }

        /// <summary>The game's own name for a unit or weapon, "[1007] (DDG-995) USS Scott".</summary>
        static string NameOf(object o)
        {
            var m = o.GetType().GetMethod("getUIDAndName", Type.EmptyTypes);
            if (m != null) try { if (m.Invoke(o, null) is string s && s.Length > 0) return s; } catch { }
            return o is UnityEngine.Object u ? (u != null ? u.name : "(removed)") + " (" + o.GetType().Name + ")" : o.GetType().Name;
        }

        void Say(string t, float s) { _note = t; _noteUntil = Time.realtimeSinceStartup + s; if (_ui != null) _ui.enabled = true; if (s > 5) Log.LogInfo(t); }
        sealed class Note : MonoBehaviour
        {
            public Plugin P;
            void OnGUI() { if (Time.realtimeSinceStartup > P._noteUntil) { enabled = false; return; } GUI.Box(new Rect(Screen.width / 2f - 360, 8, 720, 26), P._note); }
        }

        /// <summary>Called at the start of the next frame, outside of every timed step.</summary>
        void EndFrame(double ms)
        {
            _at += ms / 1000; int gc = GC.CollectionCount(0), gcs = gc - _gc; _gc = gc;
            if (_missionProbe >= 0 && Calls(_missionProbe) > 0) { _lastMission = Time.frameCount; if (!_mission) { _mission = true; _census = _at + 15; Say("Performance logger is recording", 6); } }
            bool on = _mission && Time.frameCount - _lastMission < 30 && Time.timeScale > 0;
            if (_mission && Time.frameCount - _lastMission > 600) { _mission = false; Save(); }
            if (_skip > 0) _skip--;
            else if (on)
            {
                string where = " | x" + Time.timeScale.ToString("0.##", C) + " | " + DateTime.Now.ToString("HH:mm:ss", C);
                _s.Frame(ms, Loop.FrameMs, Loop.Steps, gcs, _at, where); if (Time.fixedDeltaTime > 0.025f) _s.LowTickSeconds += ms / 1000;
                _secFrames++; _secSteps += Loop.Steps; _secGc += gcs; _secMs += ms; _secMax = Math.Max(_secMax, ms); for (int g = 0; g < G.Count; g++) { double p = Probe.FPause[g] * Stats.Ms; _secPause += p; _sec[g] += Math.Max(0, Loop.FrameMs[g] - p); }
                if (_secMs >= 1000)
                {
                    _csv.AppendFormat(C, "{0:0},{1},{2},{3:0.0},{4:0.0},{5:0.0},{6:0.0},{7:0.0},{8:0.0},{9:0.0},{10:0.0},{16:0.0},{11},{12:0.##},{13:0.0},{14},{15}\n", _at, _secFrames, _secSteps, _secMs / _secFrames, _secMax, _sec[0], _sec[1], _sec[2], _sec[3], _sec[4], _sec[5], _secGc, Time.timeScale, Time.fixedDeltaTime * 1000, _units, _s.TopNow().Replace(',', ' '), _secPause);
                    _secFrames = _secSteps = _secGc = 0; _secMs = _secMax = _secPause = 0; Array.Clear(_sec, 0, G.Count);
                }
                if ((_calm += ms) >= 5000) { _s.CalmHot(_calm / 1000); _calm = 0; }
                if (_census > 0 && _at >= _census) { _census = _at + 240; Census(); _skip = 2; }
                if (_at >= _save) { _save = _at + 20; Save(); }
            }
            if (_at >= _check) { _check = _at + 5; if (!Loop.Present()) { Log.LogInfo("another mod reset Unity's frame: markers set again"); Loop.Install(); } }
        }
        static int Calls(int id) { int n = 0; for (int g = 0; g < G.Count; g++) n += Probe.FCalls[id * G.Count + g]; return n; }

        int _units;
        void Census()
        {
            try
            {
                var by = new Dictionary<string, long[]>(); long[] all = new long[5];
                foreach (var c in FindObjectsByType<Collider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                {
                    if (!c.enabled) continue; string root = c.transform.root.name.Replace("(Clone)", ""); int cut = root.IndexOf('-'); if (cut > 0 && cut < 7 && int.TryParse(root.Substring(0, cut), out _)) root = root.Substring(cut + 1);
                    if (!by.TryGetValue(root, out var v)) by[root] = v = new long[5]; v[0]++; all[0]++;
                    if (c is MeshCollider m && m.sharedMesh != null)
                    {
                        long tri = 0; for (int i = 0; i < m.sharedMesh.subMeshCount; i++) tri += m.sharedMesh.GetIndexCount(i) / 3;
                        v[1]++; all[1]++; if (!m.convex) { v[2]++; all[2]++; v[3] += tri; all[3] += tri; }
                    }
                }
                int bodies = 0, awake = 0; foreach (var r in FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)) { bodies++; if (!r.isKinematic && !r.IsSleeping()) awake++; }
                _units = bodies; var b = new StringBuilder();
                b.AppendFormat(C, "  At {0:0} s: {1} colliders, {2} of them made from meshes ({3} not simplified, {4} triangles), {5} rigid bodies ({6} moving freely)\n", _at, all[0], all[1], all[2], all[3], bodies, awake);
                foreach (var kv in by.OrderByDescending(x => x.Value[3]).ThenByDescending(x => x.Value[0]).Take(25)) b.AppendFormat(C, "  {0,8} triangles, {1,5} colliders  {2}\n", kv.Value[3], kv.Value[0], kv.Key);
                _s.Colliders = b.ToString();
            }
            catch (Exception e) { _s.Colliders = "  could not be counted: " + e.Message; }
        }

        int _writing, _hitchAt, _errorsAt;
        void Save()
        {
            if (_s == null || Interlocked.CompareExchange(ref _writing, 1, 0) != 0) return;
            try
            {
                _s.Header = "Game " + Application.version + ", Unity " + Application.unityVersion + ", written " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", C);
                _s.Setup = "  " + _done + " methods timed, " + _failed + " could not be; errors watched in " + _watching + " methods (" + _f.Unwatched + " could not be); mods with timers: " + string.Join(", ", _s.Mods.Skip(1).Select(m => m.Name + " (" + m.Probes + ")"));
                string report = _s.Report(), csv = _csv.ToString(), hit = _s.Hitches.ToString(_hitchAt, _s.Hitches.Length - _hitchAt); _csv.Clear(); _hitchAt = _s.Hitches.Length; string b = Path.Combine(_dir, _stamp), errors = Errors.Version == _errorsAt ? null : Errors.Details(); _errorsAt = Errors.Version;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { File.WriteAllText(b + "_report.txt", report); if (csv.Length > 0) File.AppendAllText(b + "_seconds.csv", csv); if (hit.Length > 0) File.AppendAllText(b + "_slow-frames.txt", hit); if (errors != null) File.WriteAllText(b + "_errors.txt", errors); }
                    catch (Exception e) { Log.LogWarning("report not written: " + e.Message); }
                    finally { _writing = 0; }
                });
            }
            catch (Exception e) { _writing = 0; Log.LogError("report: " + e); }
        }

        void OnApplicationQuit() { Save(); for (int i = 0; i < 50 && _writing != 0; i++) Thread.Sleep(20); }
        void OnDestroy() { Probe.On = false; Pauses.Stop(); Loop.EndFrame = null; try { if (Loop.Installed > 0) Loop.Remove(); } catch { } }
    }
}
