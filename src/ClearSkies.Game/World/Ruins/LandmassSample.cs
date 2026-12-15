using System.Diagnostics;
using ClearSkies.Game.Generation;

namespace ClearSkies.Game.Ruins;

/// <summary>
/// One landmass (see <see cref="HeartGrid.Landmass"/>) sampled for ruins, a column per <see cref="RuinSite.Cell"/>
/// blocks: each column's top two solid spans. A landmass is a partition of the world with open sky round it, and may
/// hold several islands well apart; land counts as one island across gaps a bridge can cross
/// (<see cref="RuinSite.BridgeCells"/>), and each island gets its own ruin.
/// </summary>
public sealed class LandmassSample
{
    private const int Cell = RuinSite.Cell;

    public readonly ulong Seed;
    public readonly (int X, int Z) Landmass;
    public readonly int X0, Z0, Nx, Nz;
    public readonly short[] TopLo, TopHi, LowLo, LowHi;
    public readonly bool[] Land;
    /// <summary>Steps to the nearest land, and to the nearest cell without land.</summary>
    public readonly int[] FromLand, FromSky;
    /// <summary>Each cell's island (-1 for none), islands numbered biggest first.</summary>
    public readonly int[] IslandOf;
    /// <summary>Per island: its land cells, and its most interior land cell.</summary>
    public readonly int[] IslandLand, IslandCentre;
    public readonly TimeSpan SampleTime, IslandTime;
    public int Islands => IslandLand.Length;

    /// <param name="landscape">The landscape the game wears the ground with: the sample is then its worn columns (see
    /// <see cref="FromCoarse"/>), the ground as the game makes it; none, the ground as the hearts leave it, sampled here.</param>
    public LandmassSample(ulong seed, (int X, int Z) landmass, Landscape? landscape = null)
    {
        Seed = seed; Landmass = landmass;
        var sw = Stopwatch.StartNew();
        var (bx0, bz0, bx1, bz1) = Landscape.Bounds(seed, landmass);
        X0 = bx0; Z0 = bz0;
        int nx = Nx = (bx1 - bx0) / Cell, nz = Nz = (bz1 - bz0) / Cell, n = nx * nz;
        TopLo = new short[n]; var topHi = TopHi = new short[n];
        LowLo = new short[n]; LowHi = new short[n];
        Array.Fill(topHi, short.MinValue); Array.Fill(LowHi, short.MinValue);
        if (landscape != null) FromCoarse(landscape.Of(landmass), bx0, bz0);
        else FromHearts(seed, landmass, bx0, bz0);
        SampleTime = sw.Elapsed;
        sw.Restart();

        var land = Land = new bool[n];
        for (int c = 0; c < n; c++) land[c] = topHi[c] != short.MinValue;
        FromSky = Distances(nx, nz, c => !land[c]);
        var fromLand = FromLand = Distances(nx, nz, c => land[c]);

        // Islands: land and the gaps a bridge crosses, joined 8-way.
        var raw = new int[n]; Array.Fill(raw, -1);
        var sizes = new List<int>(); var centres = new List<int>();
        var q = new Queue<int>();
        for (int s = 0; s < n; s++)
        {
            if (!land[s] || raw[s] >= 0) continue;
            int id = sizes.Count, size = 0, centre = s;
            raw[s] = id; q.Enqueue(s);
            while (q.TryDequeue(out int c))
            {
                if (land[c]) { size++; if (FromSky[c] > FromSky[centre]) centre = c; }
                int i = c % nx, j = c / nx;
                for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    int a = i + di, b = j + dj;
                    if (a < 0 || b < 0 || a >= nx || b >= nz) continue;
                    int e = a + nx * b;
                    if (raw[e] < 0 && fromLand[e] <= RuinSite.BridgeCells / 2) { raw[e] = id; q.Enqueue(e); }
                }
            }
            sizes.Add(size); centres.Add(centre);
        }
        var order = Enumerable.Range(0, sizes.Count).OrderByDescending(k => sizes[k]).ToArray();
        var rank = new int[order.Length];
        for (int r = 0; r < order.Length; r++) rank[order[r]] = r;
        IslandOf = raw.Select(id => id < 0 ? -1 : rank[id]).ToArray();
        IslandLand = order.Select(k => sizes[k]).ToArray();
        IslandCentre = order.Select(k => centres[k]).ToArray();
        IslandTime = sw.Elapsed;
    }

    /// <summary>How far under the landscape's ground (see <see cref="CoarseLandmass"/>) the game's top may lie: it
    /// roughens slopes by a few blocks either way.</summary>
    public const int Rough = 3;

    /// <summary>Each cell's spans from the landscape's columns (Size blocks apart, already worn): the ground they all
    /// agree on of the four round the cell's middle (the lowest top, the highest bottom), so the cell has no more rock
    /// than the game gives it; none where they don't overlap or one has none.</summary>
    private void FromCoarse(CoarseLandmass coarse, int bx0, int bz0)
    {
        int nx = Nx, nz = Nz, size = coarse.Size;
        // Column k's spans from the top: (Lo, Hi) of the span under its top node, and the one under that.
        (short Lo, short Hi) Span(int col, int down)
        {
            int first = coarse.NodeStart[col], n = coarse.NodeStart[col + 1] - 1 - down;
            if (n < first) return (0, short.MinValue);
            float lo = n > first ? coarse.Ceiling[n - 1] : coarse.Base[n];
            return ((short)MathF.Ceiling(lo), (short)(MathF.Floor(coarse.Floor[n]) - 1));
        }
        Parallel.For(0, nz, j =>
        {
            for (int i = 0; i < nx; i++)
            {
                int c = i + nx * j;
                float gx = (bx0 + i * Cell + Cell / 2f - coarse.X0) / size, gz = (bz0 + j * Cell + Cell / 2f - coarse.Z0) / size;
                int i0 = (int)MathF.Floor(gx), k0 = (int)MathF.Floor(gz);
                for (int down = 0; down < 2; down++)
                {
                    int lo = int.MinValue, hi = int.MaxValue;
                    bool none = false;
                    for (int dk = 0; dk <= 1 && !none; dk++)
                    for (int di = 0; di <= 1 && !none; di++)
                    {
                        int a = i0 + di, b = k0 + dk;
                        var s = a < 0 || b < 0 || a >= coarse.Nx || b >= coarse.Nz ? (Lo: (short)0, Hi: short.MinValue) : Span(a + coarse.Nx * b, down);
                        if (s.Hi == short.MinValue) none = true;
                        else { lo = Math.Max(lo, s.Lo); hi = Math.Min(hi, s.Hi); }
                    }
                    if (down == 0) hi -= Rough;
                    if (none || lo > hi) break; // (and none under it either)
                    if (down == 0) { TopLo[c] = (short)lo; TopHi[c] = (short)hi; }
                    else { LowLo[c] = (short)lo; LowHi[c] = (short)hi; }
                }
            }
        });
    }

    /// <summary>Each cell's spans worked out from the hearts at its middle (no landscape: the ground as they leave it).</summary>
    private void FromHearts(ulong seed, (int X, int Z) landmass, int bx0, int bz0)
    {
        int nx = Nx, nz = Nz;
        short[] topLo = TopLo, topHi = TopHi, lowLo = LowLo, lowHi = LowHi;
        const int perChunk = 32 / Cell;
        var generators = new ThreadLocal<HeartWorldGenerator>(() => new HeartWorldGenerator(seed));
        Parallel.For(0, (nz + perChunk - 1) / perChunk, cz =>
        {
            var gen = generators.Value!;
            Span<(short Lo, short Hi)> spans = stackalloc (short, short)[32];
            for (int i = 0; i < nx; i++)
            for (int j = cz * perChunk; j < Math.Min(nz, (cz + 1) * perChunk); j++)
            {
                int x = bx0 + i * Cell + Cell / 2, z = bz0 + j * Cell + Cell / 2, c = i + nx * j;
                if (HeartGrid.Landmass(seed, x, z) != landmass) continue;
                int k = gen.SpansAt(x, z, spans);
                if (k >= 1) { topLo[c] = spans[k - 1].Lo; topHi[c] = spans[k - 1].Hi; }
                if (k >= 2) { lowLo[c] = spans[k - 2].Lo; lowHi[c] = spans[k - 2].Hi; }
            }
        });
    }

    /// <summary>Each cell's steps (4-neighbour) to the nearest cell where <paramref name="source"/> holds.</summary>
    internal static int[] Distances(int nx, int nz, Func<int, bool> source)
    {
        var d = new int[nx * nz];
        var q = new Queue<int>();
        for (int c = 0; c < d.Length; c++)
            if (source(c)) q.Enqueue(c);
            else d[c] = int.MaxValue;
        while (q.TryDequeue(out int c))
        {
            int i = c % nx, j = c / nx;
            void Visit(int e) { if (d[e] == int.MaxValue) { d[e] = d[c] + 1; q.Enqueue(e); } }
            if (i > 0) Visit(c - 1);
            if (i < nx - 1) Visit(c + 1);
            if (j > 0) Visit(c - nx);
            if (j < nz - 1) Visit(c + nx);
        }
        return d;
    }
}
