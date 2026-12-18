using System.Diagnostics;
using ClearSkies.Game.Ruins.Grammar;

namespace ClearSkies.Game.Ruins.Layout;

/// <summary>How a layout style places a node's children in its cells (see the design doc's style contract).</summary>
public interface ILayoutStyle
{
    /// <summary>Gives each of the node's flexible children cells, places its fixed-size children as boxes (as many as
    /// fit), and carves the node's own ways. Ports on the node's wall it can't use itself it hands on to
    /// the child that owns their cell. Whatever it leaves unconnected, <see cref="TreeLayout"/> joins up after it.</summary>
    void Place(TreeLayout layout, LayoutNode node, Rng rng);

    /// <summary>Cells it takes per cell of the boxes it places: room for its ways and the gaps between boxes.</summary>
    float Spread { get; }

    /// <summary>Cells it takes on top of that, however few boxes it places: its ways' least extent.</summary>
    int BaseCells { get; }
}

/// <summary>
/// Lays a settlement's tree out in a ruin's space, top down: each node's style places its children in the node's
/// cells, then every part of the node is joined up (by doors where they touch, else by passages through its free
/// cells), then each child is laid out in turn. Fixed-size children its style found no room for are taken out of the
/// tree (<see cref="Unplaced"/>).
/// </summary>
public sealed class TreeLayout
{
    public const int Cell = RuinSpace.Cell, Pitch = RuinSpace.Pitch;
    /// <summary>How deep under the ground a district's own entrance may start (blocks from its ceiling to the surface).</summary>
    public const int EntranceDepth = 32;

    public static readonly IReadOnlyDictionary<string, ILayoutStyle> Styles = new Dictionary<string, ILayoutStyle>
    {
        ["grow"] = new GrowStyle(),
        ["arterial"] = new ArterialStyle(),
        ["split"] = new SplitStyle(),
    };

    public RuinSpace Space { get; }
    public List<LayoutNode> Nodes { get; } = [];
    public LayoutNode Root { get; }
    /// <summary>Joins that found no way through (a part left unreachable; rooms alone are dropped instead): the node, and a
    /// cell of the part.</summary>
    public List<(LayoutNode Node, int Cell)> Failures { get; } = [];
    public int FailedJoins => Failures.Count;
    /// <summary>Fixed-size nodes no box was found for: taken out of the tree.</summary>
    public List<RuinNode> Unplaced { get; } = [];
    public TimeSpan Time { get; private set; }

    private TreeLayout(RuinSpace space, RuinNode root)
    {
        Space = space;
        Root = new LayoutNode(root, 0, null);
        Nodes.Add(Root);
        for (int c = 0; c < space.Owner.Length; c++) if (space.Owner[c] == 0) Root.Cells.Add(c);
    }

    /// <summary>Lays <paramref name="root"/> out in <paramref name="space"/> (whose cells it owns), with ways in from the
    /// surface at <paramref name="entrances"/> (cells on its layers; each moved to the nearest cell the ruin has).</summary>
    public static TreeLayout Run(RuinSpace space, RuinNode root, IEnumerable<int> entrances)
    {
        var sw = Stopwatch.StartNew();
        var t = new TreeLayout(space, root);
        foreach (int e in entrances)
            if (t.Nearest(t.Root, e, 6) is int c && t.Space.Entrances.All(x => x != c)) t.AddEntrance(t.Root, c);
        t.ReachEveryPiece();
        var todo = new Stack<LayoutNode>();
        todo.Push(t.Root);
        while (todo.TryPop(out var n))
        {
            if (n.IsRoom || n.Node.IsRoom) continue;
            StyleOf(n.Node).Place(t, n, new Rng(n.Node.Seed ^ 0x1A_9007UL));
            t.DropUnplaced(n);
            foreach (var ch in n.Children)
                if (!ch.IsRoom)
                {
                    ch.Node.Area = ch.Cells.Count(c => t.Space.Owner[c] == ch.Id) * (long)Cell * Cell;
                    t.MaybeEntrance(ch, new Rng(ch.Node.Seed ^ 0xE7_7A0CEUL));
                }
            t.Connect(n);
            for (int k = n.Children.Count - 1; k >= 0; k--) todo.Push(n.Children[k]);
        }
        t.Time = sw.Elapsed;
        return t;
    }

    /// <summary>Pieces of rock no larger than this (cells) with no way in are left out rather than given one.</summary>
    public const int SmallPiece = 2_500;

    /// <summary>Every piece of the ruin's cells (joined side by side or one over another) that no entrance reaches gets its
    /// own, where it comes closest to the surface; small pieces, or ones with nowhere to put one, are left out.</summary>
    private void ReachEveryPiece()
    {
        var sp = Space;
        var piece = new int[sp.Owner.Length];
        int count = 0;
        var cells = new List<int>();
        var q = new Queue<int>();
        foreach (int start in Root.Cells)
        {
            if (piece[start] != 0 || sp.Owner[start] != Root.Id) continue;
            piece[start] = ++count;
            cells.Clear();
            q.Enqueue(start);
            while (q.TryDequeue(out int c))
            {
                cells.Add(c);
                for (int d = 0; d < 6; d++)
                {
                    int e = sp.Step(c, d);
                    if (e >= 0 && piece[e] == 0 && sp.Owner[e] == Root.Id) { piece[e] = count; q.Enqueue(e); }
                }
            }
            if (sp.Entrances.Any(e => piece[e] == count)) continue;
            int best = -1, bestDepth = int.MaxValue;
            if (cells.Count > SmallPiece)
                foreach (int c in cells)
                {
                    int i = sp.IOf(c), j = sp.JOf(c);
                    if (i < 1 || j < 1 || i >= sp.Nx - 1 || j >= sp.Nz - 1) continue;
                    int depth = sp.Surface[i + sp.Nx * j] - (sp.FloorY(sp.LayerOf(c)) + Pitch);
                    if (depth < bestDepth && ClearAbove(Root, c)) { best = c; bestDepth = depth; }
                }
            if (best >= 0) AddEntrance(Root, best);
            else foreach (int c in cells) sp.Owner[c] = -1;
        }
        Root.Cells.RemoveAll(c => sp.Owner[c] != Root.Id);
    }

    /// <summary>Takes n's fixed-size children that its style didn't place out of the tree.</summary>
    private void DropUnplaced(LayoutNode n)
    {
        var placed = n.Children.Select(c => c.Node).ToHashSet();
        foreach (var c in n.Node.Children) if (c.Type.Size != null && !placed.Contains(c)) Unplaced.Add(c);
        n.Node.Children.RemoveAll(c => c.Type.Size != null && !placed.Contains(c));
    }

    /// <summary>Throws FormatException if a type in the rules names a style there isn't.</summary>
    public static void CheckStyles(RuinGrammar grammar)
    {
        foreach (var t in grammar.Types.Values)
            if (t.Style != null && !Styles.ContainsKey(t.Style))
                throw new FormatException($"Ruin rules: {t.Name}: no layout style '{t.Style}' (there are {string.Join(", ", Styles.Keys)})");
    }

    /// <summary>The style that lays n out.</summary>
    public static ILayoutStyle StyleOf(RuinNode n)
    {
        var name = n.Style ?? "grow";
        return Styles.TryGetValue(name, out var s) ? s : throw new InvalidOperationException($"No layout style '{name}' (for {n.Type.Name})");
    }

    /// <summary>Extra room a node leaves round its flexible children, for the passages between them.</summary>
    public const float Between = 1.1f;

    /// <summary>The cells flexible node n needs: its boxes at their middle size, spread by its style, and its flexible
    /// children's needs with room between them.</summary>
    public static long CellsFor(RuinNode n)
    {
        if (n.Type.Size != null || n.Rule == null) return 0;
        double boxes = 0, kids = 0;
        foreach (var c in n.Children)
            if (c.Type.Size is { } s) boxes += BoxCells(s);
            else kids += CellsFor(c);
        return (long)Math.Ceiling(boxes > 0 ? boxes * StyleOf(n).Spread + StyleOf(n).BaseCells : 0) + (long)Math.Ceiling(kids * Between);
    }

    /// <summary>Cells a box of middle size takes, rounded to cells as <see cref="PickSize"/> rounds them.</summary>
    public static double BoxCells(BoxSize s)
    {
        static double Mid(IntRange r)
        {
            int lo = Math.Max(1, (r.Min + Cell - 1) / Cell), hi = Math.Max(lo, r.Max / Cell);
            return (lo + hi) / 2.0;
        }
        return Mid(s.W) * Mid(s.D) * Math.Max(1, (s.H.Mid + Pitch - 1) / Pitch);
    }

    /// <summary>About what one more fixed-size <paramref name="type"/> adds to <see cref="CellsFor"/> of the root: its box,
    /// spread by the widest style, with room between for a district and the settlement over it. (A limit for the grammar,
    /// which doesn't know where a type will go.)</summary>
    public static double SpaceCells(NodeType type) =>
        BoxCells(type.Size!) * Styles.Values.Max(s => s.Spread) * Between * Between;

    // ---- Cells

    public LayoutNode NodeOf(int c) => Nodes[Space.Owner[c]];
    /// <summary>Cell c is n's own and unused.</summary>
    public bool IsFree(LayoutNode n, int c) => c >= 0 && Space.Owner[c] == n.Id && Space.Use[c] == CellUse.Free;
    public bool IsWay(LayoutNode n, int c) => c >= 0 && Space.Owner[c] == n.Id && RuinSpace.IsWay(Space.Use[c]);
    internal bool IsWay(LayoutNode n, int i, int j, int layer, RuinSpace sp) =>
        i >= 0 && j >= 0 && i < sp.Nx && j < sp.Nz && IsWay(n, sp.Index(layer, i, j));
    /// <summary>Whether n may run a way through cell c: no other node's way is beside it on the layer, so n's ways never
    /// open into another node's (but where a parent put ports). Nodes laid out later check against n's ways in turn.</summary>
    public bool IsInner(LayoutNode n, int c)
    {
        for (int d = 0; d < 4; d++)
        {
            int e = Space.Step(c, d);
            if (e < 0) continue;
            int o = Space.Owner[e];
            if (o >= 0 && o != n.Id && Nodes[o].Parent != n && RuinSpace.IsWay(Space.Use[e])) return false;
        }
        return true;
    }

    public void Claim(LayoutNode n, int c) { Space.Owner[c] = n.Id; n.Cells.Add(c); }

    public LayoutNode AddChild(LayoutNode parent, RuinNode node, CellBox? box = null)
    {
        var ln = new LayoutNode(node, Nodes.Count, parent) { Box = box };
        Nodes.Add(ln);
        parent.Children.Add(ln);
        return ln;
    }

    /// <summary>n's ports whose cells are still its own become ways of the given use.</summary>
    public void OpenPorts(LayoutNode n, CellUse use)
    {
        foreach (var p in n.Ports)
            if (IsFree(n, p.Cell)) Space.Use[p.Cell] = use;
    }

    // ---- Boxes

    /// <summary>A box for a fixed-size <paramref name="type"/>: size in cells and layers picked in its range (or the least
    /// it can be), the room's height growing with its floor.</summary>
    public static (int W, int D, int Layers, int Height) PickSize(NodeType type, Rng rng, bool least = false)
    {
        var s = type.Size!;
        int Cells(IntRange r)
        {
            int lo = Math.Max(1, (r.Min + Cell - 1) / Cell), hi = Math.Max(lo, r.Max / Cell);
            return least ? lo : rng.Int(lo, hi);
        }
        if (least) return (Cells(s.W), Cells(s.D), Math.Max(1, (s.H.Min + Pitch - 1) / Pitch), Math.Max(4, s.H.Min));
        int w = Cells(s.W), d = Cells(s.D);
        float t = s.W.Max * s.D.Max <= s.W.Min * s.D.Min ? 0.5f
            : Math.Clamp((w * d * Cell * Cell - s.W.Min * s.D.Min) / (float)(s.W.Max * s.D.Max - s.W.Min * s.D.Min), 0, 1);
        int h = Math.Clamp((int)MathF.Round(s.H.Min + (s.H.Max - s.H.Min) * (0.7f * t + 0.3f * rng.Float())), s.H.Min, s.H.Max);
        h = Math.Max(h, 4);
        return (w, d, Math.Max(1, (h + Pitch - 1) / Pitch), h);
    }

    /// <summary>Whether box b fits in n's free cells.</summary>
    public bool Fits(LayoutNode n, CellBox b)
    {
        if (b.I0 < 0 || b.J0 < 0 || b.I1 > Space.Nx || b.J1 > Space.Nz || b.Top < 0 || b.Bottom >= Space.Layers) return false;
        for (int f = b.Top; f <= b.Bottom; f++)
        for (int j = b.J0; j < b.J1; j++)
        for (int i = b.I0; i < b.I1; i++)
            if (!IsFree(n, Space.Index(f, i, j))) return false;
        return true;
    }

    /// <summary>Places n's fixed-size child <paramref name="node"/> in box b (which must fit).</summary>
    public LayoutNode PlaceBox(LayoutNode n, RuinNode node, CellBox b)
    {
        node.Area = (long)b.Width * b.Depth * Cell * Cell;
        var ch = AddChild(n, node, b);
        var use = node.IsRoom ? CellUse.Box : CellUse.Free;
        for (int f = b.Top; f <= b.Bottom; f++)
        for (int j = b.J0; j < b.J1; j++)
        for (int i = b.I0; i < b.I1; i++)
        {
            int c = Space.Index(f, i, j);
            Claim(ch, c);
            Space.Use[c] = use;
        }
        return ch;
    }

    // ---- Joins

    private enum Part { None, Way, Room, Child }

    /// <summary>What cell c is to node n: one of its ways, one of its child rooms, another child, or none of these.</summary>
    private Part PartOf(LayoutNode n, int c, out LayoutNode? child)
    {
        child = null;
        if (c < 0 || Space.Owner[c] < 0) return Part.None;
        var o = Nodes[Space.Owner[c]];
        if (o == n) return RuinSpace.IsWay(Space.Use[c]) ? Part.Way : Part.None;
        if (o.Parent != n) return Part.None;
        child = o;
        return o.IsRoom ? Part.Room : Part.Child;
    }

    /// <summary>Whether n can open the side-by-side (or stacked) cells a and b into each other, and if so does it when
    /// <paramref name="apply"/>: ways meet openly (or by a shaft), rooms by a door on their floor, other children get a
    /// port there. Nothing fixed-size is joined from above or below.</summary>
    public bool Join(LayoutNode n, int a, int b, bool apply = true)
    {
        var pa = PartOf(n, a, out var ca);
        var pb = PartOf(n, b, out var cb);
        if (pa == Part.None || pb == Part.None || (ca != null && ca == cb)) return false;
        bool vertical = Math.Abs(a - b) == Space.N;
        if (vertical)
        {
            // (nor a fixed-size child made of rooms, a house say: it's split into rooms, none of which can take one)
            if (pa == Part.Room || pb == Part.Room || ca?.Box != null || cb?.Box != null) return false;
        }
        else
        {
            if (pa == Part.Room && ca!.Box!.Value.Bottom != Space.LayerOf(a)) return false;
            if (pb == Part.Room && cb!.Box!.Value.Bottom != Space.LayerOf(b)) return false;
        }
        if (!apply) return true;
        if (pa == Part.Child) ca!.Ports.Add(new Port(a, b));
        if (pb == Part.Child) cb!.Ports.Add(new Port(b, a));
        if (vertical) Space.AddShaft(a, b);
        else if (pa == Part.Room || pb == Part.Room) n.Doors.Add((a, b));
        return true;
    }

    /// <summary>
    /// Joins everything in n into one (run for every node after its style; a style may run it earlier too): its ways, its
    /// children and the ports on its wall (which its parent already joined to the rest). Parts that touch are joined
    /// straight away; the rest by one search out through n's free cells from what's joined, a passage to each part as
    /// the search reaches it. Rooms it never reaches are left out, and so are dead-end ways with nothing on them.
    /// </summary>
    public void Connect(LayoutNode n)
    {
        var sp = Space;
        var uf = new UnionFind();
        int outside = uf.Add();
        var wayItem = new Dictionary<int, int>();
        var childItem = new Dictionary<LayoutNode, int>();
        foreach (int c in n.Cells) if (IsWay(n, c) && !wayItem.ContainsKey(c)) wayItem[c] = uf.Add();
        foreach (var ch in n.Children) childItem[ch] = uf.Add();
        int ItemAt(int c)
        {
            if (c < 0 || sp.Owner[c] < 0) return -1;
            if (wayItem.TryGetValue(c, out int w)) return w;
            var o = Nodes[sp.Owner[c]];
            return o.Parent == n && childItem.TryGetValue(o, out int k) ? k : -1;
        }
        bool InSubtree(int c)
        {
            if (c < 0 || sp.Owner[c] < 0) return false;
            var o = Nodes[sp.Owner[c]];
            return o == n || o.Parent == n;
        }
        // What's already open: ways side by side, shafts, doors, children's ports.
        foreach (var (c, w) in wayItem)
        {
            for (int d = 0; d < 6; d += 2)
            {
                int e = sp.Step(c, d);
                if (e < 0 || !wayItem.TryGetValue(e, out int we)) continue;
                if (d < 4 || sp.Shafts.Contains(c)) uf.Union(w, we);
            }
        }
        foreach (var (a, b) in n.Doors)
        {
            int ia = ItemAt(a), ib = ItemAt(b);
            if (ia >= 0 && ib >= 0) uf.Union(ia, ib);
        }
        // A child's ports to its siblings or n's ways join it to them; ports from the surface join it to the outside (they
        // all meet up there). Ports n handed on to it are n's own, below.
        foreach (var ch in n.Children)
        foreach (var p in ch.Ports)
        {
            if (p.Outside < 0) uf.Union(childItem[ch], outside);
            else if (InSubtree(p.Outside) && ItemAt(p.Outside) is int o and >= 0) uf.Union(childItem[ch], o);
        }
        // n's own ports: those from the surface are joined outside. With none, n must join its ports to each other (its
        // parent counts on any one of them reaching all of n): the one in the biggest part, once parts that touch are
        // joined, counts as outside.
        bool surface = n.Ports.Any(p => p.Outside < 0);
        foreach (var p in n.Ports)
            if (p.Outside < 0 && ItemAt(p.Cell) is int o and >= 0) uf.Union(outside, o);

        // Parts that touch: rooms beside a way or a room on their floor get a door, other children beside a way a port.
        foreach (var ch in n.Children)
        {
            foreach (int c in ch.Cells)
            {
                if (sp.Owner[c] != ch.Id) continue;
                for (int d = 0; d < 4; d++)
                {
                    int e = sp.Step(c, d), ie = ItemAt(e);
                    if (ie < 0 || uf.Find(ie) == uf.Find(childItem[ch])) continue;
                    if (PartOf(n, e, out _) == Part.Child) continue; // (children meet through ports the style placed)
                    if (Join(n, c, e)) uf.Union(ie, childItem[ch]);
                }
            }
        }

        if (!surface)
        {
            var size = new Dictionary<int, int>();
            foreach (int w in wayItem.Values) size[uf.Find(w)] = size.GetValueOrDefault(uf.Find(w)) + 1;
            foreach (int k in childItem.Values) size[uf.Find(k)] = size.GetValueOrDefault(uf.Find(k)) + 1;
            var candidates = n.Ports.Select(p => ItemAt(p.Cell)).Where(o => o >= 0).ToList();
            if (candidates.Count == 0) candidates = size.Keys.ToList();
            if (candidates.Count > 0) uf.Union(outside, candidates.MaxBy(o => (size.GetValueOrDefault(uf.Find(o)), -o)));
        }

        // The rest: one search out from everything joined through n's free cells; each part it touches gets a passage
        // back along the search and joins, and the search goes on from it too (nearest parts first).
        var items = new List<(int Item, int Cell, LayoutNode? Child)>();
        foreach (var (c, w) in wayItem) items.Add((w, c, null));
        foreach (var (ch, k) in childItem) items.Add((k, -1, ch));
        if (items.All(it => uf.Find(it.Item) == uf.Find(outside))) return;

        BeginSearch();
        var q = new PriorityQueue<int, float>();
        // Each group of parts not joined yet, by its root.
        var groups = new Dictionary<int, List<(int Item, int Cell, LayoutNode? Child)>>();
        foreach (var it in items)
        {
            int r = uf.Find(it.Item);
            if (r == uf.Find(outside)) continue;
            if (!groups.TryGetValue(r, out var list)) groups[r] = list = [];
            list.Add(it);
        }
        void From(IEnumerable<(int Item, int Cell, LayoutNode? Child)> parts)
        {
            // Start cells beside every cell of these parts.
            foreach (var (_, c, ch) in parts)
            {
                if (ch == null) Seed(n, c, q);
                else foreach (int cc in ch.Cells) if (sp.Owner[cc] == ch.Id) Seed(n, cc, q);
            }
        }
        From(items.Where(it => uf.Find(it.Item) == uf.Find(outside)).ToList());
        int budget = 8 * n.Cells.Count + 100_000;
        while (q.TryDequeue(out int c, out float dc) && budget-- > 0)
        {
            if (dc > Dist(c) || !IsFree(n, c)) continue;
            // Does it touch a part not joined yet?
            int to = -1;
            sp.Use[c] = CellUse.Hall;
            for (int d = 0; d < 6 && to < 0; d++)
            {
                int e = sp.Step(c, d);
                if (ItemAt(e) is int ie and >= 0 && uf.Find(ie) != uf.Find(outside) && Join(n, c, e, apply: false)) to = e;
            }
            sp.Use[c] = CellUse.Free;
            if (to >= 0)
            {
                // The passage: back along the search to where it set out (or to a passage made since).
                var path = new List<int>();
                int from = -1;
                for (int x = c; ; x = _prev[x])
                {
                    if (!IsFree(n, x)) { from = x; break; }
                    path.Add(x);
                    if (_prev[x] < 0) { from = _from[x]; break; }
                }
                int joinedTo = ItemAt(to);
                int pathStart = items.Count;
                foreach (int x in path)
                {
                    sp.Use[x] = CellUse.Hall;
                    int w = uf.Add();
                    wayItem[x] = w;
                    items.Add((w, x, null));
                }
                for (int k = 1; k < path.Count; k++)
                    if (Math.Abs(path[k] - path[k - 1]) == sp.N) sp.AddShaft(path[k], path[k - 1]);
                for (int k = 0; k < path.Count; k++)
                {
                    if (k > 0) uf.Union(wayItem[path[k]], wayItem[path[k - 1]]);
                    // (and any of n's ways it runs beside)
                    for (int d = 0; d < 4; d++)
                        if (sp.Step(path[k], d) is int e and >= 0 && wayItem.TryGetValue(e, out int we)) uf.Union(wayItem[path[k]], we);
                }
                Join(n, path[^1], from);
                uf.Union(wayItem[path[^1]], ItemAt(from));
                Join(n, path[0], to);
                uf.Union(wayItem[path[0]], joinedTo);
                // Search on from the passage and the parts it joined.
                From(items.Skip(pathStart));
                foreach (var (r, parts) in groups.ToList())
                    if (uf.Find(parts[0].Item) == uf.Find(outside)) { From(parts); groups.Remove(r); }
                if (groups.Count == 0) return;
                continue;
            }
            for (int d = 0; d < 6; d++)
            {
                int e = sp.Step(c, d);
                if (e < 0 || !IsFree(n, e) || !IsInner(n, e)) continue;
                float de = dc + (d < 4 ? Cell : Pitch);
                if (de >= Dist(e)) continue;
                Label(e, de, c, -1);
                q.Enqueue(e, de);
            }
        }

        // What the search never reached.
        foreach (var group in groups.Values)
        {
            var (_, cell, child) = group[0];
            if (group.All(it => it.Child == null) && !group.Any(it => n.Ports.Any(p => p.Cell == it.Cell)))
            {
                // Only ways, with no room or port on them: a dead end nothing reaches, so filled back in.
                foreach (var (_, c, _) in group)
                {
                    sp.Use[c] = CellUse.Free;
                    sp.Shafts.Remove(c);
                    sp.Shafts.Remove(c - sp.N);
                }
                continue;
            }
            if (group.All(it => it.Child is { Box: not null }))
            {
                // Only boxes, walled in where nothing reaches: leave them out (their cells go back to n, as rock).
                var gone = new HashSet<int>();
                foreach (var (_, _, ch) in group)
                {
                    foreach (int c in ch!.Cells) { sp.Owner[c] = n.Id; sp.Use[c] = CellUse.Free; gone.Add(c); }
                    ch.Dropped = true;
                    n.Children.Remove(ch);
                    n.Node.Children.Remove(ch.Node);
                }
                n.Doors.RemoveAll(d => gone.Contains(d.A) || gone.Contains(d.B));
                continue;
            }
            Failures.Add((n, cell >= 0 ? cell : child!.Cells[0]));
        }
    }

    // Search scratch, kept between searches: a cell's values count only if its stamp is this search's.
    private float[] _dist = [];
    private int[] _prev = [], _from = [], _stamp = [];
    private int _search;

    private void BeginSearch()
    {
        if (_stamp.Length != Space.Owner.Length)
        {
            int n = Space.Owner.Length;
            _dist = new float[n]; _prev = new int[n]; _from = new int[n]; _stamp = new int[n];
            _search = 0;
        }
        _search++;
    }

    private float Dist(int c) => _stamp[c] == _search ? _dist[c] : float.PositiveInfinity;

    private void Label(int c, float dist, int prev, int from)
    {
        _stamp[c] = _search;
        _dist[c] = dist; _prev[c] = prev; _from[c] = from;
    }

    /// <summary>The free cells next to cell c (of n's way or child) that a passage could start from and open into c:
    /// search starts, at distance 0.</summary>
    private void Seed(LayoutNode n, int c, PriorityQueue<int, float> q)
    {
        for (int d = 0; d < 6; d++)
        {
            int e = Space.Step(c, d);
            if (e < 0 || Dist(e) == 0 || !IsFree(n, e) || !IsInner(n, e)) continue;
            // (as if e were already a way)
            Space.Use[e] = CellUse.Hall;
            bool ok = Join(n, e, c, apply: false);
            Space.Use[e] = CellUse.Free;
            if (!ok) continue;
            Label(e, 0, -1, c);
            q.Enqueue(e, 0);
        }
    }

    // ---- Entrances

    /// <summary>The cell nearest c on its layer (within <paramref name="reach"/> cells) that n owns and could take an
    /// entrance: nothing over it but n's own cells and rock.</summary>
    private int? Nearest(LayoutNode n, int c, int reach)
    {
        int f = Space.LayerOf(c), i0 = Space.IOf(c), j0 = Space.JOf(c);
        for (int r = 0; r <= reach; r++)
        for (int j = j0 - r; j <= j0 + r; j++)
        for (int i = i0 - r; i <= i0 + r; i++)
        {
            if (Math.Max(Math.Abs(i - i0), Math.Abs(j - j0)) != r || i < 1 || j < 1 || i >= Space.Nx - 1 || j >= Space.Nz - 1) continue;
            int e = Space.Index(f, i, j);
            if (IsFree(n, e) && ClearAbove(n, e)) return e;
        }
        return null;
    }

    private bool ClearAbove(LayoutNode n, int c)
    {
        int f = Space.LayerOf(c), i = Space.IOf(c), j = Space.JOf(c);
        for (int g = 0; g < f; g++)
        for (int dj = -1; dj <= 1; dj++)
        for (int di = -1; di <= 1; di++)
        {
            int o = Space.Owner[Space.Index(g, i + di, j + dj)];
            if (o >= 0 && o != n.Id) return false;
        }
        return true;
    }

    /// <summary>A tower from the surface down to cell c, a port of n's: the cells over it (and round them) leave the ruin.</summary>
    private void AddEntrance(LayoutNode n, int c)
    {
        int f = Space.LayerOf(c), i = Space.IOf(c), j = Space.JOf(c);
        for (int g = 0; g < f; g++)
        for (int dj = -1; dj <= 1; dj++)
        for (int di = -1; di <= 1; di++) Space.Owner[Space.Index(g, i + di, j + dj)] = -1;
        n.Ports.Add(new Port(c, -1));
        Space.Entrances.Add(c);
    }

    /// <summary>A child whose type allows it (always for yes, half the time for maybe) gets its own entrance where its
    /// cells come closest to the surface, if that's within <see cref="EntranceDepth"/>.</summary>
    private void MaybeEntrance(LayoutNode ch, Rng rng)
    {
        var rule = ch.Node.Type.Entrance;
        if (rule == EntranceRule.No || (rule == EntranceRule.Maybe && !rng.Chance(0.5f))) return;
        if (ch.Ports.Any(p => p.Outside < 0)) return;
        int best = -1, bestDepth = EntranceDepth + 1;
        foreach (int c in ch.Cells)
        {
            if (!IsFree(ch, c)) continue;
            int i = Space.IOf(c), j = Space.JOf(c);
            if (i < 1 || j < 1 || i >= Space.Nx - 1 || j >= Space.Nz - 1) continue;
            int depth = Space.Surface[i + Space.Nx * j] - (Space.FloorY(Space.LayerOf(c)) + Pitch);
            if (depth < bestDepth && ClearAbove(ch, c)) { best = c; bestDepth = depth; }
        }
        if (best >= 0) AddEntrance(ch, best);
    }

    private sealed class UnionFind
    {
        private readonly List<int> _p = [];
        public int Add() { _p.Add(_p.Count); return _p.Count - 1; }
        public int Find(int x)
        {
            while (_p[x] != x) { _p[x] = _p[_p[x]]; x = _p[x]; }
            return x;
        }
        public void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) _p[a] = b; }
    }
}
