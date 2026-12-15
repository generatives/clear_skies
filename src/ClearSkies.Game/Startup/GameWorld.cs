using ClearSkies.Engine.Commands;
using ClearSkies.Engine.Commands.Handlers;
using ClearSkies.Engine.Core;
using ClearSkies.Engine.ECS;
using ClearSkies.Engine.Entities;
using ClearSkies.Engine.Persistence;
using ClearSkies.Engine.Voxels;
using ClearSkies.Engine.Weather;
using ClearSkies.Game.Generation;
using ClearSkies.Net.Session;
using ClearSkies.Net.Sync;
using Silk.NET.Maths;

namespace ClearSkies.Game.Startup;

/// <summary>
/// What every game runs, whichever way it started: this machine's session, the entity registry and command system,
/// the static world streamed around the view, and the systems several places in a game's schedule share (the
/// hierarchy and interpolation run in the tick and the frame; block actions, flight and remote bodies have debug panels
/// and UI reading them). Built from a seed (the save's, or the host's), where edited terrain chunks come from (the Host), and
/// what limits how much of the world loads. Nothing here draws or reads input: that's the <see cref="GameView"/>'s, in
/// a game that has one. Each game schedules the systems itself, in order.
/// </summary>
public sealed class GameWorld
{
    /// <summary>The islands stream from layer -7 (layers -15..48, blocks -480..1568: HeartGrid's WorldBottom..WorldTop).</summary>
    private const int MinChunkY = -7;

    /// <param name="budget">What limits how much of the world loads.</param>
    /// <param name="chunkPreparer">Work on each loaded chunk as it loads (the view's packing for the GPU).</param>
    /// <param name="playerModel">What other players are drawn as, in a game that draws them.</param>
    public GameWorld(EngineHost host, LaunchOptions options, Session session, ulong seed, IChunkStore chunkStore,
                     IChunkBudget budget, IChunkPreparer? chunkPreparer = null, PlayerModel? playerModel = null)
    {
        Host = host;
        Options = options;
        Session = session;
        Seed = seed;
        Registry = new EntityRegistry(host.World);
        Commands = new CommandSystem(session, Registry, () => host.Clock.Tick);

        // The static world is a volume like any other, with an identity Transform (set by ChunkVolume), and a reserved
        // entity ID.
        var staticEntity = host.World.CreateEntity();
        StaticVolume = new ChunkVolume(staticEntity, host.World) { MeshIgnoresNeighbours = true };
        staticEntity.Set(new ChunkGrid { Volume = StaticVolume });
        staticEntity.Set(EntityRegistry.WorldVolume);
        staticEntity.Set(session.OwnerFor(PeerId.Host));
        staticEntity.Set<Rendered>();

        Selection = new GridSelection(host.World);
        Blocks = new BlockEntities(host.World, Registry);
        GameCommands.RegisterAll(Commands, host.World, session, Blocks, EditLimits, Registry, host.Physics, Selection, playerModel);

        // Islands cut out of a continental terrain around island hearts (see HeartWorldGenerator), streamed around the
        // view as far as the budget reaches.
        ChunkPipeline = new ChunkPipelineSystem(host.World); // where chunks are made, after streaming wants them
        var ground = new GroundCache(); // every worker's generator shares what's worked out of the ground
        // Worn and watered landmass by landmass, as each is first reached (see Landscape).
        var landscape = Landscape = options.Terrain.Enabled ? new Landscape(seed, options.Terrain) : null;
        // Ruins under the islands, landmass by landmass as each is first reached (see RuinWorld).
        var ruins = options.Ruins.Enabled ? new ClearSkies.Game.Ruins.RuinWorld(seed, options.Ruins, landscape) : null;
        ChunkLoad = new ChunkLoadSystem(host.World, StaticVolume, budget, ChunkPipeline.Pipeline, () => new HeartWorldGenerator(seed, ground, landscape, ruins),
                                        options.ViewDistance, MinChunkY, chunkStore, chunkPreparer);
        ((EditVoxelsHandler)Commands.HandlerFor(CommandIds.EditVoxels)!).Terrain = ChunkLoad; // edits to the world ask it what's there
        ColliderStages.Add(ChunkPipeline, host.Physics); // terrain colliders, in the chunk pipeline

        Interpolation = new TickInterpolationSystem(host.World, host.Time);
        Hierarchy = new HierarchyTransformSystem(host.World);
        PhysicsBody = new PhysicsBodySystem(host.World, host.Physics, ChunkPipeline);
        BlockActions = new BlockActionSystem(host.World, Commands, EditLimits, Selection);
        Flight = new AirshipFlightSystem(host.World, host.Physics);
        // Wind runs on the shared tick clock (clock sync lines a client's up with the host's), so every machine computes
        // the same wind from the seed alone.
        Wind = new WindField(seed, host.Clock, StaticVolume);
        AirShapes = new AirshipResistanceSystem(host.World, host.Physics);
        AirResistance = new AirResistanceSystem(host.World, host.Physics, Wind);
        RemoteBodies = new RemoteBodySystem(host.World, Registry, host.Clock);
        WaterFlow = new WaterFlowSystem(StaticVolume, Commands);
        GameReplication.Register(Replicated);
    }

    public EngineHost Host { get; }
    public LaunchOptions Options { get; }
    public Session Session { get; }
    public ulong Seed { get; }
    /// <summary>The worn and watered landmasses (see <see cref="Generation.Landscape"/>), or null with --terrain off.</summary>
    public Landscape? Landscape { get; }
    public EntityRegistry Registry { get; }
    public CommandSystem Commands { get; }
    public ChunkVolume StaticVolume { get; }
    public GridSelection Selection { get; }
    public BlockEntities Blocks { get; }
    public EditLimits EditLimits { get; } = new();
    public ChunkLoadSystem ChunkLoad { get; }
    public ChunkPipelineSystem ChunkPipeline { get; }

    /// <summary>Records each tick's poses (in the tick), and draws between the last two (in the frame).</summary>
    public TickInterpolationSystem Interpolation { get; }

    /// <summary>Parents' Transforms to their children's: after the network, after the physics step, and in the frame.</summary>
    public HierarchyTransformSystem Hierarchy { get; }

    public PhysicsBodySystem PhysicsBody { get; }
    public BlockActionSystem BlockActions { get; }
    public AirshipFlightSystem Flight { get; }

    /// <summary>The world's wind, from the seed and the shared tick clock.</summary>
    public WindField Wind { get; }

    /// <summary>Works out each ship's drag entries from its blocks whenever it's edited.</summary>
    public AirshipResistanceSystem AirShapes { get; }

    /// <summary>Drag from each ship's and player's velocity relative to the wind, before the physics step.</summary>
    public AirResistanceSystem AirResistance { get; }

    /// <summary>The world's water, flowing on the authority.</summary>
    public WaterFlowSystem WaterFlow { get; }

    /// <summary>Bodies owned elsewhere, placed from their snapshots about 100 ms behind.</summary>
    public RemoteBodySystem RemoteBodies { get; }

    /// <summary>The components whose state replicates from the machine with authority over an entity (see
    /// <see cref="GameReplication"/>).</summary>
    public ReplicatedComponents Replicated { get; } = new();

    /// <summary>Whether the terrain around a point has loaded with colliders, so a body there won't fall through it
    /// (each spawn simulated here waits on it, see SpawnQueue).</summary>
    public bool TerrainReadyFor(System.Numerics.Vector3 p) =>
        ChunkLoad.IsTerrainLoaded(new Vector3D<float>(p.X, p.Y, p.Z), 64f) && StaticCollider.ReadyAround(StaticVolume, p, 64f);

    /// <summary>Presence layers (bodies, drawing, terrain interest and colliders). Entities are drawn as far as the
    /// terrain, but no further than the View Volume, past which the Host sends none.</summary>
    public EntityPresenceSystem CreatePresence() =>
        new(Host.World, Session, Options.ViewDistance) { RenderDistanceLimit = ClearSkies.Net.Session.Host.ViewRadius };

    /// <summary>Runs the game until it quits, then stops background work (no chunk still loading while what it loads
    /// into is freed).</summary>
    public void Run()
    {
        Host.Run();
        BackgroundWork.Stop(TimeSpan.FromSeconds(5));
    }
}
