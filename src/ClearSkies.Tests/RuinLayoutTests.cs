using ClearSkies.Game.Ruins;
using ClearSkies.Game.Ruins.Grammar;
using ClearSkies.Game.Ruins.Layout;
using Xunit;

namespace ClearSkies.Tests;

/// <summary>The grammar ruin's layout (see TreeLayout) on a plain block of rock, no terrain needed.</summary>
public class RuinLayoutTests
{
    private const int Nx = 120, Nz = 120, Layers = 10, TopY = 0;

    /// <summary>A block of rock Nx x Nz cells and Layers deep, ground 40 blocks over its top, with an entrance in the middle
    /// of the top layer; the ruin's cells are all of it but a rim.</summary>
    private static TreeLayout Lay(ulong seed, RuinGrammar? grammar = null)
    {
        grammar ??= RuinGrammar.LoadDefault();
        var surface = Enumerable.Repeat((short)(TopY + RuinSpace.Pitch + 40), Nx * Nz).ToArray();
        var space = new RuinSpace(0, 0, Nx, Nz, Layers, TopY, surface, c =>
        {
            int k = c % (Nx * Nz), i = k % Nx, j = k / Nx;
            return i >= 2 && j >= 2 && i < Nx - 2 && j < Nz - 2;
        });
        var root = grammar.Expand(seed, 2_000);
        return TreeLayout.Run(space, root, [space.Index(0, Nx / 2, Nz / 2)]);
    }

    [Theory]
    [InlineData(1337UL)]
    [InlineData(1UL)]
    [InlineData(2UL)]
    [InlineData(3UL)]
    [InlineData(42UL)]
    public void EveryRoomCanBeWalkedToFromTheEntrance(ulong seed)
    {
        var t = Lay(seed);
        var reach = GrammarRuin.Reachable(t);
        Assert.True(t.Unplaced.Count == 0, string.Join("; ", t.Root.Children.Select(d => $"{d.Node.Type.Name} {d.Children.Count(c => c.IsRoom)} placed {d.Cells.Count} cells")) + $"; {t.Unplaced.Count} unplaced"); // all placed
        Assert.Equal(t.Root.Node.All().Count(n => n.IsRoom), reach.Rooms);
        Assert.Equal(reach.Rooms, reach.RoomsReached);
        Assert.Equal(reach.WayCells, reach.WaysReached);
        Assert.Equal(0, t.FailedJoins);
    }

    [Fact]
    public void EachDistrictPlacesTheRoomsItsPeopleNeed()
    {
        var t = Lay(1337);
        var districts = t.Root.Children;
        Assert.Contains(districts, d => d.Node.Type.Name == "Bazaar");
        Assert.Contains(districts, d => d.Node.Type.Name == "Residential");
        Assert.Empty(t.Unplaced);
        foreach (var d in districts)
            Assert.Equal(d.Node.Children.Count, d.Children.Count(c => c.IsRoom));
        Assert.Equal(2_000 / 6, t.Nodes.Count(n => n.IsRoom && n.Node.Type.Name == "Room"));
        // The way in is in the first district the rules name.
        Assert.Equal("Residential", t.NodeOf(t.Space.Entrances[0]).Node.Type.Name);
    }

    [Fact]
    public void RoomsAreInTheirSizeRangeInsideTheirDistrictAndDontOverlap()
    {
        var t = Lay(99);
        var sp = t.Space;
        foreach (var room in t.Nodes.Where(n => n.IsRoom))
        {
            var b = room.Box!.Value;
            var size = room.Node.Type.Size!;
            // (either way round; cells round sizes down to whole cells)
            bool Fits(int w, int d) => w >= size.W.Min - 3 && w <= size.W.Max && d >= size.D.Min - 3 && d <= size.D.Max;
            int bw = b.Width * RuinSpace.Cell, bd = b.Depth * RuinSpace.Cell;
            Assert.True(Fits(bw, bd) || Fits(bd, bw), $"{room.Node.Type.Name} {bw} x {bd}");
            Assert.True(b.Height >= size.H.Min && b.Height <= size.H.Max, $"{room.Node.Type.Name} height {b.Height}");
            for (int f = b.Top; f <= b.Bottom; f++)
            for (int j = b.J0; j < b.J1; j++)
            for (int i = b.I0; i < b.I1; i++)
            {
                int c = sp.Index(f, i, j);
                Assert.Equal(room.Id, sp.Owner[c]);
                Assert.Equal(CellUse.Box, sp.Use[c]);
            }
        }
    }

    [Fact]
    public void TheSameSeedGivesTheSameBlocks()
    {
        var a = GrammarRuin.ToBoxes(Lay(5)).Boxes;
        var b = GrammarRuin.ToBoxes(Lay(5)).Boxes;
        Assert.Equal(a, b);
        Assert.NotEqual(a, GrammarRuin.ToBoxes(Lay(6)).Boxes);
    }

    [Fact]
    public void DistrictsMeetOnlyAtTheirPorts()
    {
        // A way of one district never runs along another's cells except where the town put a port between them, so
        // districts open into each other only there.
        var t = Lay(1337);
        var sp = t.Space;
        var ports = t.Root.Children.SelectMany(d => d.Ports).Select(p => p.Cell).ToHashSet();
        for (int c = 0; c < sp.Owner.Length; c++)
        {
            if (sp.Owner[c] < 0 || !RuinSpace.IsWay(sp.Use[c]) || ports.Contains(c)) continue;
            var district = District(t, c);
            for (int d = 0; d < 4; d++)
            {
                int e = sp.Step(c, d);
                if (e < 0 || sp.Owner[e] < 0 || !RuinSpace.IsWay(sp.Use[e])) continue;
                Assert.True(District(t, e) == district || ports.Contains(e), $"ways of two districts meet at {c} and {e}");
            }
        }
    }

    [Theory]
    [InlineData(3UL)]
    [InlineData(8UL)]
    public void ASplitHouseIsCutIntoItsRoomsWithDoorsBetween(ulong seed)
    {
        // (the test grammar's houses are 10 x 10 blocks of two rooms, laid out by the split style)
        var t = Lay(seed, RuinGrammar.Load(RuinGrammarTests.Small));
        var houses = t.Nodes.Where(n => n.Node.Type.Name == "House" && !n.Dropped).ToList();
        Assert.NotEmpty(houses);
        foreach (var h in houses)
        {
            var b = h.Box!.Value;
            Assert.Equal(2, h.Children.Count(c => c.IsRoom));
            Assert.All(h.Children, r =>
            {
                var rb = r.Box!.Value;
                Assert.True(rb.I0 >= b.I0 && rb.I1 <= b.I1 && rb.J0 >= b.J0 && rb.J1 <= b.J1 && rb.Bottom == b.Bottom, $"{r} outside {h}");
            });
        }
        var reach = GrammarRuin.Reachable(t);
        Assert.Equal(reach.Rooms, reach.RoomsReached);
        // (grow packs a ward's 3 x 3 cell houses round its ways and may find no spot for a few)
        Assert.True(t.Unplaced.Count <= houses.Count / 50, $"{t.Unplaced.Count} of {houses.Count + t.Unplaced.Count} left out");
    }

    [Fact]
    public void AStyleNameThatIsntOneSaysSo()
    {
        var grammar = RuinGrammar.Load("root: S\ntypes: { S: { style: swirl, budget: { a: 1 } }, R: { size: { w: [4, 4], d: [4, 4], h: [4, 4] }, cost: { a: 1 } } }\nrules: [ { type: S, children: [ { type: R } ] } ]");
        var e = Assert.Throws<FormatException>(() => TreeLayout.CheckStyles(grammar));
        Assert.Contains("no layout style 'swirl'", e.Message);
        TreeLayout.CheckStyles(RuinGrammar.LoadDefault());
    }

    private static LayoutNode? District(TreeLayout t, int c)
    {
        var n = t.NodeOf(c);
        while (n.Parent != null && n.Parent != t.Root) n = n.Parent;
        return n.Parent == null ? null : n;
    }
}
