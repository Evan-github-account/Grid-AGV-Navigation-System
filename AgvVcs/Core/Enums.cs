namespace AgvVcs.Core;

/// <summary>Heading; the order must not change (used by path finding).</summary>
public enum Heading { UP = 0, RIGHT = 1, DOWN = 2, LEFT = 3, UNKNOWN = 8 }

/// <summary>Cell type. Parking = parking spot: part of the aisle (passable); idle AGVs park here.</summary>
public enum CellType { Empty, Obstacle, Storage, Charger, Station, Parking }

public enum StationLayout { Rotate, None }

/// <summary>
/// Summary status for display and old code. It is derived from the separate state fields of the AGV
/// (<see cref="Agv.Status"/>); it cannot be set directly.
/// </summary>
public enum AgvStatus
{
    Idle = 1,
    Working = 2,        // moving along a granted path
    Rotating = 3,       // turning in place, or rotating the rack at a station
    Docking = 4,        // lifting a rack
    UnDocking = 6,      // lowering a rack
    Charging = 7,
    UnCharging = 8,
    ChargeFinish = 9,
    Manual = 10,        // AGV switched to manual mode
    Blocked = 11,       // has a task that needs moving, but is stopped (waiting for a path)
    Processing = 12,    // holding a rack at a station while it is processed
    // 100 and above are error states
    Disconnected = 100,
    HWError = 101,
}

// ---- separate AGV state fields (each one answers one question) ---------------------------

/// <summary>Is the VCS talking to the AGV?</summary>
public enum LinkState { Offline, Connecting, Online, Sim }

public enum Mode { Auto, Manual }

public enum Health { Ok, Warn, Fault }

public enum MotionKind { Stopped, Moving, Turning }

public enum ActionKind { None, Lift, Drop, RotateRack, ChargeStart, ChargeStop }

public static class StateText
{
    public static bool Up(this LinkState s) => s is LinkState.Online or LinkState.Sim;

    public static string Text(this LinkState s) => s switch
    {
        LinkState.Offline => "offline", LinkState.Connecting => "connecting", LinkState.Online => "online", _ => "simulated",
    };

    public static string Text(this Mode m) => m == Mode.Manual ? "manual" : "auto";

    public static string Text(this Health h) => h switch { Health.Fault => "fault", Health.Warn => "warning", _ => "ok" };

    public static string Text(this ActionKind k) => k switch
    {
        ActionKind.Lift => "lift rack", ActionKind.Drop => "drop rack", ActionKind.RotateRack => "rotate rack",
        ActionKind.ChargeStart => "start charging", ActionKind.ChargeStop => "stop charging", _ => "none",
    };

    /// <summary>Short tag drawn under an AGV on the map while the action runs.</summary>
    public static string Tag(this ActionKind k) => k switch
    {
        ActionKind.Lift => "Lift", ActionKind.Drop => "Drop", ActionKind.RotateRack => "Rot",
        ActionKind.ChargeStart => "Chg+", ActionKind.ChargeStop => "Chg-", _ => null,
    };
}

/// <summary>What the AGV body is doing: stopped, moving straight to the next turning point (N cells left), or turning in place.</summary>
public sealed class Motion
{
    public readonly MotionKind Kind;
    public readonly Node Target;   // Moving: next turning point of the planned route (or its end)
    public readonly int Cells;     // Moving: cells still to drive to it (0 = just arrived)
    public readonly int Granted;   // Moving: of those, cells already granted
    public readonly int? Turn;     // Turning: remaining signed degrees (+ clockwise, - counter-clockwise)

    public static readonly Motion Stopped = new(MotionKind.Stopped, null, 0, 0, null);

    private Motion(MotionKind kind, Node target, int cells, int granted, int? turn)
    {
        Kind = kind; Target = target; Cells = cells; Granted = granted; Turn = turn;
    }

    public static Motion Moving(Node target, int cells) => new(MotionKind.Moving, target, cells, cells, null);

    public static Motion Turning(int? deg) => new(MotionKind.Turning, null, 0, 0, deg);

    /// <summary>
    /// Moving to the next turning point. granted = path the AGV may drive now, planned = whole route
    /// (both start at the current cell). The turning point comes from the planned route, so it stays
    /// the same while the granted window slides forward.
    /// </summary>
    public static Motion Along(IList<Node> granted, IList<Node> planned = null)
    {
        if (planned == null || planned.Count == 0 || planned.Count < granted.Count ||
            !granted.SequenceEqual(planned.Take(granted.Count)))
            planned = granted;
        var (target, n) = Dirs.StraightRun(planned);
        return new Motion(MotionKind.Moving, target, n, Math.Min(n, Dirs.StraightRun(granted).cells), null);
    }

    public string Describe()
    {
        switch (Kind)
        {
            case MotionKind.Moving:
                string to = Target?.Label ?? "?";
                if (Cells == 0) return $"arrived at {to}";
                string s = $"moving to {to}, {Cells} {(Cells == 1 ? "cell" : "cells")} left";
                return Granted >= Cells ? s : s + $" ({Granted} granted)";
            case MotionKind.Turning:
                return $"turning {Dirs.TurnText(Turn)} in place";
            default:
                return "stopped";
        }
    }

    public override string ToString() => $"Motion({Describe()})";
}

/// <summary>The station action running on the AGV (only one at a time), with what it acts on.</summary>
public sealed class ActionState
{
    public readonly ActionKind Kind;
    public readonly string Rack;   // Lift / Drop / RotateRack: rack name
    public readonly Node Node;     // cell where the action runs
    public readonly int? Turn;     // RotateRack: signed degrees (+ clockwise)
    public double? Left;           // estimated seconds left (negative = over the estimate), set by Agv.SetAction

    public static ActionState None => new(ActionKind.None);

    public ActionState(ActionKind kind, string rack = null, Node node = null, int? turn = null)
    {
        Kind = kind; Rack = rack; Node = node; Turn = turn;
    }

    public bool Active => Kind != ActionKind.None;

    public string Describe()
    {
        if (!Active) return "none";
        string s = Kind.Text();
        if (!string.IsNullOrEmpty(Rack)) s += $" {Rack}";
        if (Kind == ActionKind.RotateRack) s += $" {Dirs.TurnText(Turn)}";
        if (Node != null) s += $" @ {Node.Label}";
        if (Left.HasValue) s += Left.Value >= 0 ? $", about {Left.Value:F1}s left" : $", {-Left.Value:F1}s over the estimate";
        return s;
    }

    public override string ToString() => $"ActionState({Describe()})";
}

public enum TaskStatus
{
    None = 0,
    WaitingAssignAgv = 1,
    WaitingNormalRoute = 10, GoToPick, Picking, UnPicking, GoToDest,
    WaitingQueueRoute = 20, Queue, Rotate, ArriveDest, WaitingBackHome,
    AgvBackToHome, ArriveHome, AgvToIdle, FreeMoving, GoCharge, Charging, UnCharging,
    TaskPause = 100, TaskFinish, CanNotFindRack
}

public enum SubTask { TableToDest, TableToHome, AgvToIdle, Charge, FreeMove }

public enum ActionArrived { ToIdle, Stay, HookOn, HookLeave }

public enum Priority { VeryHigh, High, Normal, Low, VeryLow }

public enum RackFace { F1 = 1, F2, F3, F4, None }

public enum RackStatus { Empty, Idle, Task, Error }

public enum ChargeStationStatus { Idle, Work, RunToIdle, Error }

public enum TaskResult { None, OK, NG }

public static class Dirs
{
    /// <summary>Offsets for up / right / down / left (y axis points down).</summary>
    public static readonly (int dx, int dy)[] D = { (0, -1), (1, 0), (0, 1), (-1, 0) };

    /// <summary>Task states in which the AGV is supposed to drive; stopped in one of them = Blocked.</summary>
    public static readonly HashSet<TaskStatus> MoveTaskStates = new()
    {
        TaskStatus.WaitingNormalRoute, TaskStatus.GoToPick, TaskStatus.GoToDest,
        TaskStatus.WaitingQueueRoute, TaskStatus.Queue, TaskStatus.WaitingBackHome,
        TaskStatus.AgvBackToHome, TaskStatus.AgvToIdle, TaskStatus.FreeMoving, TaskStatus.GoCharge,
    };

    public static Heading Between(Node a, Node b)
    {
        if (a == null || b == null) return Heading.UNKNOWN;
        int dx = b.X - a.X, dy = b.Y - a.Y;
        for (int i = 0; i < 4; i++)
            if (D[i].dx == dx && D[i].dy == dy) return (Heading)i;
        return Heading.UNKNOWN;
    }

    /// <summary>
    /// Signed turn from heading frm to heading to: +90 clockwise, -90 counter-clockwise, 180, 0.
    /// null when a heading is unknown. (Heading order UP RIGHT DOWN LEFT is clockwise on screen.)
    /// </summary>
    public static int? TurnDegrees(Heading? frm, Heading? to)
    {
        if (frm == null || to == null || frm == Heading.UNKNOWN || to == Heading.UNKNOWN) return null;
        int q = (((int)to - (int)frm) % 4 + 4) % 4;
        return q switch { 0 => 0, 1 => 90, 2 => 180, _ => -90 };
    }

    public static string TurnText(int? deg)
    {
        if (deg == null) return "unknown angle";
        if (deg == 0) return "0°";
        return $"{Math.Abs(deg.Value)}° {(deg > 0 ? "CW" : "CCW")}";
    }

    /// <summary>
    /// cells[0] = current cell, then the path ahead. Returns (last cell before the next turn, cells to it):
    /// the AGV drives there in one go, so it is reported as one Moving. (cells[0], 0) if nothing is ahead.
    /// </summary>
    public static (Node target, int cells) StraightRun(IList<Node> cells)
    {
        if (cells.Count < 2) return (cells.Count > 0 ? cells[0] : null, 0);
        var h = Between(cells[0], cells[1]);
        int n = 1;
        while (n + 1 < cells.Count && Between(cells[n], cells[n + 1]) == h) n++;
        return (cells[n], n);
    }

    public static string CellTypeName(CellType t) => t.ToString().ToLowerInvariant();

    public static CellType ParseCellType(string s) => Enum.Parse<CellType>(s, true);
}
