using ClearSkies.Game.Ruins.Grammar;

namespace ClearSkies.Game.Ruins.Layout;

/// <summary>
/// Grows its flexible children as blobs of its cells from seeds spread through it, cheapest first (a layer down costs
/// its height, as a step across costs a cell's width, so blobs end up about twice as wide as deep), and packs its
/// fixed-size children in as boxes round passages joining its ports, nearest them first, each opening into the boxes
/// beside it. Children that
/// touch are joined by a port or two each; it has no ways of its own beyond the passages that join up the rest.
/// </summary>
public sealed class GrowStyle : ILayoutStyle
{
    /// <summary>How much a step's cost varies (0-1), in blobs about <see cref="RoughCells"/> cells across.</summary>
    public const float Roughness = 0.6f;
    public const int RoughCells = 6;
    /// <summary>Of the pairs of children that touch beyond those needed to join them all, the share that get a way through.</summary>
    public const float ExtraLinks = 0.35f;

    public float Spread => 2f;
    public int BaseCells => 0;

    public void Place(TreeLayout t, LayoutNode n, Rng rng)
    {
        var kids = n.Node.Children.Where(c => c.Type.Size == null).Select(c => t.AddChild(n, c)).ToList();
        if (kids.Count > 0)
        {
            GrowBlobs(t, n, kids, rng);
            LinkNeighbours(t, n, kids, rng);
        }
        HandOnPorts(t, n);
        t.OpenPorts(n, CellUse.Avenue);
        // Ways between its ports first, while there's room, so boxes pack round them and can't wall a port off.
        bool boxes = n.Node.Children.Any(c => c.Type.Size != null);
        if (boxes && n.Ports.Count > 1) t.Connect(n);
        PackBoxes(t, n, rng);
    }

    /// <summary>Gives n's ports whose cells went to a child to that child.</summary>
    internal static void HandOnPorts(TreeLayout t, LayoutNode n)
    {
        foreach (var p in n.Ports)
        {
            var o = t.Space.Owner[p.Cell];
            if (o >= 0 && t.Nodes[o].Parent == n) t.Nodes[o].Ports.Add(p);
        }
    }

    /// <summary>Grows each kid from its own seed through n's free cells until it has its area (or can't grow).</summary>
    internal static void GrowBlobs(TreeLayout t, LayoutNode n, List<LayoutNode> kids, Rng rng)
    {
        var sp = t.Space;
        var free = n.Cells.Where(c => t.IsFree(n, c)).ToList();
        if (free.Count == 0) return;
        // Seeds: the first kid at n's first port (so whoever comes first in the rules has the way in), the rest each as
        // far as can be from those before, among a sample of cells well inside n (not in some pocket of rock).
        var depth = new Dictionary<int, int>();
        var bq = new Queue<int>();
        foreach (int c in free)
            for (int d = 0; d < 6; d++)
                if (!t.IsFree(n, sp.Step(c, d))) { depth[c] = 0; bq.Enqueue(c); break; }
        while (bq.TryDequeue(out int c))
            for (int d = 0; d < 6; d++)
            {
                int e = sp.Step(c, d);
                if (e >= 0 && t.IsFree(n, e) && !depth.ContainsKey(e)) { depth[e] = depth[c] + 1; bq.Enqueue(e); }
            }
        int deepest = depth.Count > 0 ? depth.Values.Max() : 0;
        var sample = free.Where(c => depth.GetValueOrDefault(c) >= deepest / 2).ToList();
        rng.Shuffle(sample);
        if (sample.Count > 3000) sample.RemoveRange(3000, sample.Count - 3000);
        var seeds = new List<int>();
        int first = n.Ports.Select(p => p.Cell).FirstOrDefault(c => t.IsFree(n, c), -1);
        seeds.Add(first >= 0 ? first : sample[0]);
        float Dist2(int a, int b)
        {
            float di = (sp.IOf(a) - sp.IOf(b)) * RuinSpace.Cell, dj = (sp.JOf(a) - sp.JOf(b)) * RuinSpace.Cell;
            float df = (sp.LayerOf(a) - sp.LayerOf(b)) * RuinSpace.Pitch * 2f;
            return di * di + dj * dj + df * df;
        }
        var near = sample.Select(c => Dist2(c, seeds[0])).ToArray();
        while (seeds.Count < kids.Count)
        {
            int best = 0;
            for (int k = 1; k < sample.Count; k++) if (near[k] > near[best]) best = k;
            seeds.Add(sample[best]);
            for (int k = 0; k < sample.Count; k++) near[k] = Math.Min(near[k], Dist2(sample[k], sample[best]));
        }

        var target = kids.Select(k => Math.Max(1L, TreeLayout.CellsFor(k.Node))).ToArray();
        var have = new long[kids.Count];
        var seen = new Dictionary<int, uint>();
        var q = new PriorityQueue<(int Cell, int Kid), float>();
        ulong noiseSeed = n.Node.Seed;
        for (int k = 0; k < kids.Count; k++) q.Enqueue((seeds[k], k), 0);
        while (q.TryDequeue(out var e, out float d))
        {
            var (c, k) = e;
            if (have[k] >= target[k] || !t.IsFree(n, c)) continue;
            t.Claim(kids[k], c);
            have[k]++;
            for (int dir = 0; dir < 6; dir++)
            {
                int x = sp.Step(c, dir);
                if (x < 0 || !t.IsFree(n, x)) continue;
                uint bit = 1u << (k & 31), m = seen.GetValueOrDefault(x);
                if ((m & bit) != 0) continue;
                seen[x] = m | bit;
                float step = (dir < 4 ? RuinSpace.Cell : RuinSpace.Pitch) * (1 + Roughness * (2 * Noise(noiseSeed, sp, x) - 1));
                q.Enqueue((x, k), d + step);
            }
        }
    }

    /// <summary>Ports between kids that touch: enough to join them all (from whichever has n's way in), and a few more.
    /// Each pair meets at one spot on its shared wall, picked near the middle of it.</summary>
    private static void LinkNeighbours(TreeLayout t, LayoutNode n, List<LayoutNode> kids, Rng rng)
    {
        var sp = t.Space;
        var index = kids.Select((k, i) => (k, i)).ToDictionary(x => x.k.Id, x => x.i);
        var contacts = new Dictionary<(int, int), List<(int A, int B)>>();
        foreach (var kid in kids)
        foreach (int c in kid.Cells)
        {
            if (sp.Owner[c] != kid.Id) continue;
            foreach (int d in (ReadOnlySpan<int>)[0, 2, 4])
            {
                int e = sp.Step(c, d);
                if (e < 0 || sp.Owner[e] < 0 || sp.Owner[e] == kid.Id || !index.TryGetValue(sp.Owner[e], out int other)) continue;
                int a = index[kid.Id];
                var key = a < other ? (a, other) : (other, a);
                if (!contacts.TryGetValue(key, out var list)) contacts[key] = list = [];
                list.Add(a < other ? (c, e) : (e, c));
            }
        }
        // Join them all, nearest the way in first; then a share of the rest.
        int start = 0;
        foreach (var p in n.Ports)
            if (sp.Owner[p.Cell] >= 0 && index.TryGetValue(sp.Owner[p.Cell], out int s)) { start = s; break; }
        var joined = new bool[kids.Count];
        joined[start] = true;
        var pairs = contacts.Keys.ToList();
        pairs.Sort();
        rng.Shuffle(pairs);
        var used = new HashSet<(int, int)>();
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var key in pairs)
            {
                if (joined[key.Item1] == joined[key.Item2]) continue;
                Link(t, n, contacts[key], rng);
                used.Add(key);
                joined[key.Item1] = joined[key.Item2] = true;
                grew = true;
            }
        }
        foreach (var key in pairs)
            if (!used.Contains(key) && rng.Chance(ExtraLinks)) Link(t, n, contacts[key], rng);
    }

    /// <summary>One port pair among <paramref name="contacts"/> (cells side by side, or one over the other): side by side if
    /// it can be, near the middle of the shared wall.</summary>
    private static void Link(TreeLayout t, LayoutNode n, List<(int A, int B)> contacts, Rng rng)
    {
        var sp = t.Space;
        var flat = contacts.Where(x => Math.Abs(x.A - x.B) != sp.N).ToList();
        var pool = flat.Count > 0 ? flat : contacts;
        float mi = 0, mj = 0, mf = 0;
        foreach (var (a, _) in pool) { mi += sp.IOf(a); mj += sp.JOf(a); mf += sp.LayerOf(a); }
        mi /= pool.Count; mj /= pool.Count; mf /= pool.Count;
        var ranked = pool.OrderBy(x =>
        {
            float di = sp.IOf(x.A) - mi, dj = sp.JOf(x.A) - mj, df = (sp.LayerOf(x.A) - mf) * 2.5f;
            return di * di + dj * dj + df * df;
        }).ThenBy(x => x.A).ToList();
        var (ca, cb) = ranked[rng.Int(0, Math.Max(0, ranked.Count / 4 - 1))];
        t.Join(n, ca, cb);
    }

    /// <summary>Fixed-size children as boxes, tried at n's free cells nearest its ports first; each opens into the boxes it
    /// lands beside on its floor. Boxes several layers tall sit in tiers from n's top layer, so their floors line up.</summary>
    private static void PackBoxes(TreeLayout t, LayoutNode n, Rng rng)
    {
        var todo = n.Node.Children.Where(c => c.Type.Size != null).ToList();
        if (todo.Count == 0) return;
        var sp = t.Space;
        var order = FromPorts(t, n);
        if (order.Count == 0) return;
        int top = order.Min(sp.LayerOf);
        // In order, each at the next free cell it fits; then, for any it couldn't fit, again at their least size.
        for (int pass = 0; pass < 2; pass++)
        {
            int next = 0;
            foreach (int c in order)
            {
                if (next >= todo.Count) break;
                if (!t.IsFree(n, c)) continue;
                var (w, d, layers, h) = TreeLayout.PickSize(todo[next].Type, rng, least: pass == 1);
                int f = sp.LayerOf(c), bottom = top + (f - top) / layers * layers + layers - 1;
                int i = sp.IOf(c), j = sp.JOf(c);
                CellBox? fit = null;
                foreach (var (bw, bd) in new[] { (w, d), (d, w) })
                for (int corner = 0; corner < 4 && fit == null; corner++)
                {
                    int i0 = (corner & 1) == 0 ? i : i - bw + 1, j0 = (corner & 2) == 0 ? j : j - bd + 1;
                    var b = new CellBox(i0, j0, i0 + bw, j0 + bd, bottom, layers, h);
                    if (t.Fits(n, b) && !WallsInWay(t, n, b)) fit = b;
                }
                if (fit is not { } box) continue;
                OpenToNeighbours(t, n, t.PlaceBox(n, todo[next++], box));
            }
            todo = todo[next..];
        }
    }

    /// <summary>Whether box b would stand beside one of n's ways (its ports, while packing) above its own floor, where it
    /// can't have a door onto it: enough of those round a port and the port is walled in.</summary>
    private static bool WallsInWay(TreeLayout t, LayoutNode n, CellBox b)
    {
        var sp = t.Space;
        for (int f = b.Top; f < b.Bottom; f++)
        {
            for (int i = b.I0; i < b.I1; i++)
                if (t.IsWay(n, i, b.J0 - 1, f, sp) || t.IsWay(n, i, b.J1, f, sp)) return true;
            for (int j = b.J0; j < b.J1; j++)
                if (t.IsWay(n, b.I0 - 1, j, f, sp) || t.IsWay(n, b.I1, j, f, sp)) return true;
        }
        return false;
    }

    /// <summary>Doors from a new box to every box beside it on its floor, and to one of n's ways if it's beside one.</summary>
    private static void OpenToNeighbours(TreeLayout t, LayoutNode n, LayoutNode room)
    {
        var sp = t.Space;
        var b = room.Box!.Value;
        var done = new HashSet<int>();
        bool way = false;
        void Try(int inside, int outside)
        {
            if (outside < 0 || sp.Owner[outside] < 0) return;
            int o = sp.Owner[outside];
            if (o == n.Id) { if (!way && t.IsWay(n, outside) && t.Join(n, outside, inside)) way = true; return; }
            if (o == room.Id || done.Contains(o) || t.Nodes[o].Parent != n) return;
            if (t.Join(n, inside, outside)) done.Add(o);
        }
        // Along each wall, from its middle out, so doors sit near the middle of shared walls.
        for (int k = 0; k < Math.Max(b.Width, b.Depth); k++)
        {
            int m = k % 2 == 0 ? k / 2 : -(k + 1) / 2;
            int i = (b.I0 + b.I1 - 1) / 2 + m, j = (b.J0 + b.J1 - 1) / 2 + m;
            if (i >= b.I0 && i < b.I1)
            {
                Try(sp.Index(b.Bottom, i, b.J0), sp.Step(sp.Index(b.Bottom, i, b.J0), 3));
                Try(sp.Index(b.Bottom, i, b.J1 - 1), sp.Step(sp.Index(b.Bottom, i, b.J1 - 1), 2));
            }
            if (j >= b.J0 && j < b.J1)
            {
                Try(sp.Index(b.Bottom, b.I0, j), sp.Step(sp.Index(b.Bottom, b.I0, j), 1));
                Try(sp.Index(b.Bottom, b.I1 - 1, j), sp.Step(sp.Index(b.Bottom, b.I1 - 1, j), 0));
            }
        }
    }

    /// <summary>n's free cells, nearest its ports (or its ways, or else its first cell) first.</summary>
    private static List<int> FromPorts(TreeLayout t, LayoutNode n)
    {
        var sp = t.Space;
        var dist = new Dictionary<int, float>();
        var q = new PriorityQueue<int, float>();
        foreach (int c in n.Cells)
            if (t.IsWay(n, c)) { dist[c] = 0; q.Enqueue(c, 0); }
        if (q.Count == 0)
            foreach (int c in n.Cells)
                if (t.IsFree(n, c)) { dist[c] = 0; q.Enqueue(c, 0); break; }
        var order = new List<int>();
        while (q.TryDequeue(out int c, out float d))
        {
            if (d > dist[c]) continue;
            if (t.IsFree(n, c)) order.Add(c);
            for (int dir = 0; dir < 6; dir++)
            {
                int e = sp.Step(c, dir);
                if (e < 0 || !t.IsFree(n, e)) continue;
                float de = d + (dir < 4 ? RuinSpace.Cell : RuinSpace.Pitch);
                if (dist.TryGetValue(e, out float old) && old <= de) continue;
                dist[e] = de; q.Enqueue(e, de);
            }
        }
        return order;
    }

    /// <summary>Smooth value noise in [0, 1) over cells, RoughCells across (layers count as a cell).</summary>
    internal static float Noise(ulong seed, RuinSpace sp, int c)
    {
        float x = sp.IOf(c) / (float)RoughCells, z = sp.JOf(c) / (float)RoughCells, w = sp.LayerOf(c) / 2f;
        int x0 = (int)MathF.Floor(x), z0 = (int)MathF.Floor(z), w0 = (int)MathF.Floor(w);
        float fx = x - x0, fz = z - z0, fw = w - w0;
        fx = fx * fx * (3 - 2 * fx); fz = fz * fz * (3 - 2 * fz); fw = fw * fw * (3 - 2 * fw);
        float H(int a, int b, int d)
        {
            ulong h = seed ^ (ulong)(uint)a * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)b * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(uint)d * 0x165667B19E3779F9UL;
            h ^= h >> 31; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 29;
            return (h >> 40) / (float)(1 << 24);
        }
        static float L(float a, float b, float t) => a + (b - a) * t;
        return L(L(L(H(x0, z0, w0), H(x0 + 1, z0, w0), fx), L(H(x0, z0 + 1, w0), H(x0 + 1, z0 + 1, w0), fx), fz),
                 L(L(H(x0, z0, w0 + 1), H(x0 + 1, z0, w0 + 1), fx), L(H(x0, z0 + 1, w0 + 1), H(x0 + 1, z0 + 1, w0 + 1), fx), fz), fw);
    }
}
