namespace AgvVcs.Core;

/// <summary>Task scheduler (original TaskHandle + PathHandle + AGVHandle auction logic).</summary>
public class Scheduler
{
    private readonly World w;
    public List<MTask> Tasks = new();

    public Scheduler(World world) { w = world; }

    // ================================================================ main loop (original TaskThread)
    public void Cycle()
    {
        // assigned tasks first, unassigned by priority (stable sort)
        Tasks = Tasks.OrderBy(t => t.Agv == null ? 1 : 0).ThenBy(t => t.Agv == null ? (int)t.Priority : 0).ToList();
        foreach (var task in Tasks.ToList())
        {
            var st = task.Status;
            if (st == TaskStatus.TaskPause) continue;
            if (st == TaskStatus.WaitingAssignAgv)
            {
                bool sameRackBusy = task.Rack != null && Tasks.Any(t => t != task && t.Rack == task.Rack && t.Agv != null);
                if (!sameRackBusy && (task.To.Type != CellType.Station || !IsDestFull(task.To)))
                    AssignAgv(task);
            }
            else if (st is TaskStatus.WaitingNormalRoute or TaskStatus.WaitingQueueRoute) AssignRoute(task);
            else if (st == TaskStatus.AgvToIdle) task.AgvBackHome();
            if (task.Agv != null && task.Route.Count > 0) task.ResetPathNode();
        }
        DetermineTaskPath();
        HandleArriveDest();
        foreach (var t in Tasks)
            if (t.Agv != null && t.Status != TaskStatus.TaskPause) t.Agv.ReceivedPath = new List<Node>(t.Path);
        foreach (var t in Tasks.ToList())
            if (t.Status is TaskStatus.TaskFinish or TaskStatus.ArriveHome) t.Finish();
        Tasks.RemoveAll(t => t.Status == TaskStatus.TaskFinish);
    }

    /// <summary>Grant right of way: each node goes to its first-priority AGV, at most MaxPath nodes at once.</summary>
    private void DetermineTaskPath()
    {
        int maxPath = w.Params.MaxPath;
        foreach (var task in Tasks)
        {
            if (task.Status == TaskStatus.TaskPause || task.Agv == null) continue;
            task.Path = new List<Node>();
            for (int i = 0; i < task.Route.Count; i++)
            {
                var node = task.Route[i];
                if (node.PassList.Count == 0) continue;
                node.SortPass();
                var first = node.PassList[0];
                node.PathHeading = first.Heading;
                node.Switch = first.Switch;
                if (i == maxPath) break;
                if (first.Agv != task.Agv) break;                                   // this AGV is not first in line
                if (!node.Enable) break;
                if (i != 0 && task.Agv.Dock && w.RackAt(node) != null) break;       // carrying, and another rack is ahead
                task.Path.Add(node);
            }
        }
    }

    /// <summary>Merge tasks when a task arrives at its station (original TaskHadleWhileArriveDest).</summary>
    private void HandleArriveDest()
    {
        foreach (var wbm in Tasks.Where(t => t is RackHookTask && t.Status == TaskStatus.ArriveDest).ToList())
        {
            var others = Tasks.Where(t => t != wbm && t.Rack != null && t.Rack == wbm.Rack && !t.IsFinished).ToList();
            var sameStation = others.FirstOrDefault(t => t.To == wbm.To);
            var goHome = others.FirstOrDefault(t => t is RackHookTask && t.SubTask == SubTask.TableToHome);
            var goStation = others.FirstOrDefault(t => t is RackHookTask && t.SubTask == SubTask.TableToDest && t.To != wbm.To);
            if (sameStation != null)
            {
                sameStation.Rack = null;
                sameStation.Finish(wbm);
                wbm.To.TaskReserve = true;
                wbm.TargetFace = sameStation.TargetFace; // same station again -> only change the rack face
            }
            else if (goStation != null)
            {
                if (IsDestFull(goStation.To, goStation)) continue;
                var to = goStation.To;
                goStation.Rack = null;
                goStation.Finish(wbm);
                if (goHome != null) { goHome.Rack = null; goHome.Finish(wbm); }
                wbm.SetTo(to);
                wbm.TargetFace = goStation.TargetFace;
                wbm.Action = goStation.Action;
                wbm.Status = TaskStatus.GoToDest;
                w.Log($"Task #{wbm.Id} merged → next station {to.Label}");
            }
            else if (goHome != null)
            {
                var to = goHome.To;
                goHome.Rack = null;
                goHome.Finish(wbm);
                wbm.SubTask = SubTask.TableToHome;
                wbm.Kind = "Return";
                wbm.SetTo(to);
                wbm.Status = TaskStatus.AgvBackToHome;
                w.Log($"Task #{wbm.Id} merged → back to storage {to.Label}");
            }
        }
    }

    // ================================================================ task management
    public MTask AddTask(MTask task)
    {
        foreach (var t in Tasks)
        {
            if (t.Rack != null && t.Rack == task.Rack && t.To == task.To &&
                (t.TargetFace == task.TargetFace || t.Status != TaskStatus.ArriveDest))
            {
                task.To.TaskReserve = true;
                w.Log($"Task #{task.Id} duplicates #{t.Id}, merged");
                return null;
            }
        }
        Tasks.Add(task);
        task.Start();
        w.Log($"New task {task.Describe()}");
        return task;
    }

    public void CancelTask(MTask task)
    {
        task.Finish();
        Tasks.Remove(task);
        w.Log($"Task #{task.Id} removed by hand");
    }

    public bool IsDestFull(Node node, MTask exclude = null) =>
        Tasks.Count(t => t.Agv != null && t.To == node && t != exclude) >= w.Params.MaxAgvInStation;

    // ================================================================ AGV assignment (auction)
    private bool AssignAgv(MTask task)
    {
        if (task.Agv != null) return true;
        Agv goal;
        if (task.Rack == null) goal = NodeBid(task.To);
        else if (task.Rack.Agv != null && (task.Rack.Agv.CurrentTask == null || task.Rack.Agv.CurrentTask == task))
            goal = task.Rack.Agv;
        else goal = TaskBid(task);
        if (goal == null || Tasks.Any(t => t.Agv == goal)) return false; // one task per AGV
        task.LinkAgv(goal);
        return true;
    }

    public bool CommonCheck(Agv a) =>
        a.Available && !a.Charging && a.Mode != Mode.Manual
        && !a.SkipTask && a.CurrentTask == null && a.Energy >= w.Params.MinEnergy;

    /// <summary>Rack task auction: an AGV under the rack / on the station wins, otherwise the nearest AGV.</summary>
    private Agv TaskBid(MTask task)
    {
        var rack = task.Rack;
        var goal = w.AgvAt(rack.Location) ?? w.AgvAt(task.To);
        if (goal != null && (goal.CurrentTask == null || goal.CurrentTask.Rack == rack))
            return CommonCheck(goal) ? goal : null;
        if (CreateRoute(rack.Location, task.To, true) == null) return null; // rack -> station unreachable
        return Auction(w.Map.DistanceMap(rack.Location, w.Params.NoPassThroughRack));
    }

    private Agv NodeBid(Node dest)
    {
        var goal = w.AgvAt(dest);
        if (goal != null) return CommonCheck(goal) ? goal : null;
        return Auction(w.Map.DistanceMap(dest, w.Params.NoPassThroughRack));
    }

    private Agv Auction(Dictionary<Node, int> dist)
    {
        var cands = w.Agvs.Where(a => CommonCheck(a) && w.RackAt(a.Loc) == null).ToList();
        if (cands.Count == 0) cands = w.Agvs.Where(CommonCheck).ToList();
        Agv best = null;
        int bestEta = int.MaxValue;
        foreach (var a in cands)
            if (dist.TryGetValue(a.Loc, out int eta) && eta < bestEta) { best = a; bestEta = eta; }
        return best;
    }

    // ================================================================ routing
    public List<Node> CreateRoute(Node start, Node end, bool dockGrid, Agv agv = null) =>
        PathFinder.FindPath(w, start, end, dockGrid, agv);

    private void AssignRoute(MTask task)
    {
        var agv = task.Agv;
        if (agv == null) return;
        var (goal, dock) = task.RouteGoal();
        var route = CreateRoute(agv.Loc, goal, dock, agv);
        if (route != null && !IsSwap(agv, route)) { task.NewRoute(route); return; }
        // New: no route or swapping with an oncoming AGV while blocking others -> step aside
        if (BlockingOthers(agv))
        {
            var side = SideStepNode(agv, dock);
            if (side != null)
            {
                task.NewRoute(new List<Node> { agv.Loc, side });
                task.SideStep = side;
                w.Log($"{agv.Name} yields → {side.Label}");
                return;
            }
        }
        if (route != null) task.NewRoute(route);
    }

    private bool IsSwap(Agv agv, List<Node> route)
    {
        if (route.Count < 2) return false;
        var t = w.AgvAt(route[1])?.CurrentTask;
        return t != null && t.Route.Count > 1 && t.Route[1] == agv.Loc;
    }

    internal bool BlockingOthers(Agv agv)
    {
        int n = w.Params.MaxPath + 1;
        return Tasks.Any(t => t.Agv != agv && t.Route.Take(n).Contains(agv.Loc));
    }

    internal Node SideStepNode(Agv agv, bool dock)
    {
        int nMax = w.Params.MaxPath + 1;
        var othersRoute = Tasks.Where(t => t.Agv != agv).SelectMany(t => t.Route.Take(nMax)).ToHashSet();
        Node best = null;
        (int, int, double) bestKey = (int.MaxValue, int.MaxValue, 0);
        foreach (var n in w.Map.Neighbors(agv.Loc))
        {
            if (!n.Enable || !n.Passable(dock) || w.AgvAt(n) != null) continue;
            if (agv.Dock && w.RackAt(n) != null) continue;
            if (n.PassList.Any(p => p.Agv != agv && p.Time == 0)) continue;
            var key = (othersRoute.Contains(n) ? 1 : 0, n.PassList.Count, w.Rng.NextDouble());
            if (best == null || key.CompareTo(bestKey) < 0) { best = n; bestKey = key; }
        }
        return best;
    }

    // ================================================================ location search (original MapHandle.findIdle*)
    private Node Nearest(Node src, IEnumerable<Node> cands, bool dock)
    {
        var list = cands.ToList();
        if (list.Count == 0) return null;
        var dist = w.Map.DistanceMap(src, dock);
        Node best = null;
        int bd = int.MaxValue;
        foreach (var n in list)
            if (dist.TryGetValue(n, out int d) && d < bd) { best = n; bd = d; }
        return best;
    }

    /// <summary>
    /// Parking spot for an idle AGV (must be in the aisle, never under a rack or on a station).
    /// 1. the nearest free, unreserved Parking cell;
    /// 2. if there is none (or all are taken), an aisle cell not adjacent to storage / station / charger (keeps entrances clear).
    /// </summary>
    public Node FindParking(Agv agv, ISet<Node> exclude = null)
    {
        bool Free(Node n)
        {
            if ((exclude != null && exclude.Contains(n)) || n.TaskReserve) return false;
            var a = w.AgvAt(n);
            if (a != null && a != agv) return false;
            return !n.PassList.Any(p => p.Agv != agv && p.Time > 0);
        }
        bool dock = w.Params.NoPassThroughRack;
        var node = Nearest(agv.Loc, w.Map.OfType(CellType.Parking).Where(Free), dock);
        if (node != null) return node;
        return Nearest(agv.Loc, w.Map.OfType(CellType.Empty).Where(n => Free(n) &&
            !w.Map.Neighbors(n).Any(q => q.Type is CellType.Storage or CellType.Station or CellType.Charger)), dock);
    }

    /// <summary>All nodes on other tasks' planned routes (avoided when parking / giving way).</summary>
    public HashSet<Node> OthersRoute(Agv agv) =>
        Tasks.Where(t => t.Agv != agv).SelectMany(t => t.Route).ToHashSet();

    public Node FindIdleNoTableAndAgv(Node src) => Nearest(src, w.Map.OfType(CellType.Storage).Where(n =>
        !n.TaskReserve && w.RackAt(n) == null && w.AgvAt(n) == null), true);

    /// <summary>The original findIdleChargeStationNoAGV body was commented out (always null); now finds the nearest idle charger.</summary>
    public ChargeStation FindIdleChargeStation(Agv agv)
    {
        var cands = w.Chargers.Where(c => c.Status == ChargeStationStatus.Idle && !c.Node.TaskReserve &&
                                          (w.AgvAt(c.Node) == null || w.AgvAt(c.Node) == agv))
                              .ToDictionary(c => c.Node);
        var node = Nearest(agv.Loc, cands.Keys, agv.Dock || w.Params.NoPassThroughRack);
        return node != null ? cands[node] : null;
    }

    public Node ChooseRackHome(Rack rack, Node src)
    {
        var h = rack.Home;
        if (h != null && h.Type == CellType.Storage && !h.TaskReserve &&
            (w.RackAt(h) == null || w.RackAt(h) == rack) && w.AgvAt(h) == null) return h;
        return FindIdleNoTableAndAgv(src);
    }

    /// <summary>Create a return task for a rack; uses a hook task when the rack is being processed so it can be merged.</summary>
    public MTask MakeReturnTask(Rack rack)
    {
        bool hooking = Tasks.Any(t => t is RackHookTask && t.Rack == rack && t.SubTask == SubTask.TableToDest);
        var home = ChooseRackHome(rack, rack.Location) ?? throw new TaskException(13, "No free storage cell");
        return hooking
            ? new RackHookTask(w, home, rack, sub: SubTask.TableToHome)
            : new RackMoveTask(w, home, rack, sub: SubTask.TableToHome);
    }
}
