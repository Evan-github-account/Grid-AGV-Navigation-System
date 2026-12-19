namespace AgvVcs.Core;

/// <summary>Demo map: stations on the left, storage in the middle, chargers on the right (same as Python demo_data).</summary>
public static class DemoMap
{
    public static World Create(int? seed = null)
    {
        const int W = 26, H = 14;
        var w = new World(seed) { Map = new MapModel(W, H, "demo") };
        var m = w.Map;
        int k = 0;
        foreach (int by in new[] { 2, 6, 10 })
        {
            foreach (int bx in new[] { 7, 12, 17 })
            {
                for (int dy = 0; dy < 2; dy++)
                    for (int dx = 0; dx < 4; dx++)
                    {
                        var n = m.Get(bx + dx, by + dy);
                        n.Type = CellType.Storage;
                        if ((dx + dy + k) % 3 != 0) w.Racks.Add(new Rack($"RACK{w.Racks.Count + 1:000}", n, Heading.UP));
                    }
                k++;
            }
        }
        int[] sy = { 2, 5, 8, 11 };
        for (int i = 0; i < sy.Length; i++)
        {
            var n = m.Get(1, sy[i]);
            n.Type = CellType.Station; n.Name = $"S{i + 1}"; n.Face = Heading.LEFT; n.ProcessTime = 6;
        }
        for (int y = 0; y < H; y++) m.Get(0, y).Type = CellType.Obstacle;
        foreach (int y in new[] { 0, 1, 3, 4, 6, 7, 9, 10, 12, 13 }) m.Get(1, y).Type = CellType.Obstacle;
        foreach (var (x, y) in new[] { (4, 4), (4, 9), (23, 0), (23, 13) }) m.Get(x, y).Type = CellType.Obstacle;
        foreach (int y in new[] { 3, 6, 9 }) m.Get(W - 1, y).Type = CellType.Charger;
        // parking spots: outermost aisle rows at top and bottom (y=1 and y=12 stay driving lanes)
        foreach (int y in new[] { 0, H - 1 })
            for (int x = 7; x < 21; x++) m.Get(x, y).Type = CellType.Parking;
        w.SyncChargers();
        // AGVs start on parking spots
        for (int i = 0; i < 5; i++) w.AddAgv($"AGV{i + 1:00}", m.Get(7 + i, 0), Heading.UP, 55 + i * 10);
        return w;
    }
}
