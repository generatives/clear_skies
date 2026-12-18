using ClearSkies.Engine.Voxels;
using ClearSkies.Game.Generation;
using ClearSkies.Game.Ruins.Grammar;

namespace ClearSkies.Game.Ruins.Layout;

/// <summary>
/// What's left inside a ruin's rooms and ways, as boxes to carve after the shells and air (see <see cref="RuinCarving"/>):
/// each room's furniture by its type's kit (<see cref="NodeType.Furnish"/>), and decay everywhere: walls broken open
/// with rubble spilled under them, heaps and scattered stones, rotten patches of wooden floors, sagging beams. Kept clear
/// of doors, shafts and towers (any air box), so nothing it puts down blocks a way through.
/// </summary>
public static class RuinFurnishing
{
    /// <summary>The kits a room type can be furnished with.</summary>
    public static readonly IReadOnlyList<string> Kits = ["hearth", "bedroom", "store", "market"];

    /// <summary>Throws FormatException if a type in the rules names a kit there isn't.</summary>
    public static void Check(RuinGrammar grammar)
    {
        foreach (var t in grammar.Types.Values)
            if (t.Furnish != null && !Kits.Contains(t.Furnish))
                throw new FormatException($"Ruin rules: {t.Name}: furnish '{t.Furnish}' isn't one of {string.Join(", ", Kits)}");
    }

    /// <summary>A room to furnish: its shell (as carved), its type and its seed.</summary>
    public readonly record struct RoomShell(BlockBox Box, NodeType Type, ulong Seed);

    /// <summary>Adds the furnishings of <paramref name="rooms"/> and the debris of <paramref name="ways"/> to
    /// <paramref name="boxes"/>, kept clear of every air box in it.</summary>
    public static void Add(List<BlockBox> boxes, IReadOnlyList<RoomShell> rooms, IReadOnlyList<BlockBox> ways, ulong seed)
    {
        var air = new AirIndex(boxes);
        foreach (var r in rooms)
        {
            var room = new Room(r.Box, air, new Rng(r.Seed ^ 0xF0_A11E5UL), boxes);
            if (room.W < 2 || room.D < 2 || room.H < 3) continue;
            switch (r.Type.Furnish)
            {
                case "hearth": Hearth(room); break;
                case "bedroom": Bedroom(room); break;
                case "store": Store(room); break;
                case "market": Market(room); break;
            }
            Decay(room, r.Type.Furnish == "market" ? 0.6f : 0.3f);
        }
        foreach (var w in ways)
        {
            var room = new Room(w, air, new Rng(SplitMix64Rng.Mix(seed, (ulong)(uint)w.X0 << 32 | (uint)w.Z0) ^ (ulong)(uint)w.Y0), boxes);
            if (room.W < 2 || room.D < 2) continue;
            WayDebris(room);
        }
    }

    // ---- Kits

    /// <summary>A home's main room: an oven with its chimney, a table and stools, a counter, a shelf, a barrel.</summary>
    private static void Hearth(Room r)
    {
        var rng = r.Rng;
        if (r.AgainstWall(1, 1) is { } oven)
        {
            r.Put(oven.X, oven.Z, 0, 1, BlockId.Oven);
            r.Put(oven.X, oven.Z, 1, r.H - 1, BlockId.StoneBrick); // (its chimney, up into the ceiling)
        }
        if (r.AgainstWall(rng.Int(2, 3), 1) is { } counter) r.Put(counter, 0, 1, BlockId.Wood);
        // The table, out from the walls, with stools round it.
        int tw = rng.Int(1, 2), td = 2;
        if (rng.Chance(0.5f)) (tw, td) = (td, tw);
        if (r.InMiddle(tw, td, 1) is { } table)
        {
            foreach (var (x, z) in table.Cells()) r.Put(x, z, 0, 1, rng.Chance(0.2f) ? BlockId.Wood : BlockId.Table); // (a few tops split)
            foreach (var (sx, sz) in r.Around(table))
                if (rng.Chance(0.3f)) r.Put(sx, sz, 0, 1, BlockId.Log);
        }
        if (r.AgainstWall(rng.Int(2, 3), 1, mark: false) is { } shelf && r.H >= 4 && rng.Chance(0.7f))
            r.Put(shelf, 2, 1, BlockId.Wood, mark: false);
        if (r.InCorner() is { } barrel) r.Put(barrel.X, barrel.Z, 0, rng.Int(1, 2), BlockId.Log);
    }

    /// <summary>Beds with headboards, a nightstand, a chest, a wardrobe and a rug.</summary>
    private static void Bedroom(Room r)
    {
        var rng = r.Rng;
        int beds = Math.Max(1, Math.Min(r.W, r.D) >= 6 ? rng.Int(1, 2) : 1);
        for (int k = 0; k < beds; k++)
        {
            int wide = rng.Chance(0.35f) ? 2 : 1;
            if (r.Outward(wide, 3) is not { } bed) break;
            var cloth = rng.Chance(0.15f) ? BlockId.TanCloth : Cloth(rng);
            // The headboard against the wall, then the bed out from it.
            var head = bed.Slice(0, 1);
            r.Put(head, 0, 2, BlockId.Wood);
            var mattress = bed.Slice(1, 2);
            r.Put(mattress, 0, 1, rng.Chance(0.2f) ? BlockId.StainedPlanks : cloth); // (some only a bare frame)
            if (rng.Chance(0.6f) && r.Beside(head, bed.Side) is { } stand) r.Put(stand.X, stand.Z, 0, 1, BlockId.Table);
        }
        if (r.AgainstWall(2, 1) is { } chest) r.Put(chest, 0, 1, BlockId.StainedPlanks);
        if (r.H >= 4 && rng.Chance(0.5f) && r.AgainstWall(2, 1) is { } wardrobe) r.Put(wardrobe, 0, 3, BlockId.Wood);
        // A rug, worn into the floor.
        if (rng.Chance(0.6f) && r.InMiddle(2, 3, 0, mark: false) is { } rug)
        {
            var cloth = Cloth(rng);
            foreach (var (x, z) in rug.Cells()) if (rng.Chance(0.8f)) r.Put(x, z, -1, 1, cloth, mark: false);
        }
    }

    /// <summary>A storeroom: crates stacked along the walls, barrels, sacks.</summary>
    private static void Store(Room r)
    {
        var rng = r.Rng;
        int n = Math.Max(3, r.W * r.D / 6);
        for (int k = 0; k < n; k++)
        {
            if (r.AgainstWall(1, 1) is not { } spot) break;
            float roll = rng.Float();
            if (roll < 0.45f) r.Put(spot.X, spot.Z, 0, rng.Int(1, Math.Min(3, r.H - 1)), rng.Chance(0.5f) ? BlockId.Wood : BlockId.StainedPlanks);
            else if (roll < 0.75f) r.Put(spot.X, spot.Z, 0, rng.Int(1, 2), BlockId.Log);
            else r.Put(spot.X, spot.Z, 0, 1, BlockId.TanCloth);
        }
        // Something knocked over, out in the room.
        if (rng.Chance(0.5f) && r.InMiddle(1, 1, 0) is { } fallen) r.Put(fallen.X, fallen.Z, 0, 1, rng.Chance(0.5f) ? BlockId.Log : BlockId.TanCloth);
    }

    /// <summary>A market hall: rows of stalls (posts, a counter, a cloth awning) with aisles between, most of them
    /// rotting: torn awnings, posts gone, some fallen in altogether, mushrooms growing out of them.</summary>
    private static void Market(Room r)
    {
        var rng = r.Rng;
        const int SW = 4, SD = 3, Aisle = 3;
        if (r.H < 5) return;
        int nx = (r.W - 2 + Aisle) / (SW + Aisle), nz = (r.D - 2 + Aisle) / (SD + Aisle);
        int x0 = (r.W - (nx * (SW + Aisle) - Aisle)) / 2, z0 = (r.D - (nz * (SD + Aisle) - Aisle)) / 2;
        for (int a = 0; a < nx; a++)
        for (int b = 0; b < nz; b++)
        {
            var s = new Rect(x0 + a * (SW + Aisle), z0 + b * (SD + Aisle), SW, SD);
            if (!r.IsFree(s.Grow(1)) || rng.Chance(0.12f)) continue; // (a gap where a stall stood)
            bool front = rng.Chance(0.5f); // counter on the -z side, else the +z side
            int fz = front ? s.Z : s.Z + SD - 1;
            float roll = rng.Float();
            var awning = Cloth(rng);
            if (roll < 0.3f) Stall(r, s, fz, awning, holes: 0.1f, postsLost: 0, counterLost: 0.05f);
            else if (roll < 0.75f) Stall(r, s, fz, awning, holes: 0.45f, postsLost: rng.Int(1, 2), counterLost: 0.3f);
            else
            {
                // Fallen in: the counter in pieces, the awning lying in rags over it, a post or two lying across.
                for (int x = s.X; x < s.X + SW; x++)
                    if (rng.Chance(0.5f)) r.Put(x, fz, 0, 1, BlockId.Wood);
                foreach (var (x, z) in s.Cells())
                    if (r.IsFree(x, z) && rng.Chance(0.35f)) r.Put(x, z, 0, 1, awning);
                if (rng.Chance(0.6f))
                {
                    int z = front ? s.Z + SD - 1 : s.Z;
                    for (int x = s.X; x < s.X + SW - rng.Int(0, 1); x++) if (r.IsFree(x, z)) r.Put(x, z, 0, 1, BlockId.Log);
                }
                r.Mark(s);
            }
            // Mushrooms in the rot round it.
            foreach (var (x, z) in s.Grow(1).Cells())
                if (r.IsFree(x, z) && rng.Chance(0.06f)) r.Put(x, z, 0, 1, Mushroom(rng), mark: false);
            // Goods left behind it.
            if (rng.Chance(0.4f))
            {
                int gz = front ? s.Z + 1 : s.Z + SD - 2;
                int gx = s.X + rng.Int(1, SW - 2);
                if (r.IsFree(gx, gz)) r.Put(gx, gz, 0, 1, rng.Chance(0.5f) ? BlockId.Log : BlockId.TanCloth);
            }
        }
    }

    /// <summary>One stall standing: posts at its corners, a counter along its front, a cloth awning over it.</summary>
    private static void Stall(Room r, Rect s, int fz, BlockId awning, float holes, int postsLost, float counterLost)
    {
        var rng = r.Rng;
        int ph = 3;
        var posts = new List<(int X, int Z)> { (s.X, s.Z), (s.X + s.W - 1, s.Z), (s.X, s.Z + s.D - 1), (s.X + s.W - 1, s.Z + s.D - 1) };
        rng.Shuffle(posts);
        var lost = posts.Take(postsLost).ToHashSet();
        foreach (var p in posts)
        {
            if (lost.Contains(p)) { if (rng.Chance(0.5f)) r.Put(p.X, p.Z, 0, 1, BlockId.Log); continue; } // (a stump)
            r.Put(p.X, p.Z, 0, ph, BlockId.Log);
        }
        for (int x = s.X + 1; x < s.X + s.W - 1; x++)
            if (!rng.Chance(counterLost)) r.Put(x, fz, 0, 1, BlockId.Wood);
        foreach (var (x, z) in s.Cells())
        {
            // Over a lost post the awning sags away first.
            bool overLost = lost.Any(p => Math.Abs(p.X - x) <= 1 && Math.Abs(p.Z - z) <= 1);
            if (!rng.Chance(overLost ? Math.Max(holes, 0.6f) : holes)) r.Put(x, z, ph, 1, awning, mark: false);
            else if (rng.Chance(0.3f) && x > s.X && x < s.X + s.W - 1) r.Put(x, z, 0, 1, awning, mark: false); // (torn down)
        }
        r.Mark(s);
    }

    // ---- Decay

    /// <summary>A room's decay: maybe a wall broken in with its rubble spilled under it, maybe a heap where the
    /// ceiling's come down, stones scattered, beams over a wooden floor (some fallen), rot in that floor.</summary>
    private static void Decay(Room r, float breachChance)
    {
        var rng = r.Rng;
        bool wooden = r.Shell.Floor is BlockId.Wood or BlockId.StainedPlanks;
        if (wooden && r.H >= 4) Beams(r);
        if (rng.Chance(breachChance)) Breach(r);
        if (rng.Chance(0.25f) && r.InMiddle(1, 1, 1, mark: false) is { } heap) Heap(r, heap.X, heap.Z);
        if (wooden)
            for (int k = rng.Int(0, 2); k > 0; k--)
                if (r.InMiddle(rng.Int(1, 3), rng.Int(1, 2), 0, mark: false) is { } rot)
                    foreach (var (x, z) in rot.Cells())
                    {
                        r.Put(x, z, -1, 1, BlockId.Dirt, mark: false);
                        if (r.IsFree(x, z) && rng.Chance(0.3f)) r.Put(x, z, 0, 1, Mushroom(rng), mark: false);
                    }
        Scatter(r, 0.03f);
    }

    /// <summary>Log beams across the room's short side under the ceiling, every few blocks; one now and then fallen,
    /// lying in pieces on the floor.</summary>
    private static void Beams(Room r)
    {
        var rng = r.Rng;
        bool alongX = r.W >= r.D; // beams run across z, spaced along x
        int length = alongX ? r.W : r.D;
        for (int k = 1 + rng.Int(0, 1); k < length - 1; k += 3)
        {
            var beam = alongX ? new Rect(k, 0, 1, r.D) : new Rect(0, k, r.W, 1);
            if (!rng.Chance(0.15f)) { r.Put(beam, r.H - 1, 1, BlockId.Log, mark: false); continue; }
            foreach (var (x, z) in beam.Cells()) if (r.IsFree(x, z) && rng.Chance(0.3f)) r.Put(x, z, 0, 1, BlockId.Log);
        }
    }

    /// <summary>A stretch of wall broken in: columns of it gone from under the ceiling down (some to the floor), opening
    /// on whatever's behind, with the rubble in a spill under it.</summary>
    private static void Breach(Room r)
    {
        var rng = r.Rng;
        int len = rng.Int(2, 5);
        for (int tries = 0; tries < 8; tries++)
        {
            int side = rng.Int(0, 3); // 0 -x, 1 +x, 2 -z, 3 +z
            int along = side < 2 ? r.D : r.W;
            if (along < len + 2) continue;
            int at = rng.Int(1, along - len - 1);
            // The cells just inside the stretch, which the spill covers: all must be clear of doors.
            var inside = Enumerable.Range(at, len).Select(k => side switch { 0 => (0, k), 1 => (r.W - 1, k), 2 => (k, 0), _ => (k, r.D - 1) }).ToList();
            if (inside.Any(c => r.Reserved(c.Item1, c.Item2))) continue;
            for (int k = 0; k < len; k++)
            {
                bool edge = k == 0 || k == len - 1;
                int low = edge ? rng.Int(r.H / 3, r.H - 1) : rng.Int(0, r.H / 2);
                var (x, z) = inside[k];
                r.Hole(side, x, z, low);
                // The spill: a step of rubble under it, chunks of the wall a little way out.
                r.Put(x, z, 0, low <= 1 && !edge && r.H >= 4 ? 2 : 1, BlockId.Gravel);
                var (ox, oz) = side switch { 0 => (x + 1, z), 1 => (x - 1, z), 2 => (x, z + 1), _ => (x, z - 1) };
                if (r.IsFree(ox, oz) && rng.Chance(0.6f)) r.Put(ox, oz, 0, 1, rng.Chance(0.4f) ? r.Shell.Wall : BlockId.Gravel);
                var (px, pz) = side switch { 0 => (x + 2, z), 1 => (x - 2, z), 2 => (x, z + 2), _ => (x, z - 2) };
                if (r.IsFree(px, pz) && rng.Chance(0.5f)) r.Put(px, pz, 0, 1, BlockId.Pebbles, mark: false);
            }
            return;
        }
    }

    /// <summary>A heap of rubble: gravel with stones round it.</summary>
    private static void Heap(Room r, int x, int z)
    {
        r.Put(x, z, 0, 1, BlockId.Gravel);
        foreach (var (ax, az) in new[] { (x + 1, z), (x - 1, z), (x, z + 1), (x, z - 1) })
            if (r.IsFree(ax, az)) r.Put(ax, az, 0, 1, r.Rng.Chance(0.4f) ? BlockId.Gravel : BlockId.Pebbles, mark: false);
    }

    /// <summary>Loose stones (and a little moss) over a share of the open floor.</summary>
    private static void Scatter(Room r, float share)
    {
        var rng = r.Rng;
        int n = (int)(r.W * r.D * share + rng.Float());
        for (int k = 0; k < n; k++)
        {
            int x = rng.Int(0, r.W - 1), z = rng.Int(0, r.D - 1);
            if (r.IsFree(x, z)) r.Put(x, z, 0, 1, rng.Chance(0.3f) ? BlockId.MossyPebbles : BlockId.Pebbles, mark: false);
        }
    }

    /// <summary>A way's debris: loose stones, now and then a heap at its side.</summary>
    private static void WayDebris(Room r)
    {
        var rng = r.Rng;
        Scatter(r, 0.015f);
        int heaps = (int)(r.W * r.D / 400f + rng.Float());
        for (int k = 0; k < heaps; k++)
            if (r.AgainstWall(1, 1, mark: false) is { } h) Heap(r, h.X, h.Z);
    }

    private static BlockId Cloth(Rng rng) => rng.Int(0, 3) switch { 0 => BlockId.RedCloth, 1 => BlockId.BlueCloth, 2 => BlockId.GreenCloth, _ => BlockId.TanCloth };
    private static BlockId Mushroom(Rng rng) => rng.Chance(0.6f) ? BlockId.BrownMushroom : BlockId.TanMushroom;

    // ---- Placing

    /// <summary>A rectangle of a room's floor, in its own cells (0..W-1 by 0..D-1).</summary>
    private readonly record struct Rect(int X, int Z, int W, int D)
    {
        public Rect Grow(int k) => new(X - k, Z - k, W + 2 * k, D + 2 * k);
        public IEnumerable<(int X, int Z)> Cells()
        {
            for (int z = Z; z < Z + D; z++) for (int x = X; x < X + W; x++) yield return (x, z);
        }
        /// <summary>The part from <paramref name="from"/> on, <paramref name="count"/> long, along its long side, from the
        /// wall it was put against (see <see cref="Room.Outward"/>: its first row is the one against the wall).</summary>
        public Rect Slice(int from, int count) => Side switch
        {
            0 => new(X + from, Z, count, D),
            1 => new(X + W - from - count, Z, count, D),
            2 => new(X, Z + from, W, count),
            _ => new(X, Z + D - from - count, W, count),
        };
        /// <summary>The wall it's against: 0 -x, 1 +x, 2 -z, 3 +z.</summary>
        public int Side { get; init; }
    }

    /// <summary>One room's floor (or a way's) as a grid of the blocks inside its shell: what's taken, and what's kept
    /// clear in front of its doors.</summary>
    private sealed class Room
    {
        public readonly BlockBox Shell;
        public readonly Rng Rng;
        /// <summary>Inside: blocks across, deep, and tall (floor to ceiling, both left out).</summary>
        public readonly int W, D, H;
        private readonly int _x0, _y, _z0;
        private readonly bool[] _taken, _reserved;
        private readonly List<BlockBox> _out;

        public Room(BlockBox shell, AirIndex air, Rng rng, List<BlockBox> output)
        {
            Shell = shell; Rng = rng; _out = output;
            _x0 = shell.X0 + 1; _z0 = shell.Z0 + 1; _y = shell.Y0 + 1;
            W = shell.X1 - shell.X0 - 2; D = shell.Z1 - shell.Z0 - 2; H = shell.Y1 - shell.Y0 - 2;
            if (W <= 0 || D <= 0) { _taken = _reserved = []; return; }
            _taken = new bool[W * D];
            _reserved = new bool[W * D];
            // Round anything open at its floor (doors, shafts, towers): a block either side, and for a door through a
            // wall two blocks out into the room.
            foreach (var a in air.Near(shell))
            {
                if (a.Y1 <= _y || a.Y0 > _y) continue;
                int gx = a.X0 <= shell.X0 || a.X1 >= shell.X1 ? 2 : 1, gz = a.Z0 <= shell.Z0 || a.Z1 >= shell.Z1 ? 2 : 1;
                for (int z = Math.Max(0, a.Z0 - gz - _z0); z < Math.Min(D, a.Z1 + gz - _z0); z++)
                for (int x = Math.Max(0, a.X0 - gx - _x0); x < Math.Min(W, a.X1 + gx - _x0); x++)
                    _taken[x + W * z] = _reserved[x + W * z] = true;
            }
        }

        private bool In(int x, int z) => x >= 0 && z >= 0 && x < W && z < D;
        public bool Reserved(int x, int z) => !In(x, z) || _reserved[x + W * z];
        public bool IsFree(int x, int z) => In(x, z) && !_taken[x + W * z];
        public bool IsFree(Rect r)
        {
            foreach (var (x, z) in r.Cells()) if (!IsFree(x, z)) return false;
            return true;
        }
        public void Mark(Rect r) { foreach (var (x, z) in r.Cells()) if (In(x, z)) _taken[x + W * z] = true; }

        /// <summary>Blocks of <paramref name="block"/> on cell (x, z), from <paramref name="dy"/> over the floor
        /// (-1: the floor itself) up <paramref name="h"/>.</summary>
        public void Put(int x, int z, int dy, int h, BlockId block, bool mark = true)
        {
            if (!In(x, z) || h <= 0) return;
            h = Math.Min(h, H + 1 - dy); // (up into the ceiling at most)
            if (h <= 0) return;
            int bx = _x0 + x, bz = _z0 + z, by = _y + dy;
            _out.Add(new BlockBox(bx, by, bz, bx + 1, by + h, bz + 1, BoxOp.Fill, block));
            if (mark && dy >= 0) _taken[x + W * z] = true;
        }

        public void Put(Rect r, int dy, int h, BlockId block, bool mark = true)
        {
            int x0 = Math.Max(0, r.X), z0 = Math.Max(0, r.Z), x1 = Math.Min(W, r.X + r.W), z1 = Math.Min(D, r.Z + r.D);
            h = Math.Min(h, H + 1 - dy);
            if (x1 <= x0 || z1 <= z0 || h <= 0) return;
            _out.Add(new BlockBox(_x0 + x0, _y + dy, _z0 + z0, _x0 + x1, _y + dy + h, _z0 + z1, BoxOp.Fill, block));
            if (mark && dy >= 0) Mark(new Rect(x0, z0, x1 - x0, z1 - z0));
        }

        /// <summary>The wall beside cell (x, z) on <paramref name="side"/> gone from <paramref name="low"/> over the floor
        /// up to the ceiling.</summary>
        public void Hole(int side, int x, int z, int low)
        {
            int wx = side switch { 0 => _x0 - 1, 1 => _x0 + W, _ => _x0 + x };
            int wz = side switch { 2 => _z0 - 1, 3 => _z0 + D, _ => _z0 + z };
            _out.Add(new BlockBox(wx, _y + low, wz, wx + 1, _y + H, wz + 1, BoxOp.Air));
        }

        /// <summary>A free rectangle w long (along the wall) by d out from it, against a wall picked at random; marked
        /// taken unless <paramref name="mark"/> is false.</summary>
        public Rect? AgainstWall(int w, int d, bool mark = true)
        {
            for (int tries = 0; tries < 12; tries++)
            {
                int side = Rng.Int(0, 3);
                int along = side < 2 ? D : W, across = side < 2 ? W : D;
                if (along < w || across < d) continue;
                int at = Rng.Int(0, along - w);
                var r = side switch
                {
                    0 => new Rect(0, at, d, w) { Side = 0 },
                    1 => new Rect(W - d, at, d, w) { Side = 1 },
                    2 => new Rect(at, 0, w, d) { Side = 2 },
                    _ => new Rect(at, D - d, w, d) { Side = 3 },
                };
                if (!IsFree(r)) continue;
                if (mark) Mark(r);
                return r;
            }
            return null;
        }

        /// <summary>A free rectangle w wide running <paramref name="length"/> out from a wall (for a bed); its
        /// <see cref="Rect.Slice"/> counts from the wall.</summary>
        public Rect? Outward(int w, int length)
        {
            for (int tries = 0; tries < 12; tries++)
            {
                int side = Rng.Int(0, 3);
                int along = side < 2 ? D : W, across = side < 2 ? W : D;
                if (along < w || across < length + 1) continue; // (room to walk past its foot)
                int at = Rng.Int(0, along - w);
                var r = side switch
                {
                    0 => new Rect(0, at, length, w) { Side = 0 },
                    1 => new Rect(W - length, at, length, w) { Side = 1 },
                    2 => new Rect(at, 0, w, length) { Side = 2 },
                    _ => new Rect(at, D - length, w, length) { Side = 3 },
                };
                if (!IsFree(r)) continue;
                Mark(r);
                return r;
            }
            return null;
        }

        /// <summary>A free cell beside rectangle r, along the wall (<paramref name="side"/>) it's against.</summary>
        public (int X, int Z)? Beside(Rect r, int side)
        {
            var spots = side < 2 ? new[] { (r.X, r.Z - 1), (r.X, r.Z + r.D) } : new[] { (r.X - 1, r.Z), (r.X + r.W, r.Z) };
            foreach (var (x, z) in spots) if (IsFree(x, z)) return (x, z);
            return null;
        }

        /// <summary>A free rectangle w by d with <paramref name="margin"/> free cells all round it, off the walls.</summary>
        public Rect? InMiddle(int w, int d, int margin, bool mark = true)
        {
            if (W < w + 2 * margin || D < d + 2 * margin) return null;
            for (int tries = 0; tries < 12; tries++)
            {
                var r = new Rect(Rng.Int(margin, W - w - margin), Rng.Int(margin, D - d - margin), w, d);
                if (!IsFree(r.Grow(margin))) continue;
                if (mark) Mark(r);
                return r;
            }
            return null;
        }

        /// <summary>A free corner cell.</summary>
        public (int X, int Z)? InCorner()
        {
            var corners = new List<(int, int)> { (0, 0), (W - 1, 0), (0, D - 1), (W - 1, D - 1) };
            Rng.Shuffle(corners);
            foreach (var (x, z) in corners)
                if (IsFree(x, z)) { _taken[x + W * z] = true; return (x, z); }
            return null;
        }

        /// <summary>The free cells next to rectangle r's sides (not its corners).</summary>
        public IEnumerable<(int X, int Z)> Around(Rect r)
        {
            var list = new List<(int, int)>();
            for (int x = r.X; x < r.X + r.W; x++) { list.Add((x, r.Z - 1)); list.Add((x, r.Z + r.D)); }
            for (int z = r.Z; z < r.Z + r.D; z++) { list.Add((r.X - 1, z)); list.Add((r.X + r.W, z)); }
            return list.Where(c => IsFree(c.Item1, c.Item2)).ToList();
        }
    }

    /// <summary>Air boxes by the 32-block columns they touch, to find those near a room.</summary>
    private sealed class AirIndex
    {
        private readonly Dictionary<(int, int), List<BlockBox>> _bins = new();

        public AirIndex(List<BlockBox> boxes)
        {
            foreach (var b in boxes)
            {
                if (b.Op != BoxOp.Air) continue;
                for (int z = (b.Z0 - 2) >> 5; z <= (b.Z1 + 1) >> 5; z++)
                for (int x = (b.X0 - 2) >> 5; x <= (b.X1 + 1) >> 5; x++)
                {
                    if (!_bins.TryGetValue((x, z), out var l)) _bins[(x, z)] = l = [];
                    l.Add(b);
                }
            }
        }

        /// <summary>Air boxes touching box b grown by a block.</summary>
        public IEnumerable<BlockBox> Near(BlockBox b)
        {
            var seen = new HashSet<BlockBox>();
            for (int z = (b.Z0 - 1) >> 5; z <= b.Z1 >> 5; z++)
            for (int x = (b.X0 - 1) >> 5; x <= b.X1 >> 5; x++)
            {
                if (!_bins.TryGetValue((x, z), out var l)) continue;
                foreach (var a in l)
                    if (a.X0 <= b.X1 && a.X1 >= b.X0 && a.Z0 <= b.Z1 && a.Z1 >= b.Z0 && a.Y0 < b.Y1 && a.Y1 > b.Y0 && seen.Add(a)) yield return a;
            }
        }
    }
}
