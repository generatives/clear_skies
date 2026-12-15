namespace ClearSkies.Game.Ruins.Layout;

/// <summary>What a cell of a ruin's space is used for.</summary>
public enum CellUse : byte
{
    /// <summary>Not used yet: rock its owner may still lay out.</summary>
    Free,
    /// <summary>A side hall, <see cref="RuinSpace.HallHeight"/> blocks tall.</summary>
    Hall,
    /// <summary>A main way, the whole layer tall.</summary>
    Avenue,
    /// <summary>Part of a room (a box with brick walls).</summary>
    Box,
}

/// <summary>A doorway in a node's wall: cell <see cref="Cell"/> inside the node opens to <see cref="Outside"/> (the cell
/// beside, above or below it, outside the node), or to the surface when Outside is -1 (an entrance).</summary>
public readonly record struct Port(int Cell, int Outside);

/// <summary>
/// The rock one ruin is laid out in, as cells <see cref="RuinSite.Cell"/> blocks across and one layer
/// (<see cref="RuinSite.FloorPitch"/> blocks) tall; layer 0 is the top, at <see cref="TopY"/>. Every cell has an owner
/// (the most specific node it belongs to so far, or -1 if it isn't in the ruin) and a use. One array for the whole
/// ruin, so a node's volume is just the cells it owns, and handing cells to a child is overwriting their owner.
/// </summary>
public sealed class RuinSpace
{
    public const int Cell = RuinSite.Cell, Pitch = RuinSite.FloorPitch;
    /// <summary>A side hall's height, slabs included.</summary>
    public const int HallHeight = 7;

    public readonly int X0, Z0, Nx, Nz, Layers, TopY;
    /// <summary>Cells in one layer.</summary>
    public readonly int N;
    /// <summary>Per column: the top of the ground (short.MinValue for none), for entrance towers.</summary>
    public readonly short[] Surface;
    public readonly int[] Owner;
    public readonly CellUse[] Use;
    /// <summary>Upper cells of shafts: a hole from the corridor at that cell down to the corridor under it.</summary>
    public readonly HashSet<int> Shafts = [];
    /// <summary>Cells where a tower rises from the corridor there to the surface.</summary>
    public readonly List<int> Entrances = [];

    /// <param name="inside">Which cells (index layer N + i + Nx j) the ruin may use.</param>
    public RuinSpace(int x0, int z0, int nx, int nz, int layers, int topY, short[] surface, Func<int, bool> inside)
    {
        X0 = x0; Z0 = z0; Nx = nx; Nz = nz; Layers = layers; TopY = topY; N = nx * nz;
        Surface = surface;
        Owner = new int[N * layers];
        Use = new CellUse[N * layers];
        for (int c = 0; c < Owner.Length; c++) Owner[c] = inside(c) ? 0 : -1;
    }

    /// <summary>The space of a site: every cell whose rock is solid with ground over it (see <see cref="RuinSite.Covered"/>).</summary>
    public static RuinSpace Of(RuinSite site) =>
        new(site.X0, site.Z0, site.Nx, site.Nz, site.Floors, site.TopY, site.Surface, c =>
        {
            int n = site.Nx * site.Nz, f = c / n, k = c % n;
            return site.Covered(f, k % site.Nx, k / site.Nx);
        });

    public int Index(int layer, int i, int j) => layer * N + i + Nx * j;
    public int LayerOf(int c) => c / N;
    public int IOf(int c) => c % N % Nx;
    public int JOf(int c) => c % N / Nx;
    public int FloorY(int layer) => TopY - layer * Pitch;

    /// <summary>The cell one step from <paramref name="c"/> (d: 0 +i, 1 -i, 2 +j, 3 -j, 4 down a layer, 5 up), or -1 off
    /// the grid.</summary>
    public int Step(int c, int d)
    {
        int k = c % N, i = k % Nx, j = k / Nx, f = c / N;
        return d switch
        {
            0 => i + 1 < Nx ? c + 1 : -1,
            1 => i > 0 ? c - 1 : -1,
            2 => j + 1 < Nz ? c + Nx : -1,
            3 => j > 0 ? c - Nx : -1,
            4 => f + 1 < Layers ? c + N : -1,
            _ => f > 0 ? c - N : -1,
        };
    }

    public static bool IsWay(CellUse u) => u is CellUse.Hall or CellUse.Avenue;

    /// <summary>A shaft between vertically neighbouring cells a and b.</summary>
    public void AddShaft(int a, int b) => Shafts.Add(Math.Min(a, b));
}
