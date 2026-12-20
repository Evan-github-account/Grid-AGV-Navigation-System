using System.Runtime.InteropServices;
using AgvVcs.Core;
using AgvVcs.UI;
using TaskStatus = AgvVcs.Core.TaskStatus;

namespace AgvVcs;

internal static class Program
{
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

    /// <summary>
    /// Map folder: walk up from the exe to find csharp_vcs\maps (same JSON format as the Python build);
    /// if not found (e.g. the exe was copied elsewhere) use the maps folder next to the exe.
    /// </summary>
    public static readonly string MapsDir = FindMapsDir();

    private static string FindMapsDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var m = Path.Combine(d.FullName, "maps");
            if (File.Exists(Path.Combine(m, "demo.json"))) return m;
        }
        return Path.Combine(AppContext.BaseDirectory, "maps");
    }

    /// <summary>Load the demo map; fall back to the built-in DemoMap if the file is missing.</summary>
    internal static World LoadDemo(string path, int seed) => File.Exists(path) ? World.Load(path, seed) : DemoMap.Create(seed);

    /// <summary>
    /// AgvVcs.exe                       open the GUI with maps/demo.json
    /// AgvVcs.exe map.json              open a specific map
    /// AgvVcs.exe --headless 600        run 600 simulated seconds without GUI
    /// AgvVcs.exe --selftest            self test (scenarios + stress test)
    /// AgvVcs.exe --auto                open the GUI, start the simulation and auto-generate tasks
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        string demo = Path.Combine(MapsDir, "demo.json");
        if (args.Length > 0 && (args[0] == "--selftest" || args[0] == "--headless"))
        {
            if (!Console.IsOutputRedirected) AttachConsole(-1);
            if (Console.IsOutputRedirected)
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
            else
                try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (IOException) { }
            Console.WriteLine();
            if (args[0] == "--selftest") return SelfTest.Run(demo);
            if (args[0] == "--headless")
            {
                double secs = args.Length > 1 ? double.Parse(args[1]) : 600;
                var w = LoadDemo(demo, 0);
                w.Params.AutoTasks = true;
                while (w.Time < secs) w.Step();
                foreach (var l in w.Logs.TakeLast(15)) Console.WriteLine($"[{l.time,7:F1}s] {l.msg}");
                Console.WriteLine($"\nSimulated {w.Time:F0} s: {w.FinishedTasks} tasks finished, {w.Scheduler.Tasks.Count} in progress");
                foreach (var a in w.Agvs) Console.WriteLine($"  {a.Name}: at {a.Loc}  battery {a.Energy:F0}%  mileage {a.Mileage} cells");
                return 0;
            }
        }
        bool auto = args.Contains("--auto");
        var files = args.Where(a => !a.StartsWith("--")).ToArray();
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(files.Length > 0 ? files[0] : demo, auto));
        return 0;
    }
}

/// <summary>Headless self test (same scenarios as Python tests/test_sim.py).</summary>
internal static class SelfTest
{
    private static int fails;

    private static void Check(bool ok, string name)
    {
        Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name}");
        if (!ok) fails++;
    }

    private static readonly Dictionary<Agv, int> idleOffAisle = new();

    private static void Run(World w, int ticks)
    {
        var prev = w.Agvs.ToDictionary(a => a, a => a.Loc);
        var faces = w.Racks.ToDictionary(r => r, r => r.Face);
        for (int i = 0; i < ticks; i++)
        {
            w.Step();
            var locs = w.Agvs.Select(a => a.Loc).ToList();
            if (locs.Distinct().Count() != locs.Count) throw new Exception($"collision t={w.Time}");
            foreach (var a in w.Agvs)
            {
                int d = Math.Abs(a.Loc.X - prev[a].X) + Math.Abs(a.Loc.Y - prev[a].Y);
                if (d > 1) throw new Exception($"{a.Name} jumped cells");
                if (d == 1 && a.Heading != Dirs.Between(prev[a], a.Loc)) throw new Exception($"{a.Name} heading does not match travel direction");
                if (a.Dock && a.CurrentRack != null && a.CurrentRack.Location != a.Loc) throw new Exception($"{a.Name} carried rack left behind");
                // state fields: Moving tells where to and how far, Turning tells which way and how much
                var m = a.Motion;
                if (m.Kind == MotionKind.Moving)
                {
                    if (a.Status != AgvStatus.Working) throw new Exception($"{a.Name} moving but status {a.Status}");
                    if (m.Cells > 0)
                    {
                        var planned = a.PlannedAhead();
                        var run = Dirs.StraightRun(planned.Count > 0 ? planned : a.ReceivedPath);
                        if (m.Target != run.target || m.Cells != run.cells) throw new Exception($"{a.Name} Moving target is not the next turning point");
                        if (m.Granted != Math.Min(m.Cells, Dirs.StraightRun(a.ReceivedPath).cells)) throw new Exception($"{a.Name} Moving granted cells wrong");
                    }
                }
                else if (m.Kind == MotionKind.Turning)
                {
                    if (m.Turn is not (90 or -90 or 180)) throw new Exception($"{a.Name} turning by {m.Turn}");
                    if (a.Status != AgvStatus.Rotating) throw new Exception($"{a.Name} turning but status {a.Status}");
                }
                if (a.Action.Kind == ActionKind.RotateRack && a.Action.Turn is not (0 or 90 or -90 or 180))
                    throw new Exception($"{a.Name} rotating rack by {a.Action.Turn}");
                // Idle AGVs must not stay under a rack (storage) or on a station; they must return to the aisle
                bool off = a.CurrentTask == null && !a.Dock && a.Loc.Type is CellType.Storage or CellType.Station;
                idleOffAisle[a] = off ? idleOffAisle.GetValueOrDefault(a) + 1 : 0;
                if (idleOffAisle[a] * w.Params.TickSeconds >= 5) throw new Exception($"{a.Name} idle on {a.Loc.Type} {a.Loc.Label}");
                prev[a] = a.Loc;
            }
            // A rack only turns during the Rotate action at a station, never while the AGV turns on the way
            foreach (var r in w.Racks)
            {
                if (faces.TryGetValue(r, out var f) && f != r.Face && r.Agv?.Status != AgvStatus.Rotating)
                    throw new Exception($"{r.Name} turned outside a Rotate action");
                faces[r] = r.Face;
            }
        }
    }

    /// <summary>Motion / action fields while carrying a rack to a station (same as Python test_state_fields).</summary>
    private static void StateFields(string demo)
    {
        var w = Program.LoadDemo(demo, 2);
        var st = w.Map.StationByName("S2"); st.ProcessTime = 0;
        var rack = w.Racks[5];
        var t = w.Scheduler.AddTask(new RackHookTask(w, st, rack, RackFace.F3));
        w.Params.LiftSeconds = 3.0;
        var motions = new HashSet<MotionKind>();
        var actions = new Dictionary<ActionKind, ActionState>();
        var texts = new HashSet<string>();
        int liftTicks = 0;
        Motion prev = null;
        bool straight = true, rotateOk = true;
        for (int i = 0; i < 300; i++)
        {
            var face = rack.Face;
            w.Step();
            var a = t.Agv;
            if (a == null) continue;
            if (a.Action.Kind == ActionKind.Lift) liftTicks++;
            var m = a.Motion;
            // driving on along a straight run: one Moving to the same turning point, one cell less
            if (prev != null && prev.Kind == MotionKind.Moving && m.Kind == MotionKind.Moving && prev.Cells > 1 &&
                (m.Target != prev.Target || m.Cells != prev.Cells - 1)) straight = false;
            prev = m;
            motions.Add(m.Kind);
            if (a.Action.Active) actions.TryAdd(a.Action.Kind, a.Action);
            // the reported rotation is what really happened to the rack
            if (a.Action.Kind == ActionKind.RotateRack && rack.Face != face &&
                (((int)rack.Face - (int)face) % 4 + 4) % 4 * 90 != ((a.Action.Turn ?? 0) % 360 + 360) % 360) rotateOk = false;
            texts.Add(a.DescribeState());
        }
        Check(motions.Contains(MotionKind.Moving) && motions.Contains(MotionKind.Turning), "state: Moving and Turning reported");
        Check(straight, "state: one Moving per straight run");
        Check(rotateOk, "state: rack rotation angle matches the rack");
        Check(actions.TryGetValue(ActionKind.Lift, out var lift) && lift.Rack == rack.Name, "state: lift action names the rack");
        Check(liftTicks == 6 && Math.Abs((lift?.Left ?? 0) - 3.0) < 1e-9, "state: lift takes lift_seconds (3 s = 6 ticks) with estimate");
        Check(texts.Any(x => x.StartsWith("moving to") && x.Contains("left")) && texts.Any(x => x.Contains("CW")), "state: description texts");
    }

    /// <summary>A task's own process time wins over the station's (same as Python test_process_time_per_task).</summary>
    private static void ProcessTimePerTask(string demo)
    {
        var w = Program.LoadDemo(demo, 1);
        var st = w.Map.StationByName("S1");
        st.ProcessTime = 100;
        var t = (RackHookTask)w.Scheduler.AddTask(new RackHookTask(w, st, w.Racks[0], RackFace.F2, processTime: 4.0));
        double? started = null, left = null;
        bool statusOk = true;
        var texts = new HashSet<string>();
        Agv agv = null;
        for (int i = 0; i < 400; i++)
        {
            w.Step();
            if (t.Processing)
            {
                if (started == null) { started = w.Time; agv = t.Agv; }
                if (agv.Status != AgvStatus.Processing) statusOk = false;
                texts.Add(agv.DescribeState());
                left = t.ProcessLeft();
            }
            if (started != null && !t.Processing) break;
        }
        Check(started != null && w.Time - started < 5.0 && statusOk && left <= 0.5 &&
              texts.Any(x => x.Contains("processing") && x.Contains("left")), "task process time (4 s) overrides the station (100 s)");
    }

    public static int Run(string demo)
    {
        Console.WriteLine("Scenarios");
        {
            var w = Program.LoadDemo(demo, 1);
            var rack = w.Racks[0]; var home = rack.Location;
            w.Scheduler.AddTask(new RackHookTask(w, w.Map.StationByName("S1"), rack, RackFace.F2));
            Run(w, 400);
            Check(w.Scheduler.Tasks.Count == 0 && rack.Location == home, "rack to station, processed, returned automatically");
        }
        {
            var w = Program.LoadDemo(demo, 2);
            var st = w.Map.StationByName("S2"); st.ProcessTime = 0;
            var rack = w.Racks[5];
            var t = w.Scheduler.AddTask(new RackHookTask(w, st, rack, RackFace.F3));
            Run(w, 300);
            Check(t.Status == TaskStatus.ArriveDest && rack.FaceHeading(RackFace.F3) == st.Face && rack.Location == st, "requested rack face turned towards the station");
        }
        {
            var w = Program.LoadDemo(demo, 3);
            var rack = w.Racks[10]; var st = w.Map.StationByName("S3");
            var t = w.Scheduler.AddTask(new RackMoveTask(w, st, rack, RackFace.F1));
            Run(w, 400);
            Check(t.Result == TaskResult.OK && rack.Location == st, "rack dropped, AGV returns to parking");
            var rt = w.Scheduler.AddTask(w.Scheduler.MakeReturnTask(rack));
            Run(w, 400);
            Check(rt.Result == TaskResult.OK && rack.Location.Type == CellType.Storage, "rack returned to storage");
        }
        {
            var w = Program.LoadDemo(demo, 4);
            var agv = w.Agvs[0]; agv.Energy = 20;
            Run(w, 600);
            Check(agv.Energy > 85 && agv.CurrentTask == null && agv.Loc.Type == CellType.Parking, "low battery: auto charge, then parking");
        }
        StateFields(demo);
        {
            var w = Program.LoadDemo(demo, 6);
            foreach (var a in w.Agvs) a.Mode = Mode.Manual;
            Check(w.Agvs[0].Status == AgvStatus.Manual, "manual mode shows as Manual");
            var t = w.Scheduler.AddTask(new RackMoveTask(w, w.Map.StationByName("S1"), w.Racks[0], RackFace.None));
            Run(w, 50);
            Check(t.Agv == null, "AGVs in manual mode get no tasks");
        }
        ProcessTimePerTask(demo);
        {
            var w = Program.LoadDemo(demo, 1);
            var t = (RackHookTask)w.Scheduler.AddTask(new RackHookTask(w, w.Map.StationByName("S1"), w.Racks[0], RackFace.F2, processTime: 0));
            Run(w, 300);
            Check(t.Processing && t.ProcessLeft() == null && t.Agv.DescribeState().Contains("waiting for manual completion"),
                "process time 0 waits for the operator");
        }
        Console.WriteLine("Stress test (10 AGVs, 3000 s; 5 extra AGVs start on empty storage cells and must leave)");
        double worst = 0;
        for (int seed = 0; seed < 4; seed++)
        {
            var w = Program.LoadDemo(demo, seed);
            var occ = w.Racks.Select(r => r.Location).Concat(w.Agvs.Select(a => a.Loc)).ToHashSet();
            foreach (var (n, i) in w.Map.OfType(CellType.Storage).Where(n => !occ.Contains(n)).Take(5).Select((n, i) => (n, i)))
                w.AddAgv($"X{i}", n, Heading.UP, 70);
            w.Params.AutoTasks = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double oldest = 0;
            for (int k = 0; k < 6000; k++)
            {
                Run(w, 1);
                foreach (var t in w.Scheduler.Tasks) oldest = Math.Max(oldest, w.Time - t.CreateTime);
            }
            worst = Math.Max(worst, oldest);
            Console.WriteLine($"  seed{seed}: finished {w.FinishedTasks} tasks, oldest task {oldest:F0}s, wall {sw.Elapsed.TotalSeconds:F1}s");
        }
        Check(worst < 300, "no task stuck for more than 300 s");
        Console.WriteLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
        return fails == 0 ? 0 : 1;
    }
}
