using System.Diagnostics;
using ClearSkies.Engine.Voxels;
using ClearSkies.Game.Generation;
using ClearSkies.Game.Ruins;
using ClearSkies.Game.Ruins.Grammar;
using ClearSkies.Game.Ruins.Layout;

/// <summary>--layout: builds one grammar ruin (see GrammarRuin) on a landmass and reports its timing, what it made,
/// how much of it can be walked to, how long carving its chunks takes and (with --worn) whether any of it shows.</summary>
static class LayoutReport
{
    public static int Run(ulong seed, (int X, int Z) landmass, int island, RuinSettings settings, string? rulesPath, bool worn)
    {
        var grammar = RuinGrammar.Load(File.ReadAllText(rulesPath ?? RuinGrammar.DefaultPath));
        var sw = Stopwatch.StartNew();
        var landscape = worn ? new Landscape(seed, new LandscapeSettings()) : null;
        var sample = new LandmassSample(seed, landmass, landscape);
        Console.WriteLine($"Seed {seed}, landmass {landmass}{(worn ? " (worn ground)" : "")}: sampled in {sw.Elapsed.TotalSeconds:0.0} s");
        if (island >= sample.Islands) { Console.Error.WriteLine($"No island {island}"); return 1; }

        var ruin = GrammarRuin.Build(sample, island, settings, grammar);
        var sp = ruin.Space;
        var t = ruin.Layout;
        long volume = sp.Owner.LongCount(o => o >= 0);
        Console.WriteLine($"Island {island}: {ruin.Site.Floors} layers from y {sp.TopY}, {sp.Nx * RuinSpace.Cell} x {sp.Nz * RuinSpace.Cell} blocks; " +
                          $"{volume * RuinSpace.Cell * RuinSpace.Cell / 1e6:0.00} M blocks² of cells to use");
        Console.WriteLine($"Times: site {ruin.SiteTime.TotalSeconds:0.00} s, grammar {ruin.ExpandTime.TotalMilliseconds:0} ms, " +
                          $"layout {ruin.LayoutTime.TotalSeconds:0.00} s, boxes and index {ruin.CarveTime.TotalMilliseconds:0} ms");

        Console.WriteLine();
        Console.WriteLine("Nodes:");
        foreach (var g in t.Nodes.Where(n => !n.Dropped).GroupBy(n => n.Node.Type.Name).OrderByDescending(g => g.Count()))
        {
            long cells = g.Sum(n => n.Cells.Count);
            Console.WriteLine($"  {g.Key,-12} {g.Count(),7:N0}  {cells * RuinSpace.Cell * RuinSpace.Cell / 1e6,6:0.00} M blocks² of cells");
        }
        Console.WriteLine();
        foreach (var d in t.Root.Children)
        {
            var own = d.Cells.Where(c => sp.Owner[c] >= 0 && (sp.Owner[c] == d.Id || t.Nodes[sp.Owner[c]].Parent == d)).ToList();
            int rooms = d.Children.Count(c => c.IsRoom);
            long roomCells = d.Children.Where(c => c.IsRoom).Sum(c => (long)c.Box!.Value.Width * c.Box.Value.Depth * c.Box.Value.Layers);
            long ways = own.Count(c => sp.Owner[c] == d.Id && RuinSpace.IsWay(sp.Use[c]));
            var layers = own.Select(sp.LayerOf).ToList();
            int asked = d.Node.Children.Count(c => c.Type.Size != null);
            Console.WriteLine($"  {d.Node.Type.Name,-12} #{d.Id,-4} serves {d.Node.Population,6:N0}, {own.Count * 16 / 1e3,6:0} k blocks², layers {(layers.Count > 0 ? layers.Min() : 0)}-{(layers.Count > 0 ? layers.Max() : 0)}, " +
                              $"{rooms,5} of {asked} rooms ({100.0 * roomCells / Math.Max(1, own.Count):0}% of it), ways {100.0 * ways / Math.Max(1, own.Count):0}%, " +
                              $"{d.Ports.Count} ports ({d.Ports.Count(p => p.Outside < 0)} to the surface)");
        }

        var reach = GrammarRuin.Reachable(t);
        foreach (var d in t.Root.Children)
        {
            int all = d.Children.Count(c => c.IsRoom), got = d.Children.Count(c => c.IsRoom && reach.ReachedRooms.Contains(c.Id));
            var ports = string.Join(" ", d.Ports.Select(p => $"{(reach.ReachedWays.Contains(p.Cell) ? "+" : "-")}{(p.Outside < 0 ? "S" : t.NodeOf(p.Outside).Id.ToString())}"));
            Console.WriteLine($"  {d.Node.Type.Name,-12} #{d.Id,-4} {got} of {all} rooms reached; ports {ports}");
        }
        Console.WriteLine();
        Console.WriteLine($"Boxes with no room found (left out) {t.Unplaced.Count}");
        if (Environment.GetEnvironmentVariable("RUINS_DEBUG") != null)
            foreach (var (fn, fc) in t.Failures)
                Console.WriteLine($"  join failed in {fn}: cell {fc} layer {sp.LayerOf(fc)} ({sp.IOf(fc)}, {sp.JOf(fc)}) is {t.NodeOf(fc)} {sp.Use[fc]}, free cells in node {fn.Cells.Count(c => t.IsFree(fn, c))}; {Piece(t, fc)}");
        Console.WriteLine($"Entrances {sp.Entrances.Count}, shafts {sp.Shafts.Count}, rooms dropped (walled in) {t.Nodes.Count(n => n.Dropped)}, other joins that found no way {t.FailedJoins}");
        Console.WriteLine($"Reachable from the entrances: {reach.RoomsReached:N0} of {reach.Rooms:N0} rooms ({100 * reach.RoomShare:0.0}%), " +
                          $"{reach.WaysReached:N0} of {reach.WayCells:N0} way cells");

        // Carve every chunk it touches into a chunk of stone, one at a time.
        var carving = ruin.Carving;
        var blocks = new BlockId[ChunkData.Volume];
        var times = new List<double>(carving.ByChunk.Count);
        foreach (var k in carving.ByChunk.Keys)
        {
            var (cx, cy, cz) = RuinCarving.Unkey(k);
            Array.Fill(blocks, BlockId.Stone);
            long t0 = Stopwatch.GetTimestamp();
            carving.Carve(cx, cy, cz, blocks);
            times.Add(Stopwatch.GetElapsedTime(t0).TotalMicroseconds);
        }
        times.Sort();
        Console.WriteLine($"{carving.Boxes.Length:N0} boxes in {carving.ByChunk.Count:N0} chunks, ~{carving.MemoryBytes / 1e6:0.0} MB; " +
                          $"carving mean {times.Average():0.0} µs, 99% {times[(int)(0.99 * (times.Count - 1))]:0.0} µs a chunk");

        if (landscape != null)
        {
            var (boxes, exposed) = Exposure.Count(carving, seed, landscape);
            Console.WriteLine($"Exposure: {exposed} of {boxes} way and room boxes not fully under the worn ground at a corner or middle");
        }
        return 0;
    }

    /// <summary>Debug: the 6-connected piece of the ruin's cells (any owner) cell c is in: its size, and whether it has an
    /// entrance; and within node-owned cells of the same node subtree.</summary>
    static string Piece(TreeLayout t, int c0)
    {
        var sp = t.Space;
        var ents = sp.Entrances.ToHashSet();
        var seen = new HashSet<int> { c0 };
        var q = new Queue<int>();
        q.Enqueue(c0);
        bool ent = false;
        while (q.TryDequeue(out int c))
        {
            if (ents.Contains(c)) ent = true;
            for (int d = 0; d < 6; d++)
            {
                int e = sp.Step(c, d);
                if (e >= 0 && sp.Owner[e] >= 0 && seen.Add(e)) q.Enqueue(e);
            }
        }
        return $"piece {seen.Count} cells, entrance {(ent ? "yes" : "NO")}";
    }
}

static class Exposure
{
    /// <summary>For every way and room box (not towers), its corners and middle against the game's ground there: how many
    /// boxes' tops aren't under it.</summary>
    public static (int Boxes, int Exposed) Count(RuinCarving carving, ulong seed, Landscape landscape)
    {
        var raw = new HeartWorldGenerator(seed, null, landscape);
        Span<(short Lo, short Hi)> sp = stackalloc (short, short)[32];
        int boxes = 0, exposed = 0;
        foreach (var b in carving.Boxes)
        {
            if (b.Op != BoxOp.Room || carving.Towers.Any(t => t.X0 == b.X0 && t.Z0 == b.Z0 && t.X1 == b.X1 && t.Z1 == b.Z1)) continue; // (towers rise out of the ground)
            boxes++;
            foreach (var (x, z) in new[] { (b.X0, b.Z0), (b.X1 - 1, b.Z0), (b.X0, b.Z1 - 1), (b.X1 - 1, b.Z1 - 1), ((b.X0 + b.X1) / 2, (b.Z0 + b.Z1) / 2) })
            {
                int k = raw.SpansAt(x, z, sp);
                bool under = false;
                for (int q = 0; q < k; q++) if (sp[q].Lo <= b.Y0 && sp[q].Hi >= b.Y1) under = true;
                if (!under)
                {
                    exposed++;
                    if (Environment.GetEnvironmentVariable("RUINS_DEBUG") != null)
                        Console.Error.WriteLine($"  exposed: {b} at ({x}, {z}): spans {string.Join(' ', sp[..k].ToArray().Select(s => $"{s.Lo}..{s.Hi}"))}");
                    break;
                }
            }
        }
        return (boxes, exposed);
    }
}
