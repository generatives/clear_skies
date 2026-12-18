using ClearSkies.Game.Ruins.Grammar;

namespace ClearSkies.Game.Ruins.Layout;

/// <summary>
/// For a fixed-size node made of rooms (a house of a few rooms, say): cuts its box into slices across its long side,
/// one room per fixed-size child in order, each slice at least as thick as its room's least size and its share of the
/// rest of the length by its room's middle floor area (rooms that don't fit at their least are taken out of the tree, last
/// first: a small house has fewer rooms). Rooms side
/// by side get a door near the middle of their shared wall, and each of the node's ports a door into the room it's in.
/// If a port can't take a door (it's above the floor, or from above or below), or the node has flexible children, it's
/// laid out as <see cref="GrowStyle"/> would instead.
/// </summary>
public sealed class SplitStyle : ILayoutStyle
{
    private static readonly GrowStyle Fallback = new();

    public float Spread => 1f;
    public int BaseCells => 0;

    public void Place(TreeLayout t, LayoutNode n, Rng rng)
    {
        var sp = t.Space;
        var rooms = StyleParts.Boxed(n);
        if (n.Box is not { } b || rooms.Count == 0 || rooms.Count < n.Node.Children.Count
            || n.Ports.Any(p => p.Outside < 0 || Math.Abs(p.Cell - p.Outside) == sp.N || sp.LayerOf(p.Cell) != b.Bottom))
        {
            Fallback.Place(t, n, rng);
            return;
        }

        bool alongI = b.Width >= b.Depth;
        int length = alongI ? b.Width : b.Depth;
        var least = rooms.Select(r => Math.Max(1, (Math.Min(r.Type.Size!.W.Min, r.Type.Size.D.Min) + RuinSpace.Cell - 1) / RuinSpace.Cell)).ToList();
        // Rooms that don't fit at their least are taken out of the house (a small house has fewer rooms), last first.
        while (rooms.Count > 1 && least.Sum() > length)
        {
            n.Node.Children.Remove(rooms[^1]);
            rooms.RemoveAt(rooms.Count - 1);
            least.RemoveAt(least.Count - 1);
        }
        if (least.Sum() > length) least[0] = length;
        var cuts = Shares(rooms.Select(r => (double)r.Type.Size!.MidArea).ToList(), least, length);

        var placed = new List<LayoutNode>();
        int at = 0;
        for (int k = 0; k < rooms.Count; k++)
        {
            var (_, _, layers, h) = TreeLayout.PickSize(rooms[k].Type, rng);
            layers = Math.Min(layers, b.Layers);
            h = Math.Min(h, layers * RuinSpace.Pitch);
            var slice = alongI
                ? new CellBox(b.I0 + at, b.J0, b.I0 + at + cuts[k], b.J1, b.Bottom, layers, h)
                : new CellBox(b.I0, b.J0 + at, b.I1, b.J0 + at + cuts[k], b.Bottom, layers, h);
            at += cuts[k];
            placed.Add(t.PlaceBox(n, rooms[k], slice));
        }

        // A door between each slice and the next, at the middle of their shared wall.
        for (int k = 1; k < placed.Count; k++)
        {
            var s = placed[k].Box!.Value;
            int a = alongI ? sp.Index(b.Bottom, s.I0 - 1, (b.J0 + b.J1 - 1) / 2) : sp.Index(b.Bottom, (b.I0 + b.I1 - 1) / 2, s.J0 - 1);
            int c = alongI ? a + 1 : a + sp.Nx;
            t.Join(n, a, c);
        }
        // A door from each port into its room.
        foreach (var p in n.Ports)
            if (sp.Owner[p.Cell] >= 0 && t.Nodes[sp.Owner[p.Cell]].Parent == n) n.Doors.Add((p.Cell, p.Outside));
    }

    /// <summary>Splits <paramref name="length"/> cells into whole shares, each at least its <paramref name="least"/>
    /// (which must add up to no more than the length) and the rest in proportion to the weights.</summary>
    private static int[] Shares(List<double> weights, List<int> least, int length)
    {
        int k = weights.Count;
        var cuts = new int[k];
        double total = weights.Sum();
        int spare = length - least.Sum();
        var exact = weights.Select(w => total > 0 ? spare * w / total : spare / (double)k).ToArray();
        for (int i = 0; i < k; i++) cuts[i] = least[i] + (int)exact[i];
        // (what rounding left over, to the biggest remainders)
        foreach (int i in Enumerable.Range(0, k).OrderByDescending(i => exact[i] - Math.Floor(exact[i])).ThenBy(i => i).Take(length - cuts.Sum()))
            cuts[i]++;
        return cuts;
    }
}
