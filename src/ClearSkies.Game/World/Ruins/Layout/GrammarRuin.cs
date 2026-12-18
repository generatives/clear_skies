using ClearSkies.Engine.Voxels;
using ClearSkies.Game.Generation;
using System.Diagnostics;
using ClearSkies.Game.Ruins.Grammar;

namespace ClearSkies.Game.Ruins.Layout;

/// <summary>How much of a laid-out ruin can be walked to from its entrances.</summary>
public readonly record struct Reach(int Rooms, int RoomsReached, int WayCells, int WaysReached, IReadOnlySet<int> ReachedRooms, IReadOnlySet<int> ReachedWays)
{
    public double RoomShare => Rooms == 0 ? 1 : RoomsReached / (double)Rooms;
}

/// <summary>
/// A ruin made by the grammar: the island's rock grown out from its entrance (see <see cref="RuinSite"/>), the
/// settlement's tree expanded for the population (<see cref="RuinGrammar.Expand"/>) and laid out in it
/// (<see cref="TreeLayout"/>), then turned into boxes of blocks to carve (<see cref="RuinCarving"/>).
/// </summary>
public sealed class GrammarRuin
{
    public readonly RuinSite Site;
    public readonly RuinSpace Space;
    public readonly TreeLayout Layout;
    public readonly RuinCarving Carving;
    public readonly TimeSpan SiteTime, ExpandTime, LayoutTime, CarveTime;

    private GrammarRuin(RuinSite site, RuinSpace space, TreeLayout layout, RuinCarving carving, TimeSpan[] times)
    {
        Site = site; Space = space; Layout = layout; Carving = carving;
        (SiteTime, ExpandTime, LayoutTime, CarveTime) = (times[0], times[1], times[2], times[3]);
    }

    /// <summary>The ruin on island <paramref name="island"/> of the sample, for <see cref="RuinSettings.Population"/> people.</summary>
    public static GrammarRuin Build(LandmassSample sample, int island, RuinSettings settings, RuinGrammar grammar)
    {
        TreeLayout.CheckStyles(grammar);
        RuinFurnishing.Check(grammar);
        var sw = Stopwatch.StartNew();
        var times = new TimeSpan[4];
        // The tree first: what the people need sets how much rock to take (with no limit on space yet).
        ulong seed = SplitMix64Rng.Mix(SplitMix64Rng.Mix(sample.Seed, (ulong)(uint)sample.Landmass.X << 32 | (uint)sample.Landmass.Z), (ulong)island);
        var root = grammar.Expand(seed, settings.Population);
        long need = TreeLayout.CellsFor(root);
        times[1] = sw.Elapsed; sw.Restart();

        var siteSettings = new RuinSettings
        {
            Population = settings.Population, Area = need * RuinSpace.Cell * RuinSpace.Cell,
            MaxFloors = settings.MaxFloors, Aspect = settings.Aspect, GapCost = settings.GapCost,
            PieceEntranceArea = settings.PieceEntranceArea, Roughness = settings.Roughness, FloorShare = settings.FloorShare,
        };
        var site = RuinSite.Build(sample, island, siteSettings);
        // Not enough rock for all of it: spend the budgets again with the space the site found as one more limit.
        if (site.Area < site.TargetArea)
        {
            root = grammar.Expand(seed, settings.Population, TreeLayout.SpaceCells, site.Area / (RuinSpace.Cell * RuinSpace.Cell));
        }
        var space = RuinSpace.Of(site);
        times[0] = sw.Elapsed; sw.Restart();

        var layout = TreeLayout.Run(space, root, site.Entrances.Select(e => space.Index(e.Floor, e.Cell % site.Nx, e.Cell / site.Nx)));
        times[2] = sw.Elapsed; sw.Restart();

        var (boxes, towers) = ToBoxes(layout);
        var carving = new RuinCarving(site, boxes, towers);
        times[3] = sw.Elapsed;
        return new GrammarRuin(site, space, layout, carving, times);
    }

    /// <summary>The blocks to carve: ways (shells one block outside them, so where ways meet each one's air cuts the
    /// other's wall), rooms (shells of their type's walls and floor, carved after the ways so a room's walls are its own
    /// where it meets a way), doors and shafts (air, cut after all the shells), entrance towers, then what's left in the
    /// rooms and ways (see <see cref="RuinFurnishing"/>).</summary>
    public static (BlockBox[] Boxes, List<BlockBox> Towers) ToBoxes(TreeLayout layout)
    {
        var sp = layout.Space;
        const int C = RuinSpace.Cell, P = RuinSpace.Pitch;
        var boxes = new List<BlockBox>();
        var towers = new List<BlockBox>();
        int X(int i) => sp.X0 + i * C;
        int Z(int j) => sp.Z0 + j * C;

        // Ways, merged into rectangles of one use per layer.
        var done = new bool[sp.N];
        for (int f = 0; f < sp.Layers; f++)
        {
            Array.Clear(done);
            for (int j = 0; j < sp.Nz; j++)
            for (int i = 0; i < sp.Nx; i++)
            {
                int k = i + sp.Nx * j;
                var use = sp.Use[f * sp.N + k];
                if (done[k] || !RuinSpace.IsWay(use) || sp.Owner[f * sp.N + k] < 0) continue;
                bool Same(int c) => !done[c - f * sp.N] && sp.Use[c] == use && sp.Owner[c] >= 0;
                int i1 = i + 1;
                while (i1 < sp.Nx && Same(f * sp.N + i1 + sp.Nx * j)) i1++;
                int j1 = j + 1;
                for (; j1 < sp.Nz; j1++)
                {
                    bool row = true;
                    for (int a = i; a < i1 && row; a++) row = Same(f * sp.N + a + sp.Nx * j1);
                    if (!row) break;
                }
                for (int b = j; b < j1; b++) for (int a = i; a < i1; a++) done[a + sp.Nx * b] = true;
                int h = use == CellUse.Avenue ? P : RuinSpace.HallHeight, y = sp.FloorY(f);
                boxes.Add(new BlockBox(X(i) - 1, y, Z(j) - 1, X(i1) + 1, y + h, Z(j1) + 1, BoxOp.Room));
            }
        }
        var ways = boxes.ToList();

        var rooms = new List<RuinFurnishing.RoomShell>();
        foreach (var n in layout.Nodes)
            if (n.IsRoom && n.Box is { } b)
            {
                var type = n.Node.Type;
                var shell = new BlockBox(X(b.I0), sp.FloorY(b.Bottom), Z(b.J0), X(b.I1), sp.FloorY(b.Bottom) + b.Height, Z(b.J1), BoxOp.Room,
                    type.Walls ?? BlockId.StoneBrick, type.Floor ?? BlockId.StoneBrick);
                boxes.Add(shell);
                rooms.Add(new RuinFurnishing.RoomShell(shell, type, n.Node.Seed));
            }

        // Doors: two blocks wide and three tall at the middle of the cells' shared edge, through both walls.
        foreach (var n in layout.Nodes)
        foreach (var (a, b) in n.Doors)
        {
            int lo = Math.Min(a, b), y = sp.FloorY(sp.LayerOf(lo)) + 1;
            int i = sp.IOf(lo), j = sp.JOf(lo);
            if (Math.Abs(a - b) == 1)
            {
                int bx = X(i + 1), cz = Z(j) + C / 2;
                boxes.Add(new BlockBox(bx - 1, y, cz - RuinCarving.DoorWidth / 2, bx + 1, y + RuinCarving.DoorHeight, cz - RuinCarving.DoorWidth / 2 + RuinCarving.DoorWidth, BoxOp.Air));
            }
            else
            {
                int bz = Z(j + 1), cx = X(i) + C / 2;
                boxes.Add(new BlockBox(cx - RuinCarving.DoorWidth / 2, y, bz - 1, cx - RuinCarving.DoorWidth / 2 + RuinCarving.DoorWidth, y + RuinCarving.DoorHeight, bz + 1, BoxOp.Air));
            }
        }

        // Shafts: from the lower way's floor up through the upper one's.
        foreach (int u in sp.Shafts)
        {
            int f = sp.LayerOf(u), i = sp.IOf(u), j = sp.JOf(u);
            boxes.Add(new BlockBox(X(i), sp.FloorY(f + 1) + 1, Z(j), X(i + 1), sp.FloorY(f) + 1, Z(j + 1), BoxOp.Air));
        }

        // Entrance towers: brick from the way's ceiling up through the ground, a door on the -z side at the surface.
        foreach (int e in sp.Entrances)
        {
            int f = sp.LayerOf(e), i = sp.IOf(e), j = sp.JOf(e), y = sp.FloorY(f);
            int x0 = X(i), z0 = Z(j), x1 = X(i + 1), z1 = Z(j + 1);
            int surface = sp.Surface[i + sp.Nx * j];
            int top = Math.Max(surface, y + P) + RuinCarving.TowerHeight;
            boxes.Add(new BlockBox(x0 - 1, y + P - 1, z0 - 1, x1 + 1, top + 1, z1 + 1, BoxOp.Room));
            towers.Add(new BlockBox(x0 - 1, surface + 1, z0 - 1, x1 + 1, top + 1, z1 + 1, BoxOp.Room));
            int mx = (x0 + x1) / 2;
            boxes.Add(new BlockBox(mx - RuinCarving.DoorWidth / 2, surface + 1, z0 - 1, mx - RuinCarving.DoorWidth / 2 + RuinCarving.DoorWidth, surface + 1 + RuinCarving.DoorHeight, z0, BoxOp.Air));
            boxes.Add(new BlockBox(x0, y + 1, z0, x1, top, z1, BoxOp.Air));
        }

        RuinFurnishing.Add(boxes, rooms, ways, layout.Root.Node.Seed);
        return (boxes.ToArray(), towers);
    }

    /// <summary>What can be walked to from the entrances, the way the blocks are carved: ways side by side open into each
    /// other (whoever's they are), shafts join ways one over the other, doors join rooms to what they open onto.</summary>
    public static Reach Reachable(TreeLayout layout)
    {
        var sp = layout.Space;
        var doorsAt = new Dictionary<int, List<int>>();
        void Add(int a, int b) { if (!doorsAt.TryGetValue(a, out var l)) doorsAt[a] = l = []; l.Add(b); }
        foreach (var n in layout.Nodes) foreach (var (a, b) in n.Doors) { Add(a, b); Add(b, a); }
        var roomCells = new Dictionary<int, List<int>>(); // room id -> its cells with doors
        foreach (var c in doorsAt.Keys)
        {
            int o = sp.Owner[c];
            if (o >= 0 && sp.Use[c] == CellUse.Box) { if (!roomCells.TryGetValue(o, out var l)) roomCells[o] = l = []; l.Add(c); }
        }
        var seenRoom = new HashSet<int>();
        var seen = new HashSet<int>();
        var q = new Queue<int>();
        void Visit(int c)
        {
            if (c < 0 || sp.Owner[c] < 0) return;
            if (RuinSpace.IsWay(sp.Use[c])) { if (seen.Add(c)) q.Enqueue(c); }
            else if (sp.Use[c] == CellUse.Box && seenRoom.Add(sp.Owner[c]) && roomCells.TryGetValue(sp.Owner[c], out var cells))
                foreach (int rc in cells) foreach (int o in doorsAt[rc]) Visit(o);
        }
        foreach (int e in sp.Entrances) Visit(e);
        while (q.TryDequeue(out int c))
        {
            for (int d = 0; d < 4; d++) Visit(sp.Step(c, d));
            if (sp.Shafts.Contains(c)) Visit(sp.Step(c, 4));
            if (sp.Step(c, 5) is int up and >= 0 && sp.Shafts.Contains(up)) Visit(up);
            if (doorsAt.TryGetValue(c, out var l)) foreach (int o in l) Visit(o);
        }
        int rooms = layout.Nodes.Count(n => n.IsRoom);
        int ways = 0;
        for (int c = 0; c < sp.Use.Length; c++) if (sp.Owner[c] >= 0 && RuinSpace.IsWay(sp.Use[c])) ways++;
        return new Reach(rooms, layout.Nodes.Count(n => n.IsRoom && seenRoom.Contains(n.Id)), ways, seen.Count, seenRoom, seen);
    }
}
