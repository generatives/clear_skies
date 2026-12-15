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
    public long MidArea => (long)W.Mid * D.Mid;
}

/// <summary>A node type (see the rules file): its style, size, who it serves and its rules.</summary>
public sealed class NodeType(string name)
{
    public string Name { get; } = name;
    /// <summary>The style that places its children; null to use its parent's.</summary>
    public string? Style { get; internal set; }
    /// <summary>Its box size ranges, for a fixed-size type; null for a flexible one (sized by what it holds).</summary>
    public BoxSize? Size { get; internal set; }
    /// <summary>How many people one of it serves, for a flexible type its parent makes as many of as its people need.</summary>
    public IntRange? Serves { get; internal set; }
    public EntranceRule Entrance { get; internal set; }
    public List<Rule> Rules { get; } = new();
    /// <summary>No rules: a room, carved empty.</summary>
    public bool IsRoom => Rules.Count == 0;

    public override string ToString() => Name;
}

/// <summary>
/// One child entry of a rule. A flexible type serves some of the parent's people: copies with sizes drawn from
/// <see cref="Serves"/> until all are served (or <see cref="Count"/> copies sharing them evenly). A fixed-size type is
/// placed by the parent's style: one per <see cref="Per"/> people the parent serves, or <see cref="Count"/> copies.
/// </summary>
public sealed record RuleChild(NodeType Type, IntRange? Serves, float Per, IntRange? Count)
{
    public bool IsFixedSize => Type.Size != null;
}

/// <summary>A fixed-size child the node asks its style to place, and exactly how many.</summary>
public sealed record Request(RuleChild Child, int Count)
{
    public NodeType Type => Child.Type;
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
/// its header describes the format). Everything follows from the population: <see cref="Expand"/> splits a
/// settlement's people among districts that serve them, and each district asks for a fixed number of rooms per person
/// it serves (its <see cref="RuinNode.Requests"/>); layout places those and grows them with <see cref="Place"/>.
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
            var t = new NodeType(name) { Style = dto?.Style };
            t.Entrance = (dto?.Entrance?.ToLowerInvariant()) switch
            {
                null or "no" => EntranceRule.No,
                "maybe" => EntranceRule.Maybe,
                "yes" => EntranceRule.Yes,
                var e => throw new FormatException($"Ruin rules: {name}: entrance '{e}' isn't yes, maybe or no"),
            };
            if (dto?.Size is { } s)
                t.Size = new BoxSize(Range(s.W, $"{name}.size.w"), Range(s.D, $"{name}.size.d"), Range(s.H, $"{name}.size.h"));
            if (dto?.Serves is { } sv) t.Serves = People(Range(sv, $"{name}.serves"), name);
            if (t.Size != null && t.Serves != null) throw new FormatException($"Ruin rules: {name}: a fixed-size type can't serve people; give its parent a per");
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
                IntRange? count = c.Count != null ? Range(c.Count, $"{what}: count") : null;
                if (count is { } n && (n.Min < 0 || n.Max < 1)) throw new FormatException($"Ruin rules: {what}: count {n}");
                IntRange? serves = null;
                if (child.Size == null)
                {
                    if (c.Per != null) throw new FormatException($"Ruin rules: {what}: per is for fixed-size types; a flexible type serves people");
                    serves = c.Serves != null ? People(Range(c.Serves, $"{what}: serves"), what) : child.Serves;
                    if (serves != null && count != null) throw new FormatException($"Ruin rules: {what}: give serves or count, not both");
                }
                else
                {
                    if (c.Serves != null) throw new FormatException($"Ruin rules: {what}: serves is for flexible types; use per or count");
                    if (c.Per is { } p && p <= 0) throw new FormatException($"Ruin rules: {what}: per {p} isn't more than 0");
                    if ((c.Per == null) == (count == null)) throw new FormatException($"Ruin rules: {what}: a fixed-size type needs per or count (one of them)");
                }
                rule.Children.Add(new RuleChild(child, serves, c.Per ?? 0, count));
            }
            type.Rules.Add(rule);
        }

        // A type can't contain itself.
        var state = new Dictionary<NodeType, int>();
        void Check(NodeType t)
        {
            switch (state.GetValueOrDefault(t))
            {
                case 2: return;
                case 1: throw new FormatException($"Ruin rules: {t.Name} contains itself");
            }
            state[t] = 1;
            foreach (var r in t.Rules) foreach (var c in r.Children) Check(c.Type);
            state[t] = 2;
        }
        foreach (var t in types.Values) Check(t);
        var root = file.Root != null && types.TryGetValue(file.Root, out var rt) ? rt
            : throw new FormatException($"Ruin rules: root '{file.Root}' isn't a type");
        return new RuinGrammar(types, root);
    }

    private static IntRange Range(List<int>? v, string where) =>
        v is { Count: 2 } && v[0] <= v[1] ? new IntRange(v[0], v[1]) : throw new FormatException($"Ruin rules: {where} needs [min, max]");

    private static IntRange People(IntRange r, string where) =>
        r.Min >= 1 ? r : throw new FormatException($"Ruin rules: {where}: serves {r} must be at least 1 person");

    /// <summary>A settlement's tree for <paramref name="population"/> people: each node picks a rule (by weight among those
    /// that apply), makes its flexible children to serve its people, and works out how many of each fixed-size child
    /// it asks layout for. The same seed gives the same tree.</summary>
    public RuinNode Expand(ulong seed, long population)
    {
        var root = new RuinNode(Root, null, 0, seed, population);
        Grow(root);
        return root;
    }

    /// <summary>A fixed-size child that layout placed for <paramref name="request"/> (one of the parent's), in a box
    /// <paramref name="w"/> by <paramref name="d"/> blocks: added to the parent and grown in turn.</summary>
    public RuinNode Place(RuinNode parent, Request request, int w, int d)
    {
        int index = parent.Children.Count;
        var child = new RuinNode(request.Type, parent, index, Mix(parent.Seed, (ulong)index), parent.Population) { Area = (long)w * d };
        parent.Children.Add(child);
        Grow(child);
        return child;
    }

    private void Grow(RuinNode node)
    {
        var type = node.Type;
        if (type.IsRoom) return;
        var rng = new SplitMix64Rng(node.Seed ^ 0x5EED_0F_7A1E5UL);
        var fits = type.Rules.Where(r => r.Applies(node.Population)).ToList();
        if (fits.Count == 0) return; // (no rule for this many people: left as one room)
        float pick = rng.NextFloat01() * fits.Sum(r => r.Weight);
        var rule = fits[^1];
        foreach (var r in fits)
            if ((pick -= r.Weight) < 0) { rule = r; break; }
        node.Rule = rule;

        foreach (var c in rule.Children)
        {
            if (c.IsFixedSize)
            {
                int n = c.Per > 0 ? (int)Math.Ceiling(node.Population / (double)c.Per) : Draw(ref rng, c.Count!.Value);
                if (n > 0) node.Requests.Add(new Request(c, n));
                continue;
            }
            foreach (long people in Split(node.Population, c, ref rng))
            {
                int index = node.Children.Count;
                node.Children.Add(new RuinNode(c.Type, node, index, Mix(node.Seed, (ulong)index), people));
            }
        }
        foreach (var child in node.Children) Grow(child);
    }

    /// <summary>How a flexible child entry splits <paramref name="population"/> people: copies of a size drawn from its
    /// serves range until everyone is served (a last copy too small for the range joins the one before it), or count
    /// copies sharing them evenly, or one copy serving them all.</summary>
    private static List<long> Split(long population, RuleChild c, ref SplitMix64Rng rng)
    {
        var parts = new List<long>();
        if (c.Serves is { } s)
        {
            long left = population;
            while (left > 0)
            {
                long size = left <= s.Max ? left : Draw(ref rng, s);
                if (size < s.Min && parts.Count > 0) { parts[^1] += left; break; }
                parts.Add(size);
                left -= size;
            }
        }
        else
        {
            int n = c.Count is { } k ? Math.Max(1, Draw(ref rng, k)) : 1;
            for (int i = 0; i < n; i++) parts.Add(population / n + (i < population % n ? 1 : 0));
        }
        return parts;
    }

    private static int Draw(ref SplitMix64Rng rng, IntRange r) =>
        r.Max <= r.Min ? r.Min : r.Min + (int)(rng.NextUInt64() % (ulong)(r.Max - r.Min + 1));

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
        public List<int>? Serves { get; set; }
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
        public List<int>? Serves { get; set; }
        public float? Per { get; set; }
        public List<int>? Count { get; set; }
    }
}
