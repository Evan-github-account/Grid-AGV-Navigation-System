namespace AgvVcs.Core;

/// <summary>
/// A* path finding (original RoutePlan/PathFinder.cs). Keeps the original weights: turn penalty, reserved-node cost,
/// rejecting opposite traffic, extra cost for static / faulty AGVs.
/// Improvements: PriorityQueue + Dictionary (the original used O(n^2) linear open/closed lists), ignores own reservations,
/// avoids other racks while carrying, no grid copy per search, first-step turn penalty from the AGV heading.
/// </summary>
public static class PathFinder
{
    private readonly record struct Rec(int G, int Px, int Py);

    public static List<Node> FindPath(World world, Node start, Node end, bool dockGrid, Agv agv = null)
    {
        if (start == null || end == null) return null;
        if (start == end) return new List<Node> { start };
        var p = world.Params;
        int gw = p.GWeight, hw = p.HWeight;
        var m = world.Map;
        bool carrying = agv != null && agv.Dock;
        int ex = end.X, ey = end.Y;

        var open = new PriorityQueue<(int g, int x, int y, int px, int py, int dir), (int f, long seq)>();
        var bestOpen = new Dictionary<(int, int), int> { [(start.X, start.Y)] = 0 };
        var closed = new Dictionary<(int, int), Rec>();
        long seq = 0;
        int count = 0, limit = m.Width * m.Height * 4;
        open.Enqueue((0, start.X, start.Y, -1, -1, -1), (0, seq++));

        while (open.Count > 0)
        {
            var (g, x, y, px, py, pdir) = open.Dequeue();
            if (closed.TryGetValue((x, y), out var c0) && c0.G <= g) continue;
            count++;
            closed[(x, y)] = new Rec(g, px, py);
            if (x == ex && y == ey) return Reconstruct(m, closed, start, end);
            if (count > limit) return null;

            for (int i = 0; i < 4; i++)
            {
                int nx = x + Dirs.D[i].dx, ny = y + Dirs.D[i].dy;
                var node = m.Get(nx, ny);
                if (node == null || !node.Enable) continue;
                if (node != end)
                {
                    if (!node.Passable(dockGrid)) continue;
                    if (carrying && world.RackAt(node) != null) continue;
                }
                int newG = g + 1;

                var pl = node.PassList;
                if (pl.Count > 0)
                {
                    var others = pl.Where(q => q.Agv != agv).ToList();
                    if (others.Count > 0)
                    {
                        var ph = pl[0].Agv != agv ? node.PathHeading : others[0].Heading;
                        int phi = (int)ph;
                        if (ph != Heading.UNKNOWN && phi != i && phi % 2 == i % 2) continue; // reject opposite direction
                        if (others.Count > 2) continue;                                      // at most three reservations
                        var first = others[0];
                        if (!first.Agv.Available || first.Agv.Mode == Mode.Manual) newG += 3 * gw; // faulty / disconnected / manually driven AGV
                        if (ph != Heading.UNKNOWN && phi != i) newG += 3 * gw;               // crossing traffic
                        newG += gw;
                        if (others.Count > 1) newG += 2 * gw;
                        if (first.Agv.Static && first.Time == 0) newG += 30 * gw / count;    // static AGV
                    }
                }
                if (pdir >= 0 && pdir % 2 != i % 2) newG += gw;                              // turn
                else if (pdir < 0 && agv != null && agv.Heading != Heading.UNKNOWN && (int)agv.Heading != i)
                    newG += (int)agv.Heading % 2 != i % 2 ? gw : 2 * gw;                       // must turn in place before starting

                if (closed.TryGetValue((nx, ny), out var c) && c.G <= newG) continue;
                if (bestOpen.TryGetValue((nx, ny), out var bo) && bo <= newG) continue;
                bestOpen[(nx, ny)] = newG;
                int h = hw * (Math.Abs(nx - ex) + Math.Abs(ny - ey));
                open.Enqueue((newG, nx, ny, x, y, i), (newG + h, seq++));
            }
        }
        return null;
    }

    private static List<Node> Reconstruct(MapModel m, Dictionary<(int, int), Rec> closed, Node start, Node end)
    {
        var path = new List<Node>();
        int x = end.X, y = end.Y;
        while (true)
        {
            path.Add(m.Get(x, y));
            if (x == start.X && y == start.Y) break;
            var r = closed[(x, y)];
            x = r.Px; y = r.Py;
        }
        path.Reverse();
        return path;
    }
}
