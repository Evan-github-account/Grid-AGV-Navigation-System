using System.Drawing;

namespace AgvVcs.Core;

public class Rack
{
    public string Name;
    public Node Location;
    public Node Home;               // home of the rack (original storage cell)
    public Heading Face;            // current heading of face F1
    public RackStatus Status = RackStatus.Idle;
    public Agv Agv;

    public Rack(string name, Node loc, Heading face) { Name = name; Location = loc; Home = loc; Face = face; }

    /// <summary>Current global heading of one rack face (original RackFace2Heading).</summary>
    public Heading FaceHeading(RackFace f) =>
        f == RackFace.None ? Heading.UNKNOWN : (Heading)(((int)Face + (int)f - 1) % 4);

    public void Rotate(int delta) => Face = (Heading)((((int)Face + delta) % 4 + 4) % 4);
}

public class ChargeStation
{
    public int Seq;
    public Node Node;
    public ChargeStationStatus Status = ChargeStationStatus.Idle;
    public Agv Agv;
    public bool Auto = true;

    public ChargeStation(int seq, Node node) { Seq = seq; Node = node; }

    public bool Link(Agv agv, World w)
    {
        if (Status != ChargeStationStatus.Idle)
        {
            w.Log($"Charger {Node} failed to link {agv.Name}: {Status}");
            return false;
        }
        Agv = agv;
        Status = ChargeStationStatus.Work;
        return true;
    }

    public void Unlink() { Status = ChargeStationStatus.Idle; Agv = null; }
}

/// <summary>
/// AGV (original AGV.cs). Communication and simulation are decoupled; hardware state is updated by an IAgvDriver.
/// The state is kept in separate fields (Link / Mode / Fault / Motion / Action / Charging), each answering one question;
/// <see cref="Status"/> is derived from them.
/// </summary>
public class Agv
{
    public static readonly Color[] Colors =
    {
        Color.FromArgb(230, 25, 75), Color.FromArgb(60, 180, 75), Color.FromArgb(67, 99, 216),
        Color.FromArgb(245, 130, 49), Color.FromArgb(145, 30, 180), Color.FromArgb(66, 212, 244),
        Color.FromArgb(240, 50, 230), Color.FromArgb(154, 99, 36), Color.FromArgb(70, 153, 144),
        Color.FromArgb(128, 128, 0),
    };

    private readonly World world;
    public string Name;
    public Node Loc;
    public Heading Heading;
    // ---- state: separate fields, Status is derived from them ----
    public LinkState Link = LinkState.Sim;      // is the VCS talking to it
    public Mode Mode = Mode.Auto;               // AGV-side auto / manual switch
    public bool Fault;                          // failed action or set by the operator
    public Motion Motion = Motion.Stopped;      // what the body is doing (with target / turn angle)
    public ActionState Action = ActionState.None; // station action running (lift / drop / rotate rack / charge)
    public bool Charging;                       // connected to a charger and charging
    public bool ChargeStopped;                  // charge-stop action finished (charge task may leave)
    public int ActionTicks;                     // SimDriver: ticks the current action has been running
    public double ActionSince;                  // when the current action started
    public double Energy;
    public double Speed;
    public bool Dock;
    public MTask CurrentTask;
    public Rack CurrentRack;
    public bool SkipTask;                       // operator: do not give this AGV new tasks
    public Color Color;
    public List<Node> ReceivedPath = new();
    public int Mileage;
    public int TurnProgress;   // in-place turning progress (ticks)
    // static / idle timers
    public bool Static = true;
    public double StaticSince;
    public bool WaitTimeout;
    public double WaitTimeoutTime;
    public double IdleSince;
    public bool IdleTimeout;

    public Agv(World w, string name, Node loc, Heading heading, double energy)
    {
        world = w; Name = name; Loc = loc; Heading = heading; Energy = energy;
        Color = Colors[w.Agvs.Count % Colors.Length];
        StaticSince = w.Time;
        IdleSince = w.Time;
        ActionSince = w.Time;
        WaitTimeoutTime = RandTimeout();
    }

    private double RandTimeout() =>
        world.Params.ReRouteMin + world.Rng.NextDouble() * (world.Params.ReRouteMax - world.Params.ReRouteMin);

    // ================================================================ state
    public Health Health => Fault ? Health.Fault : Health.Ok;

    /// <summary>Has a task that needs driving, but the AGV stands still.</summary>
    public bool Blocked => CurrentTask != null && Dirs.MoveTaskStates.Contains(CurrentTask.Status) &&
                           Motion.Kind == MotionKind.Stopped && !Action.Active && !Charging;

    /// <summary>The task whose rack is being processed at a station while this AGV holds it, or null.</summary>
    public RackHookTask ProcessingTask => CurrentTask is RackHookTask t && t.Processing ? t : null;

    /// <summary>Summary of the state fields (most important first).</summary>
    public AgvStatus Status
    {
        get
        {
            if (!Link.Up()) return AgvStatus.Disconnected;
            if (Fault) return AgvStatus.HWError;
            if (Mode == Mode.Manual) return AgvStatus.Manual;
            if (Action.Active) return Action.Kind switch
            {
                ActionKind.Lift => AgvStatus.Docking,
                ActionKind.Drop => AgvStatus.UnDocking,
                ActionKind.RotateRack => AgvStatus.Rotating,
                ActionKind.ChargeStart => AgvStatus.Charging,
                _ => AgvStatus.UnCharging,
            };
            if (Charging) return AgvStatus.Charging;
            if (ChargeStopped) return AgvStatus.ChargeFinish;
            if (Motion.Kind == MotionKind.Turning) return AgvStatus.Rotating;
            if (ProcessingTask != null && Motion.Kind == MotionKind.Stopped) return AgvStatus.Processing;
            if (Motion.Kind == MotionKind.Moving) return AgvStatus.Working;
            if (Blocked) return AgvStatus.Blocked;
            return AgvStatus.Idle;
        }
    }

    /// <summary>One line for the GUI, e.g. "moving to (8,4), 5 cells left | carrying R03".</summary>
    public string DescribeState()
    {
        var parts = new List<string>();
        if (!Link.Up()) parts.Add(Link.Text());
        else
        {
            if (Fault) parts.Add("fault");
            if (Mode == Mode.Manual) parts.Add("manual");
            if (Action.Active) parts.Add(Action.Describe());
            else if (Charging) parts.Add($"charging {Energy:F0}%");
            else if (ChargeStopped) parts.Add("charge finished");
            else if (Motion.Kind != MotionKind.Stopped) parts.Add(Motion.Describe());
            else if (ProcessingTask != null) parts.Add(ProcessingTask.ProcessText());
            else if (Blocked) parts.Add($"waiting for right of way {world.Time - StaticSince:F0}s");
            else if (parts.Count == 0) parts.Add("idle");
        }
        if (Dock && CurrentRack != null && CurrentRack.Agv == this) parts.Add($"carrying {CurrentRack.Name}");
        if (SkipTask) parts.Add("no tasks");
        return string.Join(" | ", parts);
    }

    /// <summary>The task's planned route from the current cell on (empty if there is none).</summary>
    public List<Node> PlannedAhead()
    {
        var route = CurrentTask?.Route;
        if (route == null) return new List<Node>();
        int i = route.IndexOf(Loc);
        return i < 0 ? new List<Node>() : route.Skip(i).ToList();
    }

    /// <summary>Estimated duration of an action in seconds (null = no estimate).</summary>
    public double? ActionEstimate(ActionState a)
    {
        var p = world.Params;
        if (a.Kind is ActionKind.Lift or ActionKind.Drop) return p.LiftSeconds;
        if (a.Kind == ActionKind.RotateRack && a.Turn.HasValue)
            return Math.Abs(a.Turn.Value) / 90 * Math.Max(1, p.TurnTicks) * p.TickSeconds;
        return null;
    }

    /// <summary>Set the running action; keeps its start time while the same action goes on and fills in the estimated time left.</summary>
    public void SetAction(ActionState a)
    {
        double now = world.Time;
        if (a.Kind != Action.Kind) ActionSince = now;
        var est = a.Active ? ActionEstimate(a) : null;
        a.Left = est.HasValue ? est.Value - (now - ActionSince) : null;
        Action = a;
    }

    /// <summary>Called once per tick after the driver updated the state.</summary>
    public void UpdateIdleTimer()
    {
        double now = world.Time;
        if (Status == AgvStatus.Idle)
        {
            if (now - IdleSince > world.Params.IdleChargeAfter) IdleTimeout = true;
        }
        else { IdleSince = now; IdleTimeout = false; }
    }

    /// <summary>Can be driven by the VCS (manual mode only blocks new tasks, see Scheduler.CommonCheck).</summary>
    public bool Available => Link.Up() && !Fault;

    public void SetStatic(bool v)
    {
        double now = world.Time;
        if (!v) { StaticSince = now; WaitTimeout = false; }
        else
        {
            bool timeout = now - StaticSince > WaitTimeoutTime;
            if (timeout && !WaitTimeout)
            {
                WaitTimeoutTime = RandTimeout(); // randomised so several AGVs do not give way at the same moment
                if (CurrentTask == null) ResetLocation();
            }
            WaitTimeout = timeout;
        }
        Static = v;
    }

    public void RestartStaticCounter() { StaticSince = world.Time; WaitTimeout = false; }

    /// <summary>Clear all reservations of this AGV except its current cell (the original cleared every AGV on the node - fixed).</summary>
    public void ResetLocation()
    {
        foreach (var n in world.Map.Nodes())
            if (n.PassList.Count > 0) n.RemoveAgv(this);
        HoldLocation();
    }

    /// <summary>Invariant: an AGV always holds the node it stands on (time 0).</summary>
    public void HoldLocation()
    {
        foreach (var p in Loc.PassList)
            if (p.Agv == this) { p.Time = 0; return; }
        Loc.SetPassInfo(this, Speed, 0, Heading.UNKNOWN, true);
    }
}

/// <summary>AGV driver interface, implemented by the simulator (and later a real connection).</summary>
public interface IAgvDriver
{
    void Step(Agv agv);
}

/// <summary>
/// Virtual AGV (original AGV.simulator / simTaskThread / simupdate): each tick performs lift / drop / rotate / charge
/// according to the task state and moves one cell along the granted path.
/// </summary>
public class SimDriver : IAgvDriver
{
    private readonly World w;
    public SimDriver(World world) { w = world; }

    private static bool IsAction(TaskStatus s) =>
        s is TaskStatus.Picking or TaskStatus.UnPicking or TaskStatus.Rotate or TaskStatus.Charging or TaskStatus.UnCharging;

    public void Step(Agv agv)
    {
        var p = w.Params;
        double dt = p.TickSeconds;
        agv.Link = LinkState.Sim;
        agv.ChargeStopped = false;
        if (agv.Fault)
        {
            agv.Speed = 0;
            agv.Motion = Motion.Stopped;
            agv.Action = ActionState.None;
            agv.SetStatic(true);
            return;
        }

        var task = agv.CurrentTask;
        TaskStatus? st = task?.Status;
        var prevAction = agv.Action.Kind;
        var newAction = ActionState.None;
        int liftTicks = Math.Max(1, (int)Math.Round(p.LiftSeconds / dt));

        int Started(ActionKind kind)   // ticks the action has run, this one included
        {
            agv.ActionTicks = prevAction == kind ? agv.ActionTicks + 1 : 1;
            return agv.ActionTicks;
        }

        if (task == null)
        {
            agv.Charging = false;
            if (agv.Dock && agv.CurrentRack != null) Undock(agv); // task cancelled: put the rack down where it is
        }
        else if (st == TaskStatus.UnCharging) { agv.Charging = false; agv.ChargeStopped = true; agv.Dock = false; }
        else if (st == TaskStatus.Charging) { agv.Dock = true; agv.Charging = true; }
        else if (st == TaskStatus.Picking)
        {
            // the rack is on top after liftTicks
            var rack = w.RackAt(agv.Loc);
            if (Started(ActionKind.Lift) >= liftTicks && rack != null) { agv.Dock = true; agv.CurrentRack = rack; rack.Agv = agv; }
            newAction = new ActionState(ActionKind.Lift, rack?.Name, agv.Loc);
        }
        else if (st == TaskStatus.UnPicking)
        {
            newAction = new ActionState(ActionKind.Drop, agv.CurrentRack?.Name, agv.Loc);
            if (Started(ActionKind.Drop) >= liftTicks) Undock(agv);
        }
        else if (st == TaskStatus.Rotate)
        {
            var target = task.TargetHeading();
            var rack = agv.Dock ? agv.CurrentRack : null;
            int? turn = Dirs.TurnDegrees(agv.Heading, target);
            newAction = new ActionState(ActionKind.RotateRack, rack?.Name, agv.Loc, turn);
            int quarters = turn.HasValue ? Math.Abs(turn.Value) / 90 : 0;
            if (quarters > 0 && Started(ActionKind.RotateRack) >= Math.Max(1, p.TurnTicks) * quarters)
            {
                int delta = (((int)target.Value - (int)agv.Heading) % 4 + 4) % 4;
                agv.Heading = target.Value;
                rack?.Rotate(delta);
            }
        }
        agv.SetAction(newAction);

        // Moving: the AGV must face the travel direction; otherwise it first turns 90 deg in place (TurnTicks per 90 deg).
        // While carrying, the turntable compensates so the rack keeps its heading (only the Rotate action at a station turns the rack).
        bool moved = false, turning = false;
        var motion = Motion.Stopped;
        var path = agv.ReceivedPath;
        if (!(st.HasValue && IsAction(st.Value)) && path.Count > 1 && path[0] == agv.Loc)
        {
            var nxt = path[1];
            if (Math.Abs(nxt.X - agv.Loc.X) + Math.Abs(nxt.Y - agv.Loc.Y) == 1)
            {
                var want = Dirs.Between(agv.Loc, nxt);
                if (agv.Heading == Heading.UNKNOWN) agv.Heading = want;
                if (agv.Heading != want)
                {
                    turning = true;
                    motion = Motion.Turning(Dirs.TurnDegrees(agv.Heading, want));
                    if (++agv.TurnProgress >= Math.Max(1, p.TurnTicks))
                    {
                        agv.TurnProgress = 0;
                        int diff = ((int)want - (int)agv.Heading + 4) % 4;
                        agv.Heading = (Heading)(((int)agv.Heading + (diff == 3 ? 3 : 1)) % 4);
                    }
                }
                else
                {
                    agv.Loc = nxt;
                    agv.Mileage++;
                    moved = true;
                    agv.Energy -= p.DrainPerMove;
                    agv.ReceivedPath = path.Skip(1).ToList();
                    // one Moving per straight run: same target until the next turning point
                    var ahead = agv.ReceivedPath;
                    motion = ahead.Count > 1 && Dirs.Between(ahead[0], ahead[1]) == want
                        ? Motion.Along(ahead, agv.PlannedAhead())
                        : Motion.Moving(agv.Loc, 0);   // reached the turning point / path end
                }
            }
        }
        if (!turning) agv.TurnProgress = 0;
        agv.Motion = motion;
        agv.Speed = moved ? p.MaxSpeed : 0;
        agv.SetStatic(!moved && !turning);

        // the rack moves with the AGV
        if (agv.Dock && agv.CurrentRack != null && agv.CurrentRack.Agv == agv) agv.CurrentRack.Location = agv.Loc;
        if (!agv.Dock) agv.CurrentRack = w.RackAt(agv.Loc);

        if (agv.Charging && agv.Loc.Type == CellType.Charger) agv.Energy += p.ChargePerSecond * dt;
        else agv.Energy -= p.DrainPerSecond * dt;
        agv.Energy = Math.Clamp(agv.Energy, 0, 100);
    }

    private static void Undock(Agv agv)
    {
        agv.Dock = false;
        var r = agv.CurrentRack;
        if (r != null && r.Agv == agv) { r.Location = agv.Loc; r.Agv = null; }
    }
}
