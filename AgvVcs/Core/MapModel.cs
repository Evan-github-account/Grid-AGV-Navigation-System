namespace AgvVcs.Core;

/// <summary>Reservation of one AGV on a node (original AGVpassNode).</summary>
public class PassInfo
{
    public Agv Agv;
    public double Time;
    public double Speed;
    public Heading Heading;
    public bool Switch;

    /// <summary>Same as the original AGVpassNode.CompareTo: both static -> arrival time, otherwise time / (speed + 1).</summary>
    public static int Compare(PassInfo a, PassInfo b)
    {
        double ka, kb;
        if (a.Speed == 0 && b.Speed == 0) { ka = a.Time; kb = b.Time; }
        else { ka = a.Time / (a.Speed + 1); kb = b.Time / (b.Speed + 1); }
        return ka.CompareTo(kb);
    }
}

/// <summary>Map node (the original MNode / DestNode / ChargeNode / StorageNode merged into one class, distinguished by Type).</summary>
public class Node
{
    public readonly int X, Y;
    public CellType Type = CellType.Empty;
    // station properties
    public string Name = "";
    public Heading Face = Heading.UP;
    public StationLayout Layout = StationLayout.Rotate;
    public double ProcessTime;
    // right of way
    public List<PassInfo> PassList = new();
    public Heading PathHeading = Heading.UNKNOWN;
    public bool Switch;
    public bool TaskReserve;

    public Node(int x, int y) { X = x; Y = y; }

    public bool Enable => Type != CellType.Obstacle;

    public string Label => Type == CellType.Station && Name != "" ? $"{Name}({X},{Y})" : $"({X},{Y})";

    public override string ToString() => $"({X},{Y})";

    /// <summary>Whether the node can be passed through (start / end are not restricted). dockGrid = carrying-a-rack grid.</summary>
    public bool Passable(bool dockGrid) => Type switch
    {
        CellType.Obstacle or CellType.Station => false,
        CellType.Storage or CellType.Charger => !dockGrid,
        _ => true,
    };

    public void SetPassInfo(Agv agv, double speed, double time, Heading heading, bool sw)
    {
        foreach (var p in PassList)
            if (p.Agv == agv) { p.Time = time; p.Speed = speed; p.Heading = heading; p.Switch = sw; return; }
        PassList.Add(new PassInfo { Agv = agv, Time = time, Speed = speed, Heading = heading, Switch = sw });
    }

    public void RemoveAgv(Agv agv)
    {
        PassList.RemoveAll(p => p.Agv == agv);
        PathHeading = PassList.Count > 0 ? PassList[0].Heading : Heading.UNKNOWN;
    }

    public void SortPass()
    {
        if (PassList.Count > 1)
        {
            // stable sort (List.Sort is not stable)
            var sorted = PassList.Select((p, i) => (p, i))
                .OrderBy(t => t, Comparer<(PassInfo p, int i)>.Create((a, b) =>
                {
                    int c = PassInfo.Compare(a.p, b.p);
                    return c != 0 ? c : a.i.CompareTo(b.i);
                })).Select(t => t.p).ToList();
            PassList = sorted;
        }
    }
}

public class MapModel
{
    public string Name = "map";
    public int Width, Height;
    private readonly Node[,] grid;

    public MapModel(int w, int h, string name = "map")
    {
        Width = w; Height = h; Name = name;
        grid = new Node[w, h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                grid[x, y] = new Node(x, y);
    }

    public Node Get(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height ? grid[x, y] : null;

    public IEnumerable<Node> Nodes()
    {
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                yield return grid[x, y];
    }

    public List<Node> OfType(CellType t) => Nodes().Where(n => n.Type == t).ToList();

    public IEnumerable<Node> Neighbors(Node n)
    {
        foreach (var (dx, dy) in Dirs.D)
        {
            var m = Get(n.X + dx, n.Y + dy);
            if (m != null) yield return m;
        }
    }

    public Node StationByName(string name) => OfType(CellType.Station).FirstOrDefault(n => n.Name == name);

    public string NextStationName()
    {
        var used = OfType(CellType.Station).Select(n => n.Name).ToHashSet();
        int i = 1;
        while (used.Contains($"S{i}")) i++;
        return $"S{i}";
    }

    /// <summary>BFS distance table (replaces running A* once per candidate in the original).</summary>
    public Dictionary<Node, int> DistanceMap(Node source, bool dockGrid)
    {
        var dist = new Dictionary<Node, int> { [source] = 0 };
        var q = new Queue<Node>();
        q.Enqueue(source);
        while (q.Count > 0)
        {
            var cur = q.Dequeue();
            if (cur != source && !cur.Passable(dockGrid)) continue;
            int d = dist[cur] + 1;
            foreach (var n in Neighbors(cur))
                if (!dist.ContainsKey(n) && n.Enable) { dist[n] = d; q.Enqueue(n); }
        }
        return dist;
    }
}
