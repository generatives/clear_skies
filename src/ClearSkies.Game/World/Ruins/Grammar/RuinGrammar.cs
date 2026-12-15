using ClearSkies.Game.Generation;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace ClearSkies.Game.Ruins.Grammar;

/// <summary>Whether a node may have its own way in from the surface.</summary>
public enum EntranceRule { No, Maybe, Yes }

/// <summary>How many passages a link asks for: several, one or two, or exactly one (the only way through).</summary>
public enum LinkStrength { Dense, Sparse, Single }

/// <summary>A range of whole numbers, both ends included.</summary>
public readonly record struct IntRange(int Min, int Max)
{
    public int Mid => (Min + Max) / 2;
}

/// <summary>A fixed-size type's box: ranges of width, depth and height in blocks. Its parent's style picks the box.</summary>
public sealed record BoxSize(IntRange W, IntRange D, IntRange H)
{
    public long MinArea => (long)W.Min * D.Min;
    public long MidArea => (long)W.Mid * D.Mid;
}

/// <summary>A node type (see the rules file): its style, size, density and rules.</summary>
public sealed class NodeType(string name)
{
    public string Name { get; } = name;
    /// <summary>The style that places its children; null to use its parent's.</summary>
    public string? Style { get; internal set; }
    /// <summary>Its box size ranges, for a fixed-size type; null for a flexible one (sized by its parent's share).</summary>
    public BoxSize? Size { get; internal set; }
    /// <summary>Blocks² per person, for a settlement type: its area is its population's need, capped by what it's given.</summary>
    public float? AreaPerPerson { get; internal set; }
    public EntranceRule Entrance { get; internal set; }
    public List<Rule> Rules { get; } = new();
    /// <summary>No rules: a room, carved empty.</summary>
    public bool IsRoom => Rules.Count == 0;
    /// <summary>The least area (blocks²) any of its rules needs, or its box's least area if that's more.</summary>
    public long MinArea { get; internal set; }

    public override string ToString() => Name;
}

/// <summary>One child entry of a rule: its type, its share of the parent's area, and how many copies.</summary>
public sealed record RuleChild(NodeType Type, float Share, IntRange Count);

/// <summary>A link between two of a rule's children (indices into its Children), to every copy of each; one from a
/// child to itself joins whichever of its copies end up side by side (layout decides which).</summary>
public sealed record RuleLink(int A, int B, LinkStrength Strength);

/// <summary>A way to expand a type: its children, their links, and which child takes over the parent's outside links.</summary>
public sealed class Rule(NodeType type)
{
    public NodeType Type { get; } = type;
    public float Weight { get; internal set; } = 1;
    /// <summary>Population range it applies to (either end open), or null for any.</summary>
    public (long? Min, long? Max)? Population { get; internal set; }
    public List<RuleChild> Children { get; } = new();
    public List<RuleLink> Links { get; } = new();
    public int Inherit { get; internal set; }

    public bool Applies(long population) =>
        Population is not { } p || ((p.Min is not { } lo || population >= lo) && (p.Max is not { } hi || population < hi));
}

/// <summary>
/// The ruin grammar: node types and the rules that expand them, read from a YAML rules file (Resources/Ruins/rules.yaml;
/// its header describes the format). <see cref="Expand"/> grows a settlement's whole tree from it.
/// </summary>
public sealed class RuinGrammar
{
    public IReadOnlyDictionary<string, NodeType> Types => _types;
    public NodeType Root { get; }
    private readonly Dictionary<string, NodeType> _types;

    private RuinGrammar(Dictionary<string, NodeType> types, NodeType root)
    {
        _types = types;
        Root = root;
    }

    /// <summary>The game's rules (Resources/Ruins/rules.yaml beside the program).</summary>
    public static RuinGrammar LoadDefault() => Load(File.ReadAllText(DefaultPath));

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "Resources", "Ruins", "rules.yaml");

    /// <summary>Reads rules from YAML text; throws FormatException naming what's wrong.</summary>
    public static RuinGrammar Load(string yaml)
    {
        var file = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build()
            .Deserialize<FileDto>(yaml) ?? throw new FormatException("Ruin rules: empty file");
        var types = new Dictionary<string, NodeType>();
        foreach (var (name, dto) in file.Types)
        {
            var t = new NodeType(name) { Style = dto?.Style, AreaPerPerson = dto?.AreaPerPerson };
            t.Entrance = (dto?.Entrance?.ToLowerInvariant()) switch
            {
                null or "no" => EntranceRule.No,
                "maybe" => EntranceRule.Maybe,
                "yes" => EntranceRule.Yes,
                var e => throw new FormatException($"Ruin rules: {name}: entrance '{e}' isn't yes, maybe or no"),
            };
            if (dto?.Size is { } s)
                t.Size = new BoxSize(Range(s.W, $"{name}.size.w"), Range(s.D, $"{name}.size.d"), Range(s.H, $"{name}.size.h"));
            types.Add(name, t);
        }

        NodeType TypeNamed(string? n, string where) =>
            n != null && types.TryGetValue(n, out var t) ? t : throw new FormatException($"Ruin rules: {where}: no type '{n}'");
        foreach (var (dto, k) in file.Rules.Select((r, k) => (r, k)))
        {
            var type = TypeNamed(dto.Type, $"rule {k + 1}");
            string where = $"rule {k + 1} ({type.Name})";
            var rule = new Rule(type) { Weight = dto.Weight ?? 1 };
            if (dto.When?.Population is { } pop)
            {
                if (pop.Count != 2) throw new FormatException($"Ruin rules: {where}: population needs [min, max]");
                rule.Population = (pop[0], pop[1]);
            }
            if (dto.Children == null || dto.Children.Count == 0) throw new FormatException($"Ruin rules: {where}: no children");
            foreach (var c in dto.Children)
            {
                var count = c.Count == null ? new IntRange(1, 1) : Range(c.Count, $"{where}: count");
                if (count.Min < 0 || count.Max < 1) throw new FormatException($"Ruin rules: {where}: count {count}");
                if (c.Share is not > 0f and <= 1f) throw new FormatException($"Ruin rules: {where}: share {c.Share}");
                rule.Children.Add(new RuleChild(TypeNamed(c.Type, where), c.Share, count));
            }
            if (rule.Children.Sum(c => c.Share) > 1.001f) throw new FormatException($"Ruin rules: {where}: shares add up to over 1");
            int ChildNamed(string n)
            {
                int i = rule.Children.FindIndex(c => c.Type.Name == n);
                return i >= 0 ? i : throw new FormatException($"Ruin rules: {where}: no child '{n}'");
            }
            foreach (var l in dto.Links ?? new())
            {
                if (l.Count != 3) throw new FormatException($"Ruin rules: {where}: a link is [a, b, strength]");
                var strength = Enum.TryParse<LinkStrength>(l[2], true, out var st) ? st
                    : throw new FormatException($"Ruin rules: {where}: link strength '{l[2]}' isn't dense, sparse or single");
                rule.Links.Add(new RuleLink(ChildNamed(l[0]), ChildNamed(l[1]), strength));
            }
            rule.Inherit = dto.Inherit == null ? 0 : ChildNamed(dto.Inherit);
            type.Rules.Add(rule);
        }

        // Least areas, children first (a type can't contain itself).
        var state = new Dictionary<NodeType, int>();
        long Min(NodeType t)
        {
            switch (state.GetValueOrDefault(t))
            {
                case 2: return t.MinArea;
                case 1: throw new FormatException($"Ruin rules: {t.Name} contains itself");
            }
            state[t] = 1;
            long rules = t.IsRoom ? 0 : t.Rules.Min(r => NeedOf(r, Min));
            t.MinArea = Math.Max(rules, t.Size?.MinArea ?? 0);
            state[t] = 2;
            return t.MinArea;
        }
        foreach (var t in types.Values) Min(t);
        var root = file.Root != null && types.TryGetValue(file.Root, out var r) ? r
            : throw new FormatException($"Ruin rules: root '{file.Root}' isn't a type");
        return new RuinGrammar(types, root);
    }

    /// <summary>The least area a rule needs: each child's least copies at its least area within its share.</summary>
    private static long NeedOf(Rule r, Func<NodeType, long> min) =>
        r.Children.Max(c => (long)Math.Ceiling(c.Count.Min * min(c.Type) / c.Share));

    private static IntRange Range(List<int>? v, string where) =>
        v is { Count: 2 } && v[0] <= v[1] ? new IntRange(v[0], v[1]) : throw new FormatException($"Ruin rules: {where} needs [min, max]");

    /// <summary>
    /// A settlement's whole tree for <paramref name="population"/> people on <paramref name="land"/> blocks² (its area
    /// can't be more): from the root type down to rooms. Each node picks a rule (by weight among those that apply and
    /// fit its area), splits its area among the children by share, and repeats a counted child as many times as fit.
    /// The same seed gives the same tree.
    /// </summary>
    public RuinNode Expand(ulong seed, long population, long land)
    {
        var root = new RuinNode(Root, null, 0, seed, land);
        Grow(root, population);
        return root;
    }

    private void Grow(RuinNode node, long population)
    {
        var type = node.Type;
        if (type.AreaPerPerson is { } app) node.Area = Math.Min(node.Area, (long)(population * app));
        if (type.Size is { } size) node.Area = size.MidArea; // (the parent's style picks its box; expanded for a typical one)
        if (type.IsRoom) return;

        var rng = new SplitMix64Rng(node.Seed ^ 0x5EED_0F_7A1E5UL);
        var fits = type.Rules.Where(r => r.Applies(population) && NeedOf(r, t => t.MinArea) <= node.Area).ToList();
        if (fits.Count == 0) return; // (too small for any: left as one room)
        float pick = rng.NextFloat01() * fits.Sum(r => r.Weight);
        var rule = fits[^1];
        foreach (var r in fits)
            if ((pick -= r.Weight) < 0) { rule = r; break; }
        node.Rule = rule;

        // Children: each entry's copies, then links between every copy of each linked pair.
        var copies = new List<(int First, int N)>();
        foreach (var c in rule.Children)
        {
            double share = node.Area * (double)c.Share;
            double each = c.Type.Size?.MidArea ?? Math.Max(1, c.Type.MinArea);
            // A fixed-size child: as many as fit its share. A flexible one: a random number, each at least its least area.
            int n = c.Count.Min == c.Count.Max ? c.Count.Min
                : c.Type.Size != null ? Math.Clamp((int)(share / each), c.Count.Min, c.Count.Max)
                : Math.Clamp(c.Count.Min + (int)(rng.NextFloat01() * (c.Count.Max - c.Count.Min + 1)), c.Count.Min,
                    Math.Max(c.Count.Min, (int)Math.Min(c.Count.Max, share / each)));
            copies.Add((node.Children.Count, n));
            for (int k = 0; k < n; k++)
            {
                int index = node.Children.Count;
                node.Children.Add(new RuinNode(c.Type, node, index, Mix(node.Seed, (ulong)index), (long)Math.Round(share / Math.Max(1, n))));
            }
        }
        foreach (var l in rule.Links)
        {
            if (l.A == l.B) { node.NeighbourLinks.Add((copies[l.A].First, copies[l.A].N, l.Strength)); continue; }
            for (int a = 0; a < copies[l.A].N; a++)
            for (int b = 0; b < copies[l.B].N; b++)
                node.Links.Add(new RuinLink(copies[l.A].First + a, copies[l.B].First + b, l.Strength));
        }
        node.Inherit = copies[rule.Inherit].N > 0 ? copies[rule.Inherit].First : -1;

        foreach (var child in node.Children) Grow(child, population);
    }

    private static ulong Mix(ulong seed, ulong k)
    {
        ulong z = seed + 0x9E3779B97F4A7C15UL * (k + 1);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    // YAML shapes.
    private sealed class FileDto
    {
        public string? Root { get; set; }
        public Dictionary<string, TypeDto?> Types { get; set; } = new();
        public List<RuleDto> Rules { get; set; } = new();
    }
    private sealed class TypeDto
    {
        public string? Style { get; set; }
        public SizeDto? Size { get; set; }
        public float? AreaPerPerson { get; set; }
        public string? Entrance { get; set; }
    }
    private sealed class SizeDto
    {
        public List<int>? W { get; set; }
        public List<int>? D { get; set; }
        public List<int>? H { get; set; }
    }
    private sealed class RuleDto
    {
        public string? Type { get; set; }
        public WhenDto? When { get; set; }
        public float? Weight { get; set; }
        public List<ChildDto>? Children { get; set; }
        public List<List<string>>? Links { get; set; }
        public string? Inherit { get; set; }
    }
    private sealed class WhenDto
    {
        public List<long?>? Population { get; set; }
    }
    private sealed class ChildDto
    {
        public string? Type { get; set; }
        public float Share { get; set; }
        public List<int>? Count { get; set; }
    }
}
