namespace AgvVcs.Core;

public class TaskException : Exception
{
    public int Code;
    public TaskException(int code, string msg) : base($"[Error{code:000}] {msg}") { Code = code; }
}

/// <summary>
/// Task base class (original abTask.cs MTask).
/// The original ran one StatusHandler thread per task; now Step() is called once per tick on a single thread, without races.
/// Fixes: Finish() unlinks the AGV (the original never called unLinkAGV()), pause / resume logic,
/// immediate re-plan when the route end is wrong (the original waited for a static timeout), target heading computed on arrival, side-step deadlock resolution.
/// </summary>
public abstract class MTask
{
    private static int nextId = 1;
    protected readonly World W;
    public int Id;
    public string Kind = "Task";
    public Node To { get; private set; }
    public SubTask SubTask;
    public Priority Priority;
    public Rack Rack;
    public RackFace TargetFace;
    public ActionArrived Action;
    public Agv Agv;
    private TaskStatus status = TaskStatus.WaitingAssignAgv;
    public TaskStatus LastStatus = TaskStatus.WaitingAssignAgv;
    public TaskResult Result = TaskResult.None;
    public List<Node> Route = new();   // full task route (passed nodes are removed)
    public List<Node> Path = new();    // granted path the AGV may drive
    public double CreateTime, StartTime, FinishTime;
    private bool finished;
    public Node SideStep;              // side-step target
    public double HoldUntil;

    protected MTask(World w, Node to, SubTask sub, Priority prio = Priority.Normal, Rack rack = null,
        RackFace face = RackFace.None, ActionArrived action = ActionArrived.Stay)
    {
        W = w; Id = nextId++; SubTask = sub; Priority = prio; Rack = rack; TargetFace = face; Action = action;
        CreateTime = w.Time;
        SetTo(to);
    }

    public TaskStatus Status
    {
        get => status;
        set
        {
            if (status == TaskStatus.TaskFinish) return;
            if (value == TaskStatus.TaskPause && status != TaskStatus.TaskPause) LastStatus = status;
            status = value;
        }
    }

    public bool IsFinished => finished;

    public void SetTo(Node n)
    {
        if (To != null) To.TaskReserve = false;
        To = n;
        n.TaskReserve = true;
    }

    public string Describe() => $"#{Id} {Kind}{(Rack != null ? " " + Rack.Name : "")} → {To.Label}";

    public void Start()
    {
        To.TaskReserve = true;
        Status = Agv == null ? TaskStatus.WaitingAssignAgv : TaskStatus.WaitingNormalRoute;
    }

    protected bool NormalCheck()
    {
        if (Agv == null) { Status = TaskStatus.WaitingAssignAgv; return false; }
        if (!Agv.Available) { Status = TaskStatus.TaskPause; return false; }
        if (status == TaskStatus.TaskPause) status = LastStatus;
        return true;
    }

    public void Finish(MTask mergedInto = null)
    {
        if (finished) return;
        finished = true;
        Result = mergedInto != null ? TaskResult.None : Agv == null || Agv.Loc != To ? TaskResult.NG : TaskResult.OK;
        if (Rack != null && Rack.Status == RackStatus.Task) Rack.Status = RackStatus.Idle;
        RemoveRoute();
        if (To != null) To.TaskReserve = false;
        var agv = Agv;
        if (agv != null)
        {
            agv.CurrentTask = null;
            agv.ReceivedPath = new List<Node>();
            agv.ResetLocation();
        }
        OnFinish();
        FinishTime = W.Time;
        status = TaskStatus.TaskFinish;
        if (mergedInto == null) W.FinishedTasks++;
        W.Log(mergedInto != null ? $"Task #{Id} merged into #{mergedInto.Id}"
                                 : $"Task {Describe()} finished [{Result}]{(agv != null ? $" ({agv.Name})" : "")}");
    }

    protected virtual void OnFinish() { }

    public void LinkAgv(Agv agv)
    {
        Agv = agv;
        StartTime = W.Time;
        agv.CurrentTask = this;
        W.Log($"Task {Describe()} assigned to {agv.Name}");
    }

    public void UnlinkAgv()
    {
        if (Agv == null) return;
        var agv = Agv;
        RemoveRoute();
        agv.CurrentTask = null;
        agv.ReceivedPath = new List<Node>();
        agv.ResetLocation();
        Agv = null;
        status = TaskStatus.WaitingAssignAgv;
    }

    /// <summary>Heading the AGV needs at the station so the requested rack face points at the station (original setTargetHeading).</summary>
    public Heading? TargetHeading()
    {
        if (Rack == null || TargetFace == RackFace.None || Agv == null || To.Type != CellType.Station) return null;
        var t = Rack.FaceHeading(TargetFace);
        return (Heading)((((int)To.Face - (int)t + (int)Agv.Heading) % 4 + 4) % 4);
    }

    protected bool HeadingOk()
    {
        var t = TargetHeading();
        return !t.HasValue || t.Value == Agv.Heading;
    }

    /// <summary>(goal node, use the carrying grid?) - the branches of the original PathHandle.assignRoute.</summary>
    public (Node goal, bool dock) RouteGoal()
    {
        bool noPass = W.Params.NoPassThroughRack;
        if (SubTask is SubTask.AgvToIdle or SubTask.FreeMove or SubTask.Charge) return (To, Agv.Dock || noPass);
        if (Rack != null && !Agv.Dock) return (Rack.Location, noPass);
        return (To, true);
    }

    /// <summary>When moving is needed: static timeout or wrong route end -> wait for re-planning, otherwise set the moving state.</summary>
    protected void Moving(TaskStatus s)
    {
        if (SideStep != null)
        {
            if (Agv.Loc == SideStep)
            {
                SideStep = null;
                var p = W.Params;
                HoldUntil = W.Time + p.ReRouteMin + W.Rng.NextDouble() * (p.ReRouteMax - p.ReRouteMin);
            }
            else if (!Agv.WaitTimeout) { Status = s; return; }
            else SideStep = null;
        }
        if (W.Time < HoldUntil) { Status = s; return; }
        var (goal, _) = RouteGoal();
        if (Agv.WaitTimeout || Route.Count == 0 || Route[^1] != goal) Status = TaskStatus.WaitingNormalRoute;
        else Status = s;
    }

    public void NewRoute(List<Node> r)
    {
        RemoveRoute();
        Agv?.RestartStaticCounter();
        Route = r;
    }

    public void RemoveRoute()
    {
        foreach (var n in Route) n.RemoveAgv(Agv);
        Route = new List<Node>();
        Path = new List<Node>();
        Agv?.HoldLocation();
    }

    private void RemovePathNode()
    {
        int i = Route.IndexOf(Agv.Loc);
        if (i < 0) { RemoveRoute(); return; }
        for (int k = 0; k < i; k++) Route[k].RemoveAgv(Agv);
        Route = Route.Skip(i).ToList();
    }

    /// <summary>Write forecast arrival time, heading and turn flag on the nodes ahead (original getArriveTimeAndHeading, O(n^2) -> O(n)).</summary>
    public void ResetPathNode()
    {
        RemovePathNode();
        var p = W.Params;
        var seen = new HashSet<Node>();
        double t = 0;
        bool prevSwitch = false;
        int n = Math.Min(Route.Count, p.MaxPathForecast + 1);
        for (int i = 0; i < n; i++)
        {
            var node = Route[i];
            if (!seen.Add(node)) break;
            var prev = i > 0 ? Route[i - 1] : null;
            var nxt = i + 1 < Route.Count ? Route[i + 1] : null;
            bool sw = prev != null && nxt != null && prev.X != nxt.X && prev.Y != nxt.Y;
            var h = Dirs.Between(node, nxt);
            if (node == Agv.Loc && nxt != null && Agv.Heading != h) sw = true;   // must turn in place before starting
            if (node == Agv.Loc) t = 0;
            else if (prevSwitch) t += p.TurnSpend;
            else t += p.NormalSpend;
            node.SetPassInfo(Agv, Agv.Speed, t, h, sw);
            prevSwitch = sw;
        }
    }

    /// <summary>Send the AGV to a parking spot in the aisle (never under a rack).</summary>
    public void AgvBackHome()
    {
        if (Agv.Dock) { W.Log($"{Agv.Name} is carrying a rack and cannot go to parking"); return; }
        var node = W.Scheduler.FindParking(Agv);
        if (node == null) { Status = TaskStatus.TaskFinish; return; } // New: no free spot -> finish in place
        SetTo(node);
        SubTask = SubTask.AgvToIdle;
        W.Log($"Task #{Id} {Agv.Name} to parking → {node.Label}");
    }

    public abstract void Step();

    protected static void CheckRackTask(World w, Node to, Rack rack, SubTask sub, bool checkReserve)
    {
        if (checkReserve && to.TaskReserve) throw new TaskException(1, $"Destination {to.Label} is reserved by another task");
        var other = w.RackAt(to);
        if (other != null && other != rack) throw new TaskException(2, $"Destination {to.Label} already has rack {other.Name}");
        if (sub == SubTask.TableToHome && rack.Location != to && w.AgvAt(to) != null)
            throw new TaskException(5, $"Destination {to.Label} has another AGV");
        if (sub == SubTask.TableToDest && to.Type != CellType.Station)
            throw new TaskException(12, $"{to.Label} is not a station");
    }
}

/// <summary>Free move (original freeMoveTask).</summary>
public class FreeMoveTask : MTask
{
    public FreeMoveTask(World w, Agv agv, Node to, Priority prio = Priority.Normal)
        : base(w, Check(agv, to), SubTask.FreeMove, prio)
    {
        Kind = "Move";
        LinkAgv(agv);
    }

    private static Node Check(Agv agv, Node to)
    {
        if (agv.CurrentTask != null || to == null) throw new TaskException(20, $"{agv.Name} already has a task, or the destination is invalid");
        return to;
    }

    public override void Step()
    {
        if (!NormalCheck()) return;
        if (Agv.Loc == To && Agv.Static) Status = TaskStatus.TaskFinish;
        else Moving(TaskStatus.FreeMoving);
    }
}

/// <summary>Charging (original ChargeTask).</summary>
public class ChargeTask : MTask
{
    public readonly ChargeStation Cs;
    public bool ChargeInterrupt;
    private bool chargeDone;

    public ChargeTask(World w, Agv agv, ChargeStation cs)
        : base(w, Check(agv, cs), SubTask.Charge, Priority.Low)
    {
        Kind = "Charge";
        Cs = cs;
        if (!cs.Link(agv, w))
        {
            To.TaskReserve = false;
            throw new TaskException(10, "The charger cannot be linked");
        }
        LinkAgv(agv);
    }

    private static Node Check(Agv agv, ChargeStation cs)
    {
        if (!agv.Available || agv.CurrentTask != null || (agv.Dock && agv.Loc.Type != CellType.Charger))
            throw new TaskException(9, $"{agv.Name} cannot charge in its current state");
        if (cs == null) throw new TaskException(10, "No charger available");
        return cs.Node;
    }

    protected override void OnFinish() => Cs.Unlink();

    public override void Step()
    {
        if (!NormalCheck()) return;
        if (SubTask != SubTask.AgvToIdle && Agv.ChargeStopped && !Agv.Dock) chargeDone = true;
        if (chargeDone && SubTask != SubTask.AgvToIdle)
        {
            Status = TaskStatus.AgvToIdle;
            Cs.Status = ChargeStationStatus.RunToIdle;
        }
        else if (SubTask == SubTask.Charge && Agv.Loc == To)
            Status = ChargeInterrupt ? TaskStatus.UnCharging : TaskStatus.Charging;
        else if (SubTask == SubTask.AgvToIdle && Agv.Loc == To && Agv.Static) Status = TaskStatus.ArriveHome;
        else if (SubTask == SubTask.AgvToIdle) Moving(TaskStatus.AgvBackToHome);
        else Moving(TaskStatus.GoCharge);
    }
}

/// <summary>Carry a rack to a station or back to storage; after dropping it, finish or park depending on Action (original TableMoveTask).</summary>
public class RackMoveTask : MTask
{
    public RackMoveTask(World w, Node to, Rack rack, RackFace face = RackFace.None,
        SubTask sub = SubTask.TableToDest, ActionArrived action = ActionArrived.ToIdle, Priority prio = Priority.Normal)
        : base(w, Check(w, to, rack, sub), sub, prio, rack, face, action)
    {
        rack.Status = RackStatus.Task;
        Kind = sub == SubTask.TableToDest ? "Carry" : "Return";
    }

    private static Node Check(World w, Node to, Rack rack, SubTask sub)
    {
        CheckRackTask(w, to, rack, sub, true);
        if (rack.Location.TaskReserve && rack.Location != to)
            throw new TaskException(3, $"Rack cell {rack.Location.Label} is already reserved");
        if (rack.Status == RackStatus.Task) throw new TaskException(4, $"{rack.Name} is already in a task");
        return to;
    }

    public override void Step()
    {
        if (!NormalCheck() || Status == TaskStatus.TaskFinish) return;
        var agv = Agv;
        if (agv.Loc == To)
        {
            if (SubTask == SubTask.TableToDest)
            {
                if (agv.Dock)
                    Status = !HeadingOk() && To.Layout == StationLayout.Rotate ? TaskStatus.Rotate : TaskStatus.UnPicking;
                else if (!HeadingOk() && To.Layout != StationLayout.None && agv.CurrentRack == Rack)
                    Status = TaskStatus.Picking; // wrong heading: lift again and rotate
                else if (Action == ActionArrived.ToIdle) Status = TaskStatus.AgvToIdle;
                else Status = TaskStatus.TaskFinish;
            }
            else
            {
                if (agv.Dock) Status = TaskStatus.UnPicking;
                else if (SubTask == SubTask.AgvToIdle || To == Rack.Location) Status = TaskStatus.TaskFinish;
                else Moving(TaskStatus.GoToPick);
            }
        }
        else if (agv.Loc == Rack.Location && !agv.Dock && SubTask != SubTask.AgvToIdle)
            Status = agv.CurrentRack == Rack ? TaskStatus.Picking : TaskStatus.CanNotFindRack;
        else if (agv.Dock) Moving(TaskStatus.GoToDest);
        else if (SubTask == SubTask.AgvToIdle) Moving(TaskStatus.AgvBackToHome);
        else Moving(TaskStatus.GoToPick);
    }
}

/// <summary>Carry a rack to a station and hold it during processing; later merged with the return task (original TableHookTask).</summary>
public class RackHookTask : MTask
{
    /// <summary>Processing time in seconds; null = use the station's ProcessTime, 0 = finish by hand.</summary>
    public readonly double? ProcessTime;
    /// <summary>World time when processing started (set by the Manager), or null.</summary>
    public double? ProcessStart;

    public RackHookTask(World w, Node to, Rack rack, RackFace face = RackFace.None,
        SubTask sub = SubTask.TableToDest, ActionArrived action = ActionArrived.HookOn, Priority prio = Priority.Normal,
        double? processTime = null)
        : base(w, Check(w, to, rack, sub, processTime), sub, prio, rack, face, action)
    {
        ProcessTime = processTime;
        rack.Status = RackStatus.Task;
        Kind = sub == SubTask.TableToDest ? "Process" : "Return";
    }

    /// <summary>Processing time of this task: its own value, or the station's.</summary>
    public double ProcessSeconds() => ProcessTime ?? To.ProcessTime;

    public bool Processing => ProcessStart.HasValue && Status == TaskStatus.ArriveDest;

    /// <summary>Seconds of processing left; null while not processing or when it is finished by hand.</summary>
    public double? ProcessLeft()
    {
        double pt = ProcessSeconds();
        if (!Processing || pt <= 0) return null;
        return Math.Max(0, pt - (W.Time - ProcessStart.Value));
    }

    public string ProcessText()
    {
        if (!Processing) return "";
        var left = ProcessLeft();
        return $"processing @ {To.Label}, " + (left.HasValue ? $"{left.Value:F1} s left" : "waiting for manual completion");
    }

    private static Node Check(World w, Node to, Rack rack, SubTask sub, double? processTime)
    {
        if (processTime < 0) throw new TaskException(11, "Process time cannot be negative");
        if (sub == SubTask.TableToHome && rack.Location != to) CheckRackTask(w, to, rack, sub, true);
        else if (sub == SubTask.TableToDest) CheckRackTask(w, to, rack, sub, false);
        return to;
    }

    public override void Step()
    {
        if (!NormalCheck() || Status == TaskStatus.TaskFinish) return;
        var agv = Agv;
        if (agv.Loc == To)
        {
            if (SubTask == SubTask.TableToDest)
            {
                if (agv.Dock)
                {
                    if (!HeadingOk() && To.Layout == StationLayout.Rotate) Status = TaskStatus.Rotate;
                    else if (Action == ActionArrived.HookLeave) Status = TaskStatus.UnPicking;
                    else Status = TaskStatus.ArriveDest; // arrived, processing
                }
                else if (agv.CurrentRack == Rack && (Action == ActionArrived.HookOn || !HeadingOk()))
                    Status = TaskStatus.Picking;
                else Status = TaskStatus.ArriveDest;
            }
            else
            {
                if (agv.Dock) Status = TaskStatus.UnPicking;
                else if (To == Rack.Location) Status = TaskStatus.TaskFinish;
                else Moving(TaskStatus.GoToPick);
            }
        }
        else if (agv.Loc == Rack.Location && !agv.Dock)
            Status = agv.CurrentRack == Rack ? TaskStatus.Picking : TaskStatus.CanNotFindRack;
        else if (agv.Dock && SubTask == SubTask.TableToDest) Moving(TaskStatus.GoToDest);
        else if (agv.Dock) Moving(TaskStatus.AgvBackToHome);
        else Moving(TaskStatus.GoToPick);
    }
}
