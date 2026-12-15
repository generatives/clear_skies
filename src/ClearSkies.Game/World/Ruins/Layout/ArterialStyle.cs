namespace ClearSkies.Game.Ruins.Layout;

/// <summary>
/// Winding main roads (avenues) out from its ports on every layer, each layer its own, with messy side lanes off
/// them that turn, fork and run into each other; its fixed-size children are rooms along them, each with a door onto
/// its road. A layer with no port of its own starts from a shaft down from the roads above. (Flexible children, if it
/// has any, are grown as blobs first, as <see cref="GrowStyle"/> does.)
/// </summary>
public sealed class ArterialStyle : ILayoutStyle
{
    /// <summary>Main roads from each start, and how far each runs (cells).</summary>
    public const int Majors = 3, MajorReach = 36;
    /// <summary>Cells between a road's turns or branches, and the chance of each.</summary>
    public const int SegMin = 4, SegMax = 8;
    public const float TurnChance = 0.5f, BranchChance = 0.3f;
    /// <summary>Chance a road cell starts a side lane (each side), and how far lanes run.</summary>
    public const float LaneChance = 0.14f;
    public const int LaneMin = 4, LaneMax = 14;
    /// <summary>Road cells per extra shaft between layers.</summary>
    public const int CellsPerShaft = 250;
    /// <summary>No free cell is left further than this (cells) from a road, where a lane can reach it.</summary>
    public const int Gap = 4;

    public void Place(TreeLayout t, LayoutNode n, Rng rng)
    {
        var sp = t.Space;
        var kids = n.Node.Children.Select(c => t.AddChild(n, c)).ToList();
        if (kids.Count > 0) GrowStyle.GrowBlobs(t, n, kids, rng);
        GrowStyle.HandOnPorts(t, n);
        t.OpenPorts(n, CellUse.Avenue);

        var layers = n.Cells.Where(c => t.IsFree(n, c)).GroupBy(sp.LayerOf).OrderBy(g => g.Key).ToList();
        var roads = new Dictionary<int, List<int>>(); // layer -> its road cells
        foreach (var g in layers)
        {
            int f = g.Key;
            var mine = roads[f] = [];
            var starts = n.Ports.Where(p => sp.LayerOf(p.Cell) == f && t.IsWay(n, p.Cell)).Select(p => p.Cell).Distinct().ToList();
            if (starts.Count == 0 && roads.TryGetValue(f - 1, out var above) && above.Count > 0)
            {
                // A shaft down from a road on the layer above.
                var down = above.Select(c => c + sp.N).Where(c => t.IsFree(n, c) && t.IsInner(n, c)).ToList();
                if (down.Count > 0)
                {
                    int c = down[rng.Int(0, down.Count - 1)];
                    sp.Use[c] = CellUse.Avenue;
                    sp.AddShaft(c, c - sp.N);
                    starts.Add(c);
                }
            }
            if (starts.Count == 0)
            {
                var cells = g.ToList();
                for (int k = 0; k < 64 && starts.Count == 0; k++)
                {
                    int c = cells[rng.Int(0, cells.Count - 1)];
                    if (t.IsFree(n, c) && t.IsInner(n, c)) { sp.Use[c] = CellUse.Avenue; starts.Add(c); }
                }
            }
            mine.AddRange(starts);
            var majors = new List<(int Cell, int Dir)>();
            foreach (int s in starts)
            {
                var dirs = new List<int> { 0, 1, 2, 3 };
                rng.Shuffle(dirs);
                for (int k = 0; k < Majors; k++) Walk(t, n, s, dirs[k], CellUse.Avenue, MajorReach, 1, rng, majors);
            }
            mine.AddRange(majors.Select(x => x.Cell));
            var lanes = new List<(int Cell, int Dir)>();
            foreach (var (c, d) in majors)
            foreach (int side in Perpendicular(d))
                if (rng.Chance(LaneChance)) Walk(t, n, c, side, CellUse.Hall, rng.Int(LaneMin, LaneMax), 2, rng, lanes);
            mine.AddRange(lanes.Select(x => x.Cell));
            FillGaps(t, n, mine, rng);
        }

        // More shafts where one layer's roads run over the next's.
        foreach (var (f, mine) in roads)
        {
            if (!roads.ContainsKey(f + 1)) continue;
            var over = mine.Where(c => t.IsWay(n, c + sp.N) && !sp.Shafts.Contains(c)).ToList();
            rng.Shuffle(over);
            for (int k = 0; k < Math.Min(over.Count, mine.Count / CellsPerShaft); k++) sp.AddShaft(over[k], over[k] + sp.N);
        }

        RoomsAlongRoads(t, n, roads.Values.SelectMany(x => x).Distinct().ToList(), rng);
    }

    /// <summary>More lanes, each from the road nearest the free cell furthest from any road, towards it, until none is
    /// more than <see cref="Gap"/> cells from a road.</summary>
    private static void FillGaps(TreeLayout t, LayoutNode n, List<int> roads, Rng rng)
    {
        var sp = t.Space;
        var tried = new HashSet<(int, int)>();
        var dist = new Dictionary<int, (int D, int From, int Dir)>();
        var q = new Queue<int>();
        for (int round = 0; round < 1000 && roads.Count > 0; round++)
        {
            dist.Clear();
            foreach (int r in roads)
                if (t.IsWay(n, r)) { dist[r] = (0, r, -1); q.Enqueue(r); }
            var far = new List<int>();
            while (q.TryDequeue(out int c))
            {
                var (d, _, dir) = dist[c];
                if (d > Gap && !tried.Contains((dist[c].From, dir))) far.Add(c);
                for (int k = 0; k < 4; k++)
                {
                    int e = sp.Step(c, k);
                    if (e < 0 || dist.ContainsKey(e) || !Open(t, n, e)) continue;
                    dist[e] = (d + 1, dist[c].From, dir < 0 ? k : dir);
                    q.Enqueue(e);
                }
            }
            if (far.Count == 0) return;
            // Several lanes a round, towards the furthest cells well apart from each other.
            far.Sort((a, b) => dist[b].D.CompareTo(dist[a].D));
            var chosen = new List<int>();
            var made = new List<(int, int)>();
            foreach (int c in far)
            {
                if (chosen.Count == 16) break;
                if (chosen.Any(x => Math.Abs(sp.IOf(x) - sp.IOf(c)) + Math.Abs(sp.JOf(x) - sp.JOf(c)) <= 3 * Gap)) continue;
                chosen.Add(c);
                var (_, start, first) = dist[c];
                if (!tried.Add((start, first))) continue;
                Walk(t, n, start, first, CellUse.Hall, rng.Int(LaneMin, LaneMax), 1, rng, made);
            }
            roads.AddRange(made.Select(x => x.Item1));
        }
    }

    private static int[] Perpendicular(int d) => d < 2 ? [2, 3] : [0, 1];

    /// <summary>Runs a road from <paramref name="start"/> along <paramref name="dir"/> through n's free inner cells:
    /// straight for a few cells at a time, then maybe turning or branching; it stops after <paramref name="reach"/> cells,
    /// where it can't go on (after one try at turning), or where it meets another road.</summary>
    private static void Walk(TreeLayout t, LayoutNode n, int start, int dir, CellUse use, int reach, int branches, Rng rng, List<(int, int)> made)
    {
        var sp = t.Space;
        int pos = start, seg = rng.Int(SegMin, SegMax);
        for (int len = 0; len < reach; len++)
        {
            int next = sp.Step(pos, dir);
            if (!Open(t, n, next))
            {
                var side = Perpendicular(dir)[rng.Int(0, 1)];
                int other = sp.Step(pos, side);
                if (!Open(t, n, other)) return;
                dir = side; next = other;
            }
            sp.Use[next] = use;
            made.Add((next, dir));
            // Met another road (beside it, not the one it came from): joined up, so stop.
            for (int d = 0; d < 4; d++)
            {
                int e = sp.Step(next, d);
                if (e != pos && t.IsWay(n, e)) return;
            }
            pos = next;
            if (--seg == 0)
            {
                seg = rng.Int(SegMin, SegMax);
                if (branches > 0 && rng.Chance(BranchChance))
                    Walk(t, n, pos, Perpendicular(dir)[rng.Int(0, 1)], use, reach / 2, branches - 1, rng, made);
                if (rng.Chance(TurnChance)) dir = Perpendicular(dir)[rng.Int(0, 1)];
            }
        }
    }

    private static bool Open(TreeLayout t, LayoutNode n, int c) => c >= 0 && t.IsFree(n, c) && t.IsInner(n, c);

    /// <summary>n's fixed-size children as rooms beside its roads (in a random order of road sides, so they spread over
    /// every layer), each with a door onto the road, until each request has its share.</summary>
    private static void RoomsAlongRoads(TreeLayout t, LayoutNode n, List<int> roads, Rng rng)
    {
        var sp = t.Space;
        var sides = new List<(int Road, int Dir)>();
        foreach (int c in roads)
            for (int d = 0; d < 4; d++)
                if (t.IsFree(n, sp.Step(c, d))) sides.Add((c, d));
        rng.Shuffle(sides);
        long free = n.Cells.Count(c => t.IsFree(n, c));
        foreach (var r in n.Node.Requests)
        {
            long want = r.Fill > 0 ? (long)(r.Fill * free) : rng.Int(r.Count.Min, Math.Min(r.Count.Max, 100_000));
            long got = 0;
            foreach (var (road, dir) in sides)
            {
                if (got >= want) break;
                int door = sp.Step(road, dir);
                if (!t.IsFree(n, door)) continue;
                var (w, d, layers, h) = TreeLayout.PickSize(r, rng);
                CellBox? fit = null;
                for (int attempt = 0; attempt < 4 && fit == null; attempt++)
                {
                    if (attempt == 3) { w = Math.Max(1, (r.Type.Size!.W.Min + 3) / 4); d = Math.Max(1, (r.Type.Size.D.Min + 3) / 4); }
                    int o = rng.Int(0, w - 1);
                    var b = Box(sp, door, dir, w, d, o, sp.LayerOf(road), layers, h);
                    if (t.Fits(n, b)) fit = b;
                }
                if (fit is not { } box) continue;
                t.PlaceBox(n, r, box);
                t.Join(n, road, door);
                got += r.Fill > 0 ? box.Width * box.Depth * box.Layers : 1;
            }
        }
    }

    /// <summary>A box <paramref name="w"/> along the road and <paramref name="d"/> away from it, with cell
    /// <paramref name="door"/> on its road side, <paramref name="o"/> cells along.</summary>
    private static CellBox Box(RuinSpace sp, int door, int dir, int w, int d, int o, int bottom, int layers, int h)
    {
        int i = sp.IOf(door), j = sp.JOf(door);
        return dir switch
        {
            0 => new CellBox(i, j - o, i + d, j - o + w, bottom, layers, h),
            1 => new CellBox(i - d + 1, j - o, i + 1, j - o + w, bottom, layers, h),
            2 => new CellBox(i - o, j, i - o + w, j + d, bottom, layers, h),
            _ => new CellBox(i - o, j - d + 1, i - o + w, j + 1, bottom, layers, h),
        };
    }
}
