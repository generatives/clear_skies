using System.Diagnostics;
using ClearSkies.Game.Ruins.Grammar;
using ClearSkies.Game.Ruins.Layout;

/// <summary>--grammar: expands the ruin grammar once and prints the tree, node counts by type and timing.</summary>
static class GrammarReport
{
    public static int Run(string? rulesPath, ulong seed, long population, bool full)
    {
        var sw = Stopwatch.StartNew();
        string path = rulesPath ?? RuinGrammar.DefaultPath;
        var grammar = RuinGrammar.Load(File.ReadAllText(path));
        TreeLayout.CheckStyles(grammar);
        var loaded = sw.Elapsed;
        sw.Restart();
        var root = grammar.Expand(seed, population);
        var expanded = sw.Elapsed;

        Console.WriteLine($"Rules {path}: {grammar.Types.Count} types, {grammar.Types.Values.Sum(t => t.Rules.Count)} rules, loaded in {loaded.TotalMilliseconds:0.0} ms");
        Console.WriteLine($"Seed {seed}, population {population:N0}: needs about {TreeLayout.CellsFor(root) * RuinSpace.Cell * RuinSpace.Cell / 1e6:0.00} M blocks² of rock");
        Console.WriteLine();
        Console.Write(root.Describe(full));
        Console.WriteLine();
        var nodes = root.All().ToList();
        Console.WriteLine($"{nodes.Count:N0} nodes ({nodes.Count(n => n.Type.Size != null):N0} boxes for layout to place), expanded in {expanded.TotalMilliseconds:0.0} ms");
        foreach (var g in nodes.GroupBy(n => n.Type.Name).OrderByDescending(g => g.Count()))
            Console.WriteLine($"  {g.Key,-14} {g.Count(),8:N0}");
        return 0;
    }
}
