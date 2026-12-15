using ClearSkies.Game.Generation;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace ClearSkies.Game.Ruins.Grammar;

/// <summary>Whether a node may have its own way in from the surface.</summary>
public enum EntranceRule { No, Maybe, Yes }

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

/// <summary>
/// One child entry of a rule. A flexible type gets a <see cref="Share"/> of the parent's area (split evenly among its
/// <see cref="Count"/> copies, a random number in range); the grammar makes those children itself. A fixed-size type is
/// a request the parent's style fills while laying it out: with <see cref="Fill"/>, as many as fit in that fraction of
/// the parent's area (at least Count.Min, at most Count.Max); without, Count copies.
/// </summary>
public sealed record RuleChild(NodeType Type, float Share, float Fill, IntRange Count)
{
    public bool IsFixedSize => Type.Size != null;
}

/// <summary>A way to expand a type: its children.</summary>
public sealed class Rule(NodeType type)
{
    public NodeType Type { get; } = type;
    public float Weight { get; internal set; } = 1;
    /// <summary>Population range it applies to (either end open), or null for any.</summary>
    public (long? Min, long? Max)? Population { get; internal set; }
    public List<RuleChild> Children { get; } = new();

    public bool Applies(long population) =>
        Population is not { } p || ((p.Min is not { } lo || population >= lo) && (p.Max is not { } hi || population < hi));
}

/// <summary>
/// The ruin grammar: node types and the rules that expand them, read from a YAML rules file (Resources/Ruins/rules.yaml;
/// its header describes the format). <see cref="Expand"/> grows a settlement's tree from it as far as the grammar alone
/// decides (flexible children); layout fills each node's fixed-size requests and grows those with <see cref="Place"/>.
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
                var child = TypeNamed(c.Type, where);
                string what = $"{where}: {child.Name}";
                if (child.Size == null)
                {
                    if (c.Fill != null) throw new FormatException($"Ruin rules: {what}: fill is for fixed-size types; use share");
                    if (c.Share is not > 0f and <= 1f) throw new FormatException($"Ruin rules: {what}: a flexible type needs a share in (0, 1]");
                }
                else
                {
                    if (c.Share != 0f) throw new FormatException($"Ruin rules: {what}: share is for flexible types; use fill or count");
                    if (c.Fill is { } f && f is not > 0f and <= 1f) throw new FormatException($"Ruin rules: {what}: fill {f} isn't in (0, 1]");
                }
                var count = c.Count != null ? Range(c.Count, $"{what}: count")
                    : c.Fill != null ? new IntRange(1, int.MaxValue) : new IntRange(1, 1);
                if (count.Min < 0 || count.Max < 1) throw new FormatException($"Ruin rules: {what}: count {count}");
                rule.Children.Add(new RuleChild(child, c.Share, c.Fill ?? 0f, count));
            }
            if (rule.Children.Sum(c => c.Share + c.Fill) > 1.001f) throw new FormatException($"Ruin rules: {where}: shares and fills add up to over 1");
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

    /// <summary>The least area a rule needs: each flexible child's least copies at its least area within its share,
    /// and room for every fixed-size child's least copies (within its fill, if it has one).</summary>
    private static long NeedOf(Rule r, Func<NodeType, long> min)
    {
        long flexible = 0, fixedSize = 0;
        foreach (var c in r.Children)
            if (!c.IsFixedSize) flexible = Math.Max(flexible, (long)Math.Ceiling(c.Count.Min * min(c.Type) / c.Share));
            else fixedSize += (long)Math.Ceiling(c.Count.Min * min(c.Type) / (c.Fill > 0 ? c.Fill : 1f));
        return Math.Max(flexible, fixedSize);
    }

    private static IntRange Range(List<int>? v, string where) =>
        v is { Count: 2 } && v[0] <= v[1] ? new IntRange(v[0], v[1]) : throw new FormatException($"Ruin rules: {where} needs [min, max]");

    /// <summary>
    /// A settlement's tree for <paramref name="population"/> people on <paramref name="land"/> blocks² (its area can't
    /// be more), as far as the grammar alone decides: each node picks a rule (by weight among those that apply and fit
    /// its area) and makes its flexible children, splitting its area by share. Fixed-size children are left as the
    /// node's requests, for layout to place (see <see cref="Place"/>). The same seed gives the same tree.
    /// </summary>
    public RuinNode Expand(ulong seed, long population, long land)
    {
        var root = new RuinNode(Root, null, 0, seed, land, population);
        if (Root.AreaPerPerson is { } app) root.Area = Math.Min(land, (long)(population * app));
        Grow(root);
        return root;
    }

    /// <summary>A fixed-size child that layout placed for <paramref name="request"/> (one of the parent's requests), in a
    /// box <paramref name="w"/> by <paramref name="d"/> blocks: added to the parent and grown in turn.</summary>
    public RuinNode Place(RuinNode parent, RuleChild request, int w, int d)
    {
        int index = parent.Children.Count;
        var child = new RuinNode(request.Type, parent, index, Mix(parent.Seed, (ulong)index), (long)w * d, parent.Population);
        parent.Children.Add(child);
        Grow(child);
        return child;
    }

    private void Grow(RuinNode node)
    {
        var type = node.Type;
        if (type.IsRoom) return;
        var rng = new SplitMix64Rng(node.Seed ^ 0x5EED_0F_7A1E5UL);
        var fits = type.Rules.Where(r => r.Applies(node.Population) && NeedOf(r, t => t.MinArea) <= node.Area).ToList();
        if (fits.Count == 0) return; // (too small for any: left as one room)
        float pick = rng.NextFloat01() * fits.Sum(r => r.Weight);
        var rule = fits[^1];
        foreach (var r in fits)
            if ((pick -= r.Weight) < 0) { rule = r; break; }
        node.Rule = rule;

        foreach (var c in rule.Children)
        {
            if (c.IsFixedSize) { node.Requests.Add(c); continue; }
            // A random number of copies (no more than fit at their least area), sharing the share evenly.
            double share = node.Area * (double)c.Share;
            int most = (int)Math.Min(c.Count.Max, share / Math.Max(1, c.Type.MinArea));
            int n = Math.Max(c.Count.Min, Math.Min(most, c.Count.Min + (int)(rng.NextFloat01() * (c.Count.Max - c.Count.Min + 1))));
            for (int k = 0; k < n; k++)
            {
                int index = node.Children.Count;
                var child = new RuinNode(c.Type, node, index, Mix(node.Seed, (ulong)index), (long)Math.Round(share / n), node.Population);
                if (c.Type.AreaPerPerson is { } app) child.Area = Math.Min(child.Area, (long)(node.Population * app));
                node.Children.Add(child);
            }
        }
        foreach (var child in node.Children) Grow(child);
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
    }
    private sealed class WhenDto
    {
        public List<long?>? Population { get; set; }
    }
    private sealed class ChildDto
    {
        public string? Type { get; set; }
        public float Share { get; set; }
        public float? Fill { get; set; }
        public List<int>? Count { get; set; }
    }
}
