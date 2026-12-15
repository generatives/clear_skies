using System.Globalization;
using ClearSkies.Game.Generation;

namespace ClearSkies.Game.Startup;

/// <summary>The command line, read once. Which game it starts: <see cref="JoinAddress"/> joins someone else's,
/// <see cref="HostPort"/> hosts one others can join, and neither plays alone.</summary>
public sealed record LaunchOptions
{
    /// <summary>--name: who the local player is (players are known by name). This machine's user name by default; a
    /// second instance on one machine with another name is another player.</summary>
    public string PlayerName { get; init; } = Environment.UserName;

    /// <summary>--join address[:port] (port 7777 by default).</summary>
    public string? JoinAddress { get; init; }

    /// <summary>--host port.</summary>
    public int? HostPort { get; init; }

    /// <summary>--world: the save, Saves/Worlds/&lt;name&gt;.db.</summary>
    public string WorldName { get; init; } = "Default";

    /// <summary>--seed: a new world's seed (after that, the save's).</summary>
    public ulong NewWorldSeed { get; init; } = 1337;

    /// <summary>--fps N: vsync off, at most N frames a second, so a window in the background doesn't slow down (for
    /// playing a host and a client side by side).</summary>
    public int? FrameRateCap { get; init; }

    /// <summary>--camera x,y,z[,yaw,pitch]: start the camera here instead of at the spawn, e.g. to reproduce a view for
    /// a screenshot.</summary>
    public float[]? Camera { get; init; }

    /// <summary>--light-budget-mb N: how much GPU light storage the loaded world may use (3 KB per 8³ brick of surface).
    /// Chunks load closest-first until it's spent; only surfaces use it, so solid stone inside an island is nearly free.
    /// Lower it for a software renderer whose small max buffer size can't hold it (the store also shrinks it to fit).</summary>
    public int LightBudgetMb { get; init; } = 512;

    /// <summary>--view-distance N: how far out (in blocks, horizontally) islands stream, if the budget reaches. The GPU's
    /// world index covers it both ways at 2 bytes per chunk position (~48 MB at 10000).
    /// 2000 by default; headless, 256 (only what colliders need).</summary>
    public float ViewDistance { get; init; } = 2000f;

    /// <summary>--lighting minimal|low|medium|high: the lighting quality preset to start on (the GPU Lighting panel
    /// has the same buttons). Medium by default; lower for older GPUs.</summary>
    public string? LightingPreset { get; init; }

    /// <summary>--checker-bounce N: each surface voxel fires only 1/N of the bounce and AO rays (1, 2 or 4), neighbours
    /// firing the rest, overriding the preset's. Also in the GPU Lighting panel.</summary>
    public int? CheckerBounce { get; init; }

    /// <summary>--msaa 4: multisample anti-aliasing, 4 samples per pixel (smooths the edges of geometry, such as the
    /// thin terrace steps on distant slopes); 1 or absent: off.</summary>
    public int Msaa { get; init; } = 1;

    /// <summary>--lod-levels N: distant terrain drawn coarse in N levels past full detail, which then loads only to 512
    /// blocks: 2 (by default) to 1024 and 2048 blocks; 1, to 2048. --no-lod (0): full detail as far as the view.
    /// --lod B: how far the coarsest level reaches (blocks, at most 4096). The Distant Terrain panel changes them all.</summary>
    public int LodLevels { get; init; } = 2;
    public float? LodDistance { get; init; }

    /// <summary>--headless: no window, GPU, input or UI; just the simulation and the network, on a timer. Hosting, it's a
    /// dedicated server (no player of its own); joining, a player that stands where it spawns (a bot, for testing).
    /// </summary>
    public bool Headless { get; init; }

    /// <summary>--piece-width W, --piece-height H, --column-depth D: how wide and tall pieces of land are, and how deep
    /// under the surface they go, in blocks (see HeartGrid.SetPieceSize).</summary>
    public float PieceWidth { get; init; } = ClearSkies.Game.Generation.HeartGrid.DefaultPieceWidth;
    public float PieceHeight { get; init; } = ClearSkies.Game.Generation.HeartGrid.DefaultPieceHeight;
    public float ColumnDepth { get; init; } = ClearSkies.Game.Generation.HeartGrid.DefaultColumnDepth;

    /// <summary>--terrain name=value,...: how landmasses are worn and watered (see LandscapeSettings), e.g.
    /// --terrain creep=1e-5,erode-hours=2 or --terrain off. A world's chunks already saved keep their old ground: try
    /// settings out in a new --world.</summary>
    public LandscapeSettings Terrain { get; init; } = new();

    /// <summary>--ruins name=value,...: ruins under the islands (see RuinWorldSettings), e.g. --ruins population=5000 or
    /// --ruins off. Like --terrain, a world's chunks already saved keep what they had.</summary>
    public ClearSkies.Game.Ruins.RuinWorldSettings Ruins { get; init; } = new();

    /// <summary>--flight-test: fly once the world has loaded, then quit.</summary>
    public bool FlightTest { get; init; }

    public static LaunchOptions Parse(string[] args)
    {
        string? Value(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        bool headless = args.Contains("--headless");
        var o = new LaunchOptions { Headless = headless, ViewDistance = headless ? 256f : 2000f };
        if (Value("--name") is { Length: > 0 } name) o = o with { PlayerName = name };
        if (Value("--join") is { Length: > 0 } join) o = o with { JoinAddress = join };
        if (Value("--host") is { } port) o = o with { HostPort = int.Parse(port, CultureInfo.InvariantCulture) };
        if (Value("--world") is { Length: > 0 } world) o = o with { WorldName = world };
        if (ulong.TryParse(Value("--seed"), out var seed)) o = o with { NewWorldSeed = seed };
        if (int.TryParse(Value("--fps"), out int fps) && fps > 0) o = o with { FrameRateCap = fps };
        if (Value("--camera") is { } camera)
            o = o with { Camera = camera.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray() };
        if (Value("--light-budget-mb") is { } budget) o = o with { LightBudgetMb = int.Parse(budget, CultureInfo.InvariantCulture) };
        if (Value("--lighting") is { Length: > 0 } lighting) o = o with { LightingPreset = lighting };
        if (int.TryParse(Value("--checker-bounce"), out int checker)) o = o with { CheckerBounce = checker };
        if (int.TryParse(Value("--msaa"), out int msaa)) o = o with { Msaa = msaa };
        if (int.TryParse(Value("--lod-levels"), out int levels)) o = o with { LodLevels = System.Math.Clamp(levels, 0, 2) };
        if (float.TryParse(Value("--lod"), NumberStyles.Float, CultureInfo.InvariantCulture, out float lod)) o = o with { LodDistance = lod };
        if (args.Contains("--no-lod")) o = o with { LodLevels = 0 };
        if (Value("--piece-width") is { } width) o = o with { PieceWidth = float.Parse(width, CultureInfo.InvariantCulture) };
        if (Value("--piece-height") is { } height) o = o with { PieceHeight = float.Parse(height, CultureInfo.InvariantCulture) };
        if (Value("--column-depth") is { } depth) o = o with { ColumnDepth = float.Parse(depth, CultureInfo.InvariantCulture) };
        if (Value("--terrain") is { } terrain) o = o with { Terrain = LandscapeSettings.Parse(terrain) };
        if (Value("--ruins") is { } ruins) o = o with { Ruins = ClearSkies.Game.Ruins.RuinWorldSettings.Parse(ruins) };
        if (Value("--view-distance") is { } view) o = o with { ViewDistance = float.Parse(view, CultureInfo.InvariantCulture) };
        return o with { FlightTest = args.Contains("--flight-test") };
    }
}
