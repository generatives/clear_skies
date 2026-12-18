namespace ClearSkies.Engine.Voxels;

public enum BlockId : byte
{
    Air     = 0,
    Grass   = 1,
    Dirt    = 2,
    Stone   = 3,
    Lamp    = 4,
    Wood    = 5,
    Fan     = 6,
    Buoyant = 7,
    Sand    = 8,
    Water   = 9,
    Snow    = 10,
    Rock    = 11,
    RedLamp   = 12,
    GreenLamp = 13,
    BlueLamp  = 14,
    Lever     = 15,
    SteeringWheel = 16,
    Glass         = 17,

    // Plants and pebbles: crossed billboards (BlockShape.Cross).
    ShortGrass    = 18,
    GrassTuft     = 19,
    GrassBlades   = 20,
    TallGrass     = 21,
    DryGrass      = 22,
    BrownGrass    = 23,
    RedMushroom   = 24,
    BrownMushroom = 25,
    TanMushroom   = 26,
    Pebbles       = 27,
    MossyPebbles  = 28,

    // Trees and cacti.
    Log           = 29,
    Leaves        = 30,
    PineLeaves    = 31,
    Cactus        = 32,

    // Anchoring: an anchor welds its ship to what's next to it while the ship's toggles are on.
    Anchor        = 33,
    Toggle        = 34,

    // Biomes: badlands' red sand and rock, autumn woods' birches.
    RedSand       = 35,
    RedRock       = 36,
    BirchLog      = 37,
    AutumnLeaves  = 38,

    // Glowing crystals set into cave floors and ceilings.
    AmberCrystal  = 39,
    GoldCrystal   = 40,

    // More biomes: tundra's snowy dirt and ice, steppe's gravel, the volcanic wastes' ash and lava (only some of
    // which glows, so a lava pool isn't hundreds of lamps).
    SnowyDirt     = 41,
    Ice           = 42,
    Gravel        = 43,
    Ash           = 44,
    Lava          = 45,
    GlowingLava   = 46,

    // Ruins: the dressed stone walls of the ancient ruins inside landmasses.
    StoneBrick    = 47,

    // Ruin furnishings: what's left of the furniture, stalls and cloth in the ruins' homes and markets.
    Table         = 48,
    Oven          = 49,
    StainedPlanks = 50,
    RedCloth      = 51,
    TanCloth      = 52,
    BlueCloth     = 53,
    GreenCloth    = 54,
}
