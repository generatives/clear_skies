using System.Globalization;
using ClearSkies.Game.Generation;
using ClearSkies.Game.Ruins;

// The ruins tool (see ClearSkies.Game.Ruins):
//
//   dotnet run -c Release --project tools/ClearSkies.Ruins -- --grammar [--rules path.yaml] [--population 2000] [--seed 1337] [--full]
//   ... -- --layout [--rules path.yaml] [--population 2000] [--seed 1337] [--cell 1 -1] [--island 0] [--worn]
//           [--aspect 2] [--gap-cost 8] [--roughness 0.7] [--piece-entrance 40000] [--max-floors 40]
//   ... -- --at x z [--seed 1337] [--population 2000]
//
// --grammar expands the ruin grammar (see ClearSkies.Game.Ruins.Grammar) for a settlement of that population and prints
// its tree (--full: every node, not one of each run of rooms), node counts, the rock it needs and timing.
// --layout builds the ruin (see ClearSkies.Game.Ruins.Layout) on one island of a landmass (with no --cell, the spawn's;
// 0 is the biggest island) and reports timing, districts, reachability and carving cost; --worn samples the ground as
// the game wears it (slow: erosion) and checks none of the ruin shows. RUINS_DEBUG=1 prints any exposed boxes.
// --at lists every ruin the game makes on the landmass (x, z) is on, and where their entrance towers are.

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
ulong seed = 1337;
(int X, int Z)? cell = null;
(float X, float Z)? at = null;
var settings = new RuinSettings();
bool grammar = false, full = false, layout = false, worn = false;
string? rulesPath = null;
int island = 0;
for (int a = 0; a < args.Length; a++)
{
    switch (args[a])
    {
        case "--seed": seed = ulong.Parse(args[++a]); break;
        case "--cell": cell = (int.Parse(args[++a]), int.Parse(args[++a])); break;
        case "--aspect": settings.Aspect = float.Parse(args[++a]); break;
        case "--roughness": settings.Roughness = float.Parse(args[++a]); break;
        case "--gap-cost": settings.GapCost = float.Parse(args[++a]); break;
        case "--piece-entrance": settings.PieceEntranceArea = int.Parse(args[++a]); break;
        case "--population": settings.Population = int.Parse(args[++a]); break;
        case "--max-floors": settings.MaxFloors = int.Parse(args[++a]); break;
        case "--island": island = int.Parse(args[++a]); break;
        case "--grammar": grammar = true; break;
        case "--rules": rulesPath = args[++a]; break;
        case "--full": full = true; break;
        case "--layout": layout = true; break;
        case "--worn": worn = true; break;
        case "--at": at = (float.Parse(args[++a]), float.Parse(args[++a])); break;
        default: Console.Error.WriteLine($"Unknown argument {args[a]}"); return 1;
    }
}
if (grammar) return GrammarReport.Run(rulesPath, seed, settings.Population, full);
if (layout) return LayoutReport.Run(seed, cell ?? HeartGrid.Landmass(seed, 11250f, -6250f), island, settings, rulesPath, worn);
if (at is { } p)
{
    // Every ruin the game makes on the landmass (x, z) is on, and where their entrances are.
    var lm = HeartGrid.Landmass(seed, p.X, p.Z);
    Console.WriteLine($"Seed {seed}: ({p.X}, {p.Z}) is on landmass {lm}");
    var w = new RuinWorld(seed, new RuinWorldSettings { Ruin = settings }, new Landscape(seed, new LandscapeSettings()));
    foreach (var r in w.At(p.X, p.Z))
    {
        var st = r.Site;
        Console.WriteLine($"  island {st.Island}: {st.Floors} floors, y {st.TopY} down to {st.FloorY(st.Floors - 1)}, {st.Nx * RuinSite.Cell} x {st.Nz * RuinSite.Cell} blocks from ({st.X0}, {st.Z0})");
        foreach (var t in r.Towers)
        {
            int x = (t.X0 + t.X1) / 2, z = (t.Z0 + t.Z1) / 2;
            Console.WriteLine($"    entrance tower at ({x}, {z}), ground y {t.Y0 - 1}; {Math.Sqrt((x - p.X) * (x - p.X) + (z - p.Z) * (z - p.Z)):0} blocks away");
        }
    }
    return 0;
}
Console.Error.WriteLine("Give --grammar, --layout or --at (see the top of Program.cs)");
return 1;
