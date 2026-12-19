using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;

namespace AgvVcs.Core;

/// <summary>
/// Simulation world: map, AGVs, racks, chargers, scheduler and manager (the original static VCS.cs class).
/// The original shared a MainLock between many threads; now a single Step() runs: task states -> scheduling -> AGV drivers -> management.
/// The map JSON format is the same as the Python build.
/// </summary>
public class World
{
    public Params Params = new();
    public Random Rng;
    public double Time;
    public long Ticks;
    public int FinishedTasks;   // number of finished (not merged) tasks
    public MapModel Map = new(20, 12);
    public List<Agv> Agvs = new();
    public List<Rack> Racks = new();
    public List<ChargeStation> Chargers = new();
    public Scheduler Scheduler;
    public Manager Manager;
    public IAgvDriver Driver;
    public readonly List<(long seq, double time, string msg)> Logs = new();
    private long logSeq;
    public event Action<string> Logged;

    public World(int? seed = null)
    {
        Rng = seed.HasValue ? new Random(seed.Value) : new Random();
        Scheduler = new Scheduler(this);
        Manager = new Manager(this);
        Driver = new SimDriver(this);
    }

    // ================================================================ queries
    public Agv AgvAt(Node n) { foreach (var a in Agvs) if (a.Loc == n) return a; return null; }
    public Rack RackAt(Node n) { foreach (var r in Racks) if (r.Location == n) return r; return null; }
    public Rack FindRack(string name) => Racks.FirstOrDefault(r => r.Name == name);
    public Agv FindAgv(string name) => Agvs.FirstOrDefault(a => a.Name == name);

    public void Log(string msg)
    {
        logSeq++;
        Logs.Add((logSeq, Time, msg));
        if (Logs.Count > 1000) Logs.RemoveRange(0, Logs.Count - 1000);
        Logged?.Invoke(msg);
    }

    // ================================================================ editing
    public void SyncChargers()
    {
        var old = Chargers.ToDictionary(c => c.Node);
        Chargers = Map.OfType(CellType.Charger).Select((n, i) => old.TryGetValue(n, out var c) ? c : new ChargeStation(i, n)).ToList();
    }

    public Agv AddAgv(string name, Node n, Heading h = Heading.UP, double energy = 80)
    {
        var a = new Agv(this, name, n, h, energy);
        Agvs.Add(a);
        a.HoldLocation();
        return a;
    }

    public void RemoveAgv(Agv a)
    {
        a.CurrentTask?.UnlinkAgv();
        foreach (var n in Map.Nodes()) n.RemoveAgv(a);
        if (a.Dock && a.CurrentRack != null) a.CurrentRack.Agv = null;
        Agvs.Remove(a);
    }

    public Rack AddRack(Node n, Heading face = Heading.UP)
    {
        var names = Racks.Select(r => r.Name).ToHashSet();
        int i = 1;
        while (names.Contains($"RACK{i:000}")) i++;
        var r = new Rack($"RACK{i:000}", n, face);
        Racks.Add(r);
        return r;
    }

    public bool RemoveRack(Rack r)
    {
        if (r.Status == RackStatus.Task || r.Agv != null) return false;
        Racks.Remove(r);
        return true;
    }

    // ================================================================ simulation
    public void Step()
    {
        Time += Params.TickSeconds;
        Ticks++;
        foreach (var t in Scheduler.Tasks.ToList()) t.Step();
        Scheduler.Cycle();
        foreach (var a in Agvs) Driver.Step(a);
        foreach (var a in Agvs) { a.HoldLocation(); a.UpdateIdleTimer(); }
        Manager.Step();
    }

    // ================================================================ JSON (same format as the Python build)
    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    public static World FromJson(string json, int? seed = null)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        var w = new World(seed);
        var mj = (root["map"] ?? root).AsObject();
        var m = new MapModel((int)mj["width"], (int)mj["height"], (string)mj["name"] ?? "map");
        foreach (var c in mj["cells"]?.AsArray() ?? new JsonArray())
        {
            var n = m.Get((int)c["x"], (int)c["y"]);
            if (n == null) continue;
            n.Type = Dirs.ParseCellType((string)c["type"]);
            if (n.Type == CellType.Station)
            {
                n.Name = (string)c["name"] ?? m.NextStationName();
                n.Face = Enum.Parse<Heading>((string)c["face"] ?? "UP", true);
                n.Layout = Enum.Parse<StationLayout>((string)c["layout"] ?? "rotate", true);
                n.ProcessTime = (double?)c["process_time"] ?? 0;
            }
        }
        w.Map = m;
        if (root["params"] is JsonObject pj) w.Params = pj.Deserialize<Params>() ?? new Params();
        foreach (var r in root["racks"]?.AsArray() ?? new JsonArray())
        {
            var n = m.Get((int)r["x"], (int)r["y"]);
            if (n != null && n.Enable)
                w.Racks.Add(new Rack((string)r["name"], n, Enum.Parse<Heading>((string)r["face"] ?? "UP", true)));
        }
        w.SyncChargers();
        foreach (var a in root["agvs"]?.AsArray() ?? new JsonArray())
        {
            var n = m.Get((int)a["x"], (int)a["y"]);
            if (n != null && n.Enable && w.AgvAt(n) == null)
                w.AddAgv((string)a["name"], n, Enum.Parse<Heading>((string)a["heading"] ?? "UP", true), (double?)a["energy"] ?? 80);
        }
        return w;
    }

    public static World Load(string path, int? seed = null) => FromJson(File.ReadAllText(path), seed);

    public string ToJson()
    {
        var cells = new JsonArray();
        foreach (var n in Map.Nodes())
        {
            if (n.Type == CellType.Empty) continue;
            var c = new JsonObject { ["x"] = n.X, ["y"] = n.Y, ["type"] = Dirs.CellTypeName(n.Type) };
            if (n.Type == CellType.Station)
            {
                c["name"] = n.Name;
                c["face"] = n.Face.ToString();
                c["layout"] = n.Layout.ToString().ToLowerInvariant();
                c["process_time"] = n.ProcessTime;
            }
            cells.Add(c);
        }
        var racks = new JsonArray();
        foreach (var r in Racks)
        {
            var h = r.Home ?? r.Location;
            racks.Add(new JsonObject { ["name"] = r.Name, ["x"] = h.X, ["y"] = h.Y, ["face"] = r.Face.ToString() });
        }
        var agvs = new JsonArray();
        foreach (var a in Agvs)
            agvs.Add(new JsonObject { ["name"] = a.Name, ["x"] = a.Loc.X, ["y"] = a.Loc.Y, ["heading"] = a.Heading.ToString(), ["energy"] = Math.Round(a.Energy, 1) });
        var root = new JsonObject
        {
            ["map"] = new JsonObject { ["name"] = Map.Name, ["width"] = Map.Width, ["height"] = Map.Height, ["cells"] = cells },
            ["racks"] = racks,
            ["agvs"] = agvs,
            ["params"] = JsonSerializer.SerializeToNode(Params),
        };
        return root.ToJsonString(JsonOpt);
    }

    public void Save(string path) => File.WriteAllText(path, ToJson());
}
