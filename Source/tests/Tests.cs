using System; using System.Collections.Generic; using System.Diagnostics; using System.Linq; using System.Reflection; using System.Reflection.Emit; using System.Runtime.CompilerServices; using System.Threading; using HarmonyLib; using ModPerfLog;
class Victim {
  public int N;
  [MethodImpl(MethodImplOptions.NoInlining)] public void OnFixedUpdate() { Tests.Spin(4); Inner(); }
  [MethodImpl(MethodImplOptions.NoInlining)] public void Inner() { Tests.Spin(2); }
  public int Many(int a) { if (a == 0) return 1; try { if (a == 1) return 2; if (a == 3) throw new InvalidOperationException(); } finally { N++; } switch (a) { case 5: return 50; default: return a * 2; } }
  public int Rec(int d) { if (d == 0) { Tests.Spin(3); return 0; } return 1 + Rec(d - 1); }
  public void Boom() { Tests.Spin(1); throw new InvalidOperationException(); }
  public void Catches() { try { Boom(); } catch (InvalidOperationException) { } Tests.Spin(2); }
  [MethodImpl(MethodImplOptions.NoInlining)] public int Tiny() => N;
}
class Ship {
  public List<int> _orders = new List<int> { 1, 2 }; public string Name = "Scott"; public int Mode;
  public string getUIDAndName() => "[1007] " + Name;
  [MethodImpl(MethodImplOptions.NoInlining)] static int Helper(List<int> l, int i) => l[i];
  // Mode 1: a helper reads past the list, 2: the method itself does (its 2nd list read), 3: nothing goes wrong
  [MethodImpl(MethodImplOptions.NoInlining)] public int Orders() { int s = 0; for (int i = 0; i < _orders.Count; i++) s += i; try { s += _orders[0]; } finally { Mode += 0; } if (Mode == 1) s += Helper(_orders, 9); if (Mode == 2) s += _orders[_orders.Count + 3]; s += string.Concat("a", s.ToString()).Length; return s; }
  [MethodImpl(MethodImplOptions.NoInlining)] public int EveryFrame() => Orders();
  [MethodImpl(MethodImplOptions.NoInlining)] public int Swallowed() { object o = null; return o.GetHashCode(); }
  [MethodImpl(MethodImplOptions.NoInlining)] public void Work(double ms, bool clean) { Tests.Spin(ms / 2); if (clean) GC.Collect(); Tests.Spin(ms / 2); }
  [MethodImpl(MethodImplOptions.NoInlining)] public void Outer(double ms, bool clean) { Tests.Spin(1); Work(ms, clean); }
}
static class ModB { public static Exception Pass(Exception __exception) => __exception; public static Exception Eat(Exception __exception) => null; }
static class ModA { public static void Prefix() { Tests.Spin(5); } public static void Postfix(Victim __instance, ref int __state) { Tests.Spin(1); __state = 1; }
  public static IEnumerable<CodeInstruction> T(IEnumerable<CodeInstruction> c) { yield return new CodeInstruction(OpCodes.Call, typeof(ModA).GetMethod("Hook")); foreach (var i in c) yield return i; }
  public static void Hook() { Tests.Spin(2); } }
static class Tests {
  static int fails; static Stats S = new Stats(); static Harmony H = new Harmony("t");
  public static void Spin(double ms) { long e = Stopwatch.GetTimestamp() + (long)(ms * Stopwatch.Frequency / 1000); while (Stopwatch.GetTimestamp() < e) { } }
  static void Ok(bool b, string n) { Console.WriteLine((b ? "ok   " : "FAIL ") + n); if (!b) fails++; }
  static bool Near(double a, double b, double tol = 0.6) => Math.Abs(a - b) <= tol;
  static MethodInfo M<T>(string n) => typeof(T).GetMethod(n); static MethodInfo A(string n) => typeof(ModA).GetMethod(n);
  static int W(MethodBase m, string mod, string kind = "x") { int id = S.Add(mod == null ? 0 : S.Mod(mod), kind, m.Name); Weaver.Weave(H, m, id); return id; }
  static double Self(int id, int g = G.Fixed) => Probe.FSelf[id * G.Count + g] * Stats.Ms; static double Incl(int id, int g = G.Fixed) => Probe.FIncl[id * G.Count + g] * Stats.Ms;
  [System.Runtime.InteropServices.DllImport("winmm")] static extern int timeBeginPeriod(int ms);
  static void ErrorTests() {
    // two mods pass errors of Orders on, one mod swallows those of Swallowed, one more finalizer sits further up
    var b = new Harmony("modB"); var c = new Harmony("modC"); HarmonyMethod Pass() => new HarmonyMethod(typeof(ModB), "Pass"); b.Patch(M<Ship>("Orders"), finalizer: Pass()); c.Patch(M<Ship>("Orders"), finalizer: Pass()); b.Patch(M<Ship>("EveryFrame"), finalizer: Pass()); b.Patch(M<Ship>("Swallowed"), finalizer: new HarmonyMethod(typeof(ModB), "Eat"));
    var s = new Ship(); int plain = s.Orders(); Weaver.Exact.Add("Ship::Orders"); Errors.Finalizers["Ship::Orders"] = "Mod B, Mod C"; Errors.NameOf = i => S.Probes[i].Name; Errors.Describe = o => ((Ship)o).getUIDAndName();
    foreach (var n in new[] { "Orders", "EveryFrame", "Swallowed" }) { int id = S.Add(0, "x", n); Weaver.Weave(H, M<Ship>(n), id, true); }
    Probe.On = true; Probe.SwitchGroup(G.Update); Ok(s.Orders() == plain && s.EveryFrame() == plain && Errors.Total == 0, "watched methods work as before");
    s.Mode = 1; string outside = ""; for (int i = 0; i < 90; i++) { try { s.EveryFrame(); } catch (ArgumentOutOfRangeException e) { outside = e.StackTrace; } if (i == 45) Thread.Sleep(1010 - DateTime.Now.Millisecond); }
    var p = Errors.Places.Values.FirstOrDefault(); Ok(Errors.Total == 90 && Errors.Places.Count == 1 && p.Count == 90 && p.When.Count == 1 && p.When[0].Count == 90, "90 errors in one series at one place, noted once on their way up");
    Ok(!outside.Contains("Ship.Helper") && p.Trace.Contains("Ship.Helper"), "the mods' finalizers erase the place, the logger still has it: " + p.Trace.Split('\n')[1].Trim()); Ok(p.Units.Count == 1 && p.Units["[1007] Scott"] == 90 && p.State.Contains("_orders=2"), "ship and its lists: " + p.State); Ok(p.Method == "Ship::Orders" && p.Step.Contains("Ship::Helper"), "exact place: " + p.Step); Ok(p.Callers == "Orders < EveryFrame", "timed methods running: " + p.Callers);
    s.Mode = 2; try { s.Orders(); } catch (ArgumentOutOfRangeException) { } p = Errors.Places.Values.Last(); Ok(Errors.Places.Count == 2 && !p.Trace.Contains("Ship.Helper") && p.Step.Contains("get_Item"), "error in the method itself: " + p.Step);
    s.Mode = 0; s.Orders(); Probe.SwitchGroup(G.Update); s.Swallowed(); p = Errors.Places.Values.Last(); Ok(Errors.Places.Count == 3 && p.Type == "System.NullReferenceException" && p.Method == "Ship::Swallowed", "swallowed error is seen too");
    var t = new Thread(() => s.Swallowed()); t.Start(); t.Join(); Probe.On = false; s.Swallowed(); Probe.On = true; Ok(Errors.Total == 92, "other threads and a stopped logger are left out"); Console.WriteLine(Errors.Details()); Probe.SwitchGroup(G.Fixed); Probe.ClearFrame();
    for (int i = 0; i < 1000; i++) { s.Swallowed(); Probe.SwitchGroup(G.Fixed); } Ok(Errors.Total == 1092 && Errors.Untraced > 0, "a flood of errors is only counted: " + Errors.Untraced); long was = Errors.Places.Values.ElementAt(1).Count; s.Mode = 2; try { s.Orders(); } catch (ArgumentOutOfRangeException) { } s.Mode = 0; Ok(Errors.Places.Values.ElementAt(1).Count == was + 1, "and does not hide an error of another method"); Probe.ClearFrame();
  }
  static void PauseTests() {
    timeBeginPeriod(1); Pauses.Start(); var keep = new List<object>(); for (int i = 0; i < 2500000; i++) keep.Add(new object[2]); GC.Collect(); Thread.Sleep(60);
    int work = W(M<Ship>("Work"), "Mod P"), outer = W(M<Ship>("Outer"), null); var s = new Ship(); Probe.On = true; Probe.ClearFrame(); Probe.SwitchGroup(G.Fixed); var c = Stopwatch.StartNew(); GC.Collect(); double gc = c.Elapsed.TotalMilliseconds; Probe.ClearFrame(); Thread.Sleep(20);
    double Max(int id) => Probe.FMax[id * G.Count] * Stats.Ms; double Pause(int g) => Probe.FPause[g] * Stats.Ms;
    void Frame(Action a) { Probe.ClearFrame(); Probe.SwitchGroup(G.Fixed); a(); Probe.SwitchGroup(G.Other); Thread.Sleep(20); Probe.TakePausesOut(); }
    Console.WriteLine("a clean-up takes " + gc.ToString("0.0") + " ms here, watcher wakes every " + Pauses.StepMs.ToString("0.0") + " ms"); Ok(gc > 8, "clean-ups are long enough to test with");
    Frame(() => s.Outer(4, false)); Ok(Probe.HitsN == 0 && Near(Self(work), 4) && Near(Max(work), 4) && Near(Incl(outer), 5), "no clean-up: nothing taken off");
    Frame(() => s.Outer(4, true)); Ok(Probe.HitsN == 1 && Near(Pause(G.Fixed), gc, gc * 0.5 + 2), "clean-up measured: " + Pause(G.Fixed)); Ok(Near(Self(work), 4, 2.5) && Near(Max(work), 4, 2.5) && Near(Incl(work), 4, 2.5), "taken out of the method it hit: self " + Self(work) + " longest " + Max(work)); Ok(Near(Incl(outer), 5, 2.5) && Near(Max(outer), 5, 2.5) && Near(Self(outer), 1), "and out of its caller: incl " + Incl(outer) + " longest " + Max(outer));
    var g = new double[G.Count]; g[G.Fixed] = 5 + Pause(G.Fixed); var st = new Stats { SlowFrameMs = 10 }; st.Mod("Mod P"); foreach (var x in S.Probes) st.Add(0, x.Kind, x.Name); double pm = Pause(G.Fixed); st.Frame(g[0], g, 1, 1, 1, ""); Ok(st.Pauses == 1 && Near(st.PauseMs[G.Fixed], pm) && Near(st.GroupMs[G.Fixed], 5) && st.Probes[work].Pauses == 1 && st.SlowByPause == 1 && st.SlowPhys == 0 && st.HitchCount == 1, "report sums keep it apart"); Console.WriteLine(st.Hitches);
    Frame(() => { s.Work(4, true); s.Work(60, false); }); Ok(Near(Max(work), 60, 2.5) && Near(Self(work), 64, 3), "a really long call keeps its time: " + Max(work));
    Frame(() => s.Work(120, true)); Ok(Near(Self(work), 120, 5), "long work with a clean-up in it: " + Self(work) + ", pause " + Pause(G.Fixed));
    Frame(() => { Spin(2); GC.Collect(); }); Ok(Probe.HitsN == 1 && Probe.Hits[0].Key == -1 && Pause(G.Fixed) > 4, "clean-up outside of timed methods"); Pauses.Stop(); Probe.ClearFrame(); GC.KeepAlive(keep);
  }
  static int Main() {
    int o = S.Add(0, "cal", "outer"), n = S.Add(0, "cal", "inner"); Probe.Calibrate(o, n);
    Console.WriteLine("timer cost ns: inner " + Probe.InnerCost * Stats.Ms * 1e6 + " outer " + Probe.OuterCost * Stats.Ms * 1e6); Ok(Probe.InnerCost > 0 && (Probe.InnerCost + Probe.OuterCost) * Stats.Ms * 1e6 < 1000, "timer costs under 1 us");
    // the mod patches first, then the logger weaves the patch methods and the original (as in the game)
    var mod = new Harmony("modA"); mod.Patch(M<Victim>("OnFixedUpdate"), new HarmonyMethod(A("Prefix")), new HarmonyMethod(A("Postfix")), new HarmonyMethod(A("T")));
    int pre = W(A("Prefix"), "Mod A"), post = W(A("Postfix"), "Mod A"), hook = W(A("Hook"), "Mod A"), org = W(M<Victim>("OnFixedUpdate"), null), inner = W(M<Victim>("Inner"), null);
    int many = W(M<Victim>("Many"), null), rec = W(M<Victim>("Rec"), null), boom = W(M<Victim>("Boom"), null), catches = W(M<Victim>("Catches"), null), tiny = W(M<Victim>("Tiny"), null);
    var v = new Victim(); v.OnFixedUpdate(); Ok(Probe.TouchedN == 0, "switched off: nothing recorded");
    Probe.On = true; Probe.SwitchGroup(G.Fixed); v.OnFixedUpdate();
    Ok(Near(Self(pre), 5) && Near(Self(post), 1) && Near(Self(hook), 2), "mod's prefix, postfix and transpiler hook timed: " + Self(pre) + " " + Self(post) + " " + Self(hook));
    Ok(Near(Self(org), 4) && Near(Self(inner), 2), "game body without mod time: " + Self(org) + " " + Self(inner)); Ok(Near(Incl(org), 8, 1), "inclusive time: " + Incl(org));
    Ok(Probe.Depth == 0 && Probe.FCalls[pre * G.Count] == 1, "stack empty, one call");
    var res = new double[G.Count]; res[G.Fixed] = 40; S.Frame(45, res, 1, 0, 12, ""); Probe.ClearFrame();
    var a = S.Mods[S.Mod("Mod A")]; Ok(Near(a.Phys, 8, 1) && Near(S.Mods[0].Phys, 6, 1), "per mod sums: mod " + a.Phys + " game " + S.Mods[0].Phys); Ok(S.SlowPhys == 1 && S.HitchCount == 1, "slow physics frame noted");
    Ok(v.Many(0) == 1 && v.Many(1) == 2 && v.Many(5) == 50 && v.Many(7) == 14 && v.N == 3 + 0, "returns from try, switch: values kept"); try { v.Many(3); Ok(false, "throws"); } catch (InvalidOperationException) { Ok(v.N == 4, "exception passes through, finally ran"); }
    Ok(Probe.FCalls[many * G.Count] == 5, "5 calls counted"); Probe.SwitchGroup(G.Fixed); Ok(Probe.Depth == 0, "left-over calls cleared at the next step"); Probe.ClearFrame();
    Ok(v.Rec(3) == 3 && Near(Self(rec), 3) && Near(Incl(rec), 3), "recursion counts once: " + Incl(rec)); Probe.ClearFrame();
    long l = Probe.Leaks; v.Catches(); Ok(Probe.Leaks == l + 1 && Probe.LeaksOf[boom] == 1 && Near(Self(boom) + Self(catches), 3) && Near(Incl(catches), 3), "caught exception inside: " + Self(boom) + " " + Self(catches)); Probe.ClearFrame();
    Probe.SwitchGroup(G.PhysX); v.Inner(); Ok(Near(Self(inner, G.PhysX), 2) && Self(inner) == 0, "time goes to the running step of the frame"); Probe.ClearFrame();
    var th = new Thread(() => v.Inner()); th.Start(); th.Join(); Ok(Probe.TouchedN == 0, "other threads are left out");
    Probe.SwitchGroup(G.Update); var sw = Stopwatch.StartNew(); for (int i = 0; i < 300000; i++) v.Tiny(); double tms = sw.Elapsed.TotalMilliseconds; res = new double[G.Count]; res[G.Update] = tms; S.Frame(tms, res, 0, 0, 13, ""); double cor = S.Probes[tiny].Self; Probe.ClearFrame();
    Ok(cor < tms * 0.35, "timer cost taken off a tiny hot method: " + tms.ToString("0.0") + " ms measured, " + cor.ToString("0.0") + " ms left"); Ok(S.CalmHot(5) == 1 && Probe.CountOnly[tiny], "hot tiny method only counted from now on"); v.Tiny(); Ok(Probe.FCalls[tiny * G.Count + G.Update] == 1 && Probe.Depth == 0, "still counted"); Probe.ClearFrame();
    mod.Patch(M<Victim>("OnFixedUpdate"), postfix: new HarmonyMethod(A("Postfix"))); Probe.SwitchGroup(G.Fixed); v.OnFixedUpdate(); Ok(Near(Self(org), 4) && Near(Self(pre), 5), "a mod that patches later keeps the timers"); Probe.ClearFrame();
    ErrorTests(); PauseTests();
    S.Header = "test"; var r = S.Report(); Console.WriteLine(r); Console.WriteLine(S.Hitches); Ok(r.Contains("Mod A"), "report names the mod");
    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED"); return fails; } }
