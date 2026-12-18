using ClearSkies.Engine.Voxels;

namespace ClearSkies.Game.Ruins;

public enum BoxOp : byte
{
    /// <summary>A shell (walls and ceiling of <see cref="BlockBox.Wall"/>, floor of <see cref="BlockBox.Floor"/>), air inside.</summary>
    Room,
    /// <summary>Air: doors, shafts and broken walls.</summary>
    Air,
    /// <summary>Solid <see cref="BlockBox.Wall"/>, set after all the air: furniture, stalls, rubble.</summary>
    Fill,
}

/// <summary>A box of blocks, X0..X1-1 and so on. <see cref="Wall"/> is a room's walls and ceiling, or what a fill is made
/// of; <see cref="Floor"/> is a room's floor.</summary>
public readonly record struct BlockBox(int X0, int Y0, int Z0, int X1, int Y1, int Z1, BoxOp Op,
    BlockId Wall = BlockId.StoneBrick, BlockId Floor = BlockId.StoneBrick);

/// <summary>
/// A laid-out ruin as boxes of blocks, indexed by the chunks they touch, so carving a chunk only looks at its own boxes. A chunk
/// is carved in three passes: first every box's shell (walls, floors, ceilings), then every box's air, so doors and
/// shafts cut through the walls of whatever they cross, then the fills (furniture and rubble) in what's left.
/// </summary>
public sealed class RuinCarving
{
    private const int S = ChunkData.Size;
    /// <summary>Doors: blocks wide and tall.</summary>
    public const int DoorWidth = 2, DoorHeight = 3;
    /// <summary>How high the entrance's tower stands over the ground.</summary>
    public const int TowerHeight = 6;

    /// <summary>The site it was laid out on.</summary>
    public readonly RuinSite Site;
    public readonly BlockBox[] Boxes;
    /// <summary>The entrances' towers (their brick outsides): what of the ruin shows from afar.</summary>
    public readonly List<BlockBox> Towers = [];
    public readonly Dictionary<long, int[]> ByChunk;

    public static long Key(int cx, int cy, int cz) => ((long)(cx & 0x1FFFFF) << 42) | ((long)(cy & 0x1FFFFF) << 21) | (uint)(cz & 0x1FFFFF);
    public static (int X, int Y, int Z) Unkey(long k)
    {
        static int Signed(long v) => (int)(v << 43 >> 43);
        return (Signed(k >> 42), Signed(k >> 21), Signed(k));
    }

    /// <summary>Bytes the boxes and index take, roughly.</summary>
    public long MemoryBytes => Boxes.Length * 32L + ByChunk.Sum(kv => 48L + kv.Value.Length * 4L);

    /// <summary>The layout's boxes (see Layout.GrammarRuin.ToBoxes), with the towers among them.</summary>
    public RuinCarving(RuinSite site, BlockBox[] boxes, IEnumerable<BlockBox> towers)
    {
        Site = site;
        Boxes = boxes;
        Towers.AddRange(towers);
        ByChunk = Index(Boxes);
    }

    private static Dictionary<long, int[]> Index(BlockBox[] boxes)
    {
        var index = new Dictionary<long, List<int>>();
        for (int b = 0; b < boxes.Length; b++)
        {
            var box = boxes[b];
            for (int cz = FloorDiv(box.Z0); cz <= FloorDiv(box.Z1 - 1); cz++)
            for (int cy = FloorDiv(box.Y0); cy <= FloorDiv(box.Y1 - 1); cy++)
            for (int cx = FloorDiv(box.X0); cx <= FloorDiv(box.X1 - 1); cx++)
            {
                long k = Key(cx, cy, cz);
                if (!index.TryGetValue(k, out var list)) index[k] = list = [];
                list.Add(b);
            }
        }
        return index.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
    }

    private static int FloorDiv(int v) => v >> 5;

    /// <summary>Carves chunk (cx, cy, cz)'s boxes into its blocks (indexed as <see cref="ChunkData.Index"/>); returns how
    /// many boxes it carved.</summary>
    public int Carve(int cx, int cy, int cz, Span<BlockId> blocks)
    {
        if (!ByChunk.TryGetValue(Key(cx, cy, cz), out var mine)) return 0;
        int ox = cx * S, oy = cy * S, oz = cz * S;
        for (int pass = 0; pass < 3; pass++)
        foreach (int b in mine)
        {
            var box = Boxes[b];
            if (box.Op == BoxOp.Room ? pass == 2 : pass != (int)box.Op) continue; // (a room's shell in pass 0, its air in pass 1)
            int x0 = Math.Max(box.X0, ox), x1 = Math.Min(box.X1, ox + S);
            int y0 = Math.Max(box.Y0, oy), y1 = Math.Min(box.Y1, oy + S);
            int z0 = Math.Max(box.Z0, oz), z1 = Math.Min(box.Z1, oz + S);
            if (box.Op == BoxOp.Fill)
            {
                for (int z = z0; z < z1; z++)
                for (int y = y0; y < y1; y++) blocks.Slice((y - oy) * S + (z - oz) * S * S - ox + x0, x1 - x0).Fill(box.Wall);
                continue;
            }
            for (int z = z0; z < z1; z++)
            for (int y = y0; y < y1; y++)
            {
                bool slab = y == box.Y0 || y == box.Y1 - 1;
                bool shellZ = z == box.Z0 || z == box.Z1 - 1;
                int row = (y - oy) * S + (z - oz) * S * S - ox;
                if (pass == 1)
                {
                    // Air: everything inside a room's shell or between a hall's slabs, all of an air box.
                    if (box.Op == BoxOp.Air) { blocks.Slice(row + x0, x1 - x0).Fill(BlockId.Air); continue; }
                    if (slab || (box.Op == BoxOp.Room && shellZ)) continue;
                    int a = box.Op == BoxOp.Room ? Math.Max(x0, box.X0 + 1) : x0, e = box.Op == BoxOp.Room ? Math.Min(x1, box.X1 - 1) : x1;
                    if (e > a) blocks.Slice(row + a, e - a).Fill(BlockId.Air);
                }
                else if (slab || shellZ)
                    blocks.Slice(row + x0, x1 - x0).Fill(y == box.Y0 ? box.Floor : box.Wall);
                else
                {
                    if (x0 == box.X0) blocks[row + x0] = box.Wall;
                    if (x1 == box.X1) blocks[row + x1 - 1] = box.Wall;
                }
            }
        }
        return mine.Length;
    }
}
