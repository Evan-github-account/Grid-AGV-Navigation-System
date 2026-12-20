namespace AgvVcs.Core;

/// <summary>
/// Management system (original ManageSystem.cs autoChargeWDT and task events; WMS/MES and the database are out of scope).
/// New: automatic return after processing, idle AGV parking / giving way, demo task generator.
/// </summary>
public class Manager
{
    private readonly World w;
    private double lastChargeCheck, lastAutoTask;
    private readonly Dictionary<int, double> arriveTimes = new();
    public readonly HashSet<int> Returned = new();

    public Manager(World world) { w = world; }

    public void Step()
    {
        var p = w.Params;
        foreach (var a in w.Agvs) // fully charged AGVs leave the charger
            if (a.CurrentTask is ChargeTask ct && a.Charging && a.Energy >= p.MaxEnergy)
                ct.ChargeInterrupt = true;
        if (w.Time - lastChargeCheck >= p.AutoChargePeriod) { lastChargeCheck = w.Time; AutoCharge(); }
        ProcessStations();
        AutoPark();
        YieldParked();
        if (p.AutoTasks && w.Time - lastAutoTask >= p.AutoTaskPeriod) { lastAutoTask = w.Time; GenerateTask(); }
    }

    // ---------------------------------------------------------------- charging
    private void AutoCharge()
    {
        var p = w.Params;
        foreach (var agv in w.Agvs.Where(a => a.Energy < p.MinEnergy && a.CurrentTask == null && a.Available)
                     .OrderBy(a => a.Energy).ToList())
        {
            var cs = ChargerFor(agv);
            if (cs != null) AddCharge(agv, cs);
            else if (w.Chargers.All(c => c.Status == ChargeStationStatus.Work))
            {
                // all chargers busy: let an AGV that already reached WorkEnergy leave first
                var ok = w.Agvs.FirstOrDefault(a => a.CurrentTask is ChargeTask && a.Charging && a.Energy > p.WorkEnergy);
                if (ok != null)
                {
                    ((ChargeTask)ok.CurrentTask).ChargeInterrupt = true;
                    w.Log($"{ok.Name} has enough charge, leaving the charger");
                }
            }
        }
        foreach (var agv in w.Agvs.Where(a => a.Energy < p.IdleEnergy && a.IdleTimeout && a.CurrentTask == null && a.Available)
                     .OrderBy(a => a.Energy).ToList())
        {
            var cs = ChargerFor(agv);
            if (cs != null && cs.Auto) AddCharge(agv, cs);
        }
    }

    public ChargeStation ChargerFor(Agv agv)
    {
        var cs = w.Chargers.FirstOrDefault(c => c.Node == agv.Loc);
        if (cs == null || cs.Status != ChargeStationStatus.Idle) cs = w.Scheduler.FindIdleChargeStation(agv);
        return cs;
    }

    private void AddCharge(Agv agv, ChargeStation cs)
    {
        try { w.Scheduler.AddTask(new ChargeTask(w, agv, cs)); }
        catch (TaskException e) { w.Log(e.Message); }
    }

    // ---------------------------------------------------------------- processing stations
    private void ProcessStations()
    {
        foreach (var t in w.Scheduler.Tasks.ToList())
        {
            if (t is not RackHookTask h || t.SubTask != SubTask.TableToDest || t.Status != TaskStatus.ArriveDest) continue;
            double pt = h.ProcessSeconds();
            if (!arriveTimes.ContainsKey(t.Id))
            {
                arriveTimes[t.Id] = w.Time;
                h.ProcessStart = w.Time;
                w.Log($"{t.Rack.Name} arrived at {t.To.Label}, processing" + (pt > 0 ? $" ({pt:0.##}s)" : " (waiting for manual completion)"));
            }
            if (pt > 0 && !Returned.Contains(t.Id) && w.Time - arriveTimes[t.Id] >= pt && FinishProcessing(t))
                Returned.Add(t.Id);
        }
    }

    /// <summary>Processing done -> create a return task (merged with the hook task by the scheduler).</summary>
    public bool FinishProcessing(MTask task)
    {
        try
        {
            w.Scheduler.AddTask(w.Scheduler.MakeReturnTask(task.Rack));
            return true;
        }
        catch (TaskException e) { w.Log(e.Message); return false; }
    }

    // ---------------------------------------------------------------- parking idle AGVs
    private static bool IsIdle(Agv a) => a.CurrentTask == null && a.Available && !a.Dock && a.Status == AgvStatus.Idle;

    private void Send(Agv agv, Node node, string why)
    {
        try
        {
            w.Scheduler.AddTask(new FreeMoveTask(w, agv, node));
            if (why != null) w.Log($"{agv.Name} {why} → {node.Label}");
        }
        catch (TaskException e) { w.Log(e.Message); }
    }

    /// <summary>
    /// Send idle AGVs to parking spots in the aisle.
    /// Idle AGVs on a storage cell (under a rack) or on a station always leave (regardless of AutoPark);
    /// idle AGVs on a plain aisle cell move to a parking spot when AutoPark is on and a spot is free.
    /// </summary>
    private void AutoPark()
    {
        var p = w.Params;
        bool hasParking = w.Map.OfType(CellType.Parking).Any();
        foreach (var agv in w.Agvs.ToList())
        {
            if (!IsIdle(agv)) continue;
            var t = agv.Loc.Type;
            if (t == CellType.Parking) continue;
            if (t == CellType.Charger && agv.Energy < p.WorkEnergy) continue;
            bool must = t is CellType.Storage or CellType.Station;
            if (!must)
            {
                if (!p.AutoPark || (t == CellType.Empty && !hasParking)) continue;
                if (w.Time - agv.IdleSince < p.AutoParkAfter || w.Time - agv.StaticSince < p.AutoParkAfter) continue;
            }
            var home = w.Scheduler.FindParking(agv);
            if (home == null || home == agv.Loc) continue;
            if (t == CellType.Empty && home.Type != CellType.Parking) continue; // already in the aisle; stay if all parking spots are taken
            Send(agv, home, null);
        }
    }

    /// <summary>An idle AGV blocking another AGV's route moves to another parking spot (or steps aside).</summary>
    private void YieldParked()
    {
        var s = w.Scheduler;
        foreach (var agv in w.Agvs.ToList())
        {
            if (!IsIdle(agv) || !s.BlockingOthers(agv)) continue;
            var avoid = s.OthersRoute(agv);
            avoid.Add(agv.Loc);
            var node = s.FindParking(agv, avoid) ?? s.SideStepNode(agv, w.Params.NoPassThroughRack);
            if (node != null) Send(agv, node, "idle yield");
        }
    }

    // ---------------------------------------------------------------- demo task generator
    private void GenerateTask()
    {
        var s = w.Scheduler;
        if (s.Tasks.Count >= Math.Max(1, w.Agvs.Count)) return;
        var busy = s.Tasks.Where(t => t.Rack != null).Select(t => t.Rack).ToHashSet();
        var racks = w.Racks.Where(r => r.Status == RackStatus.Idle && !busy.Contains(r) &&
                                       r.Location.Type == CellType.Storage && r.Agv == null && !r.Location.TaskReserve).ToList();
        var stations = w.Map.OfType(CellType.Station).Where(n => !n.TaskReserve && w.RackAt(n) == null &&
                                                                 !s.Tasks.Any(t => t.To == n)).ToList();
        if (racks.Count == 0 || stations.Count == 0) return;
        var rack = racks[w.Rng.Next(racks.Count)];
        var st = stations[w.Rng.Next(stations.Count)];
        var face = (RackFace)(1 + w.Rng.Next(4));
        try { s.AddTask(new RackHookTask(w, st, rack, face)); }
        catch (TaskException e) { w.Log(e.Message); }
    }
}
