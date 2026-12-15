using ClearSkies.Game.Ruins.Grammar;

namespace ClearSkies.Game.Ruins.Layout;

/// <summary>Steps layout styles share: their children split by kind, growing flexible children as blobs, and handing
/// ports on to the children that took their cells.</summary>
public static class StyleParts
{
    /// <summary>How much a step's cost varies (0-1), in blobs about <see cref="RoughCells"/> cells across.</summary>
    public const float Roughness = 0.6f;
    public const int RoughCells = 6;
    /// <summary>Layout nodes for n's flexible children (sized by what they hold), in order.</summary>
    public static List<LayoutNode> FlexibleKids(TreeLayout t, LayoutNode n) =>
        n.Node.Children.Where(c => c.Type.Size == null).Select(c => t.AddChild(n, c)).ToList();

    /// <summary>n's fixed-size children, for its style to place as boxes, in order.</summary>
    public static List<RuinNode> Boxed(LayoutNode n) => n.Node.Children.Where(c => c.Type.Size != null).ToList();

    /// <summary>Gives n's ports whose cells went to a child to that child.</summary>
    public static void HandOnPorts(TreeLayout t, LayoutNode n)
    {
        foreach (var p in n.Ports)
        {
            var o = t.Space.Owner[p.Cell];
            if (o >= 0 && t.Nodes[o].Parent == n) t.Nodes[o].Ports.Add(p);
        }
    }

    /// <summary>Grows each kid from its own seed through n's free cells until it has its area (or can't grow).</summary>
    public static void GrowBlobs(TreeLayout t, LayoutNode n, List<LayoutNode> kids, Rng rng)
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

    /// <summary>Smooth value noise in [0, 1) over cells, RoughCells across (layers count as a cell).</summary>
    public static float Noise(ulong seed, RuinSpace sp, int c)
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
