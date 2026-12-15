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

/// <summary>A node type (see the rules file): its style, size, what it costs, the budgets it brings and its rules.</summary>
public sealed class NodeType(string name)
{
    public string Name { get; } = name;
    /// <summary>A placeholder in the tree: the picker replaces it by one of its rules' children (in its parent), and any
    /// still left when nothing more fits are dropped.</summary>
    public bool Virtual { get; internal set; }
    /// <summary>The style that places its children; null to use its parent's.</summary>
    public string? Style { get; internal set; }
    /// <summary>Its box size ranges, for a fixed-size type; null for a flexible one (sized by what it holds).</summary>
    public BoxSize? Size { get; internal set; }
    /// <summary>People of each resource (by <see cref="RuinGrammar.Resources"/> index) one of it serves, taken from the
    /// settlement's budgets when it's made; null if it costs nothing.</summary>
    public int[]? Cost { get; internal set; }
    /// <summary>For a settlement type: its budget of each resource, per person of the population.</summary>
    public float[]? Budget { get; internal set; }
    public EntranceRule Entrance { get; internal set; }
    public List<Rule> Rules { get; } = new();
    /// <summary>No rules: a room, carved empty.</summary>
    public bool IsRoom => Rules.Count == 0;

    public override string ToString() => Name;
}

/// <summary>One child entry of a rule: <see cref="Count"/> copies of a type.</summary>
public sealed record RuleChild(NodeType Type, IntRange Count)
{
    public bool IsFixedSize => Type.Size != null;
}

/// <summary>A fixed-size type the node asks its style to place, and exactly how many.</summary>
public sealed class Request(NodeType type)
{
    public NodeType Type { get; } = type;
    public int Count { get; internal set; }
}

/// <summary>A way to expand a type: its children. For a real type they're made under it; for a virtual type they take
/// its place in its parent.</summary>
public sealed class Rule(NodeType type)
{
    public NodeType Type { get; } = type;
    public float Weight { get; internal set; } = 1;
    /// <summary>Population range it applies to (either end open), or null for any.</summary>
    public (long? Min, long? Max)? Population { get; internal set; }
    public List<RuleChild> Children { get; } = new();
    /// <summary>What applying it costs at once, per resource (worked out when the rules load): its fixed-size children's
    /// costs, and the cheapest way to make its real flexible children. Virtual children cost nothing: they may vanish.</summary>
    public int[] Cost { get; internal set; } = [];

    public bool Applies(long population) =>
        Population is not { } p || ((p.Min is not { } lo || population >= lo) && (p.Max is not { } hi || population < hi));
}

/// <summary>
/// The ruin grammar: node types and the rules that expand them, read from a YAML rules file (Resources/Ruins/rules.yaml;
/// its header describes the format). <see cref="Expand"/> grows a settlement by rewriting: real nodes are expanded as
/// soon as they're made, and virtual nodes stay in the tree as places it can grow. Then, step by step, the picker
/// gathers every rule that could replace a virtual node and still fits the budgets, and applies one at random (by
/// weight), until none fits. Fixed-size children become <see cref="RuinNode.Requests"/> that layout places and grows
/// with <see cref="Place"/>.
/// </summary>
public sealed class RuinGrammar
{
    /// <summary>A virtual node's pull, in picks: of the nodes a rule could replace, one under a parent holding p picks is
    /// chosen in proportion to JoinBase + p, so big districts grow faster but a new one still fills.</summary>
    public const float JoinBase = 40;

    /// <summary>Flexible nodes with fewer picks than this (beyond the biggest of their kind) hand them to the biggest one
    /// of their type under the same parent: too small to lay out sensibly, or to read as a place.</summary>
    public const int MergeBelow = 10;

    public IReadOnlyDictionary<string, NodeType> Types => _types;
    public NodeType Root { get; }
    /// <summary>The resource names budgets and costs are given in, in index order.</summary>
    public IReadOnlyList<string> Resources { get; }
    private readonly Dictionary<string, NodeType> _types;
    /// <summary>Per type: the least cost, per resource, of anything that can be made under it (int.MaxValue for none).</summary>
    private readonly Dictionary<NodeType, int[]> _leastUnder = new();
    /// <summary>Per type: the cheapest of its rules, per resource.</summary>
    private readonly Dictionary<NodeType, int[]> _typeMin = new();

    private RuinGrammar(Dictionary<string, NodeType> types, NodeType root, List<string> resources)
    {
        _types = types;
        Root = root;
        Resources = resources;
        // Worked out once from the rules: what each rule costs at once, and the least anything under a type costs.
        foreach (var t in types.Values) if (!t.Virtual) MinCost(t);
        foreach (var t in types.Values) foreach (var r in t.Rules) r.Cost = RuleCost(r);
        LeastUnder();
    }

    /// <summary>The game's rules (Resources/Ruins/rules.yaml beside the program).</summary>
    public static RuinGrammar LoadDefault() => Load(File.ReadAllText(DefaultPath));

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "Resources", "Ruins", "rules.yaml");

    /// <summary>Reads rules from YAML text; throws FormatException naming what's wrong.</summary>
    public static RuinGrammar Load(string yaml)
    {
        var file = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build()
            .Deserialize<FileDto>(yaml) ?? throw new FormatException("Ruin rules: empty file");
        var resources = new List<string>();
        foreach (var dto in file.Types.Values)
        foreach (var r in (dto?.Budget?.Keys ?? Enumerable.Empty<string>()).Concat(dto?.Cost?.Keys ?? Enumerable.Empty<string>()))
            if (!resources.Contains(r)) resources.Add(r);

        var types = new Dictionary<string, NodeType>();
        foreach (var (name, dto) in file.Types)
        {
            var t = new NodeType(name) { Style = dto?.Style, Virtual = dto?.Virtual ?? false };
            t.Entrance = (dto?.Entrance?.ToLowerInvariant()) switch
            {
                null or "no" => EntranceRule.No,
                "maybe" => EntranceRule.Maybe,
                "yes" => EntranceRule.Yes,
                var e => throw new FormatException($"Ruin rules: {name}: entrance '{e}' isn't yes, maybe or no"),
            };
            if (dto?.Size is { } s)
                t.Size = new BoxSize(Range(s.W, $"{name}.size.w"), Range(s.D, $"{name}.size.d"), Range(s.H, $"{name}.size.h"));
            if (dto?.Cost is { Count: > 0 } cost)
            {
                if (t.Size == null) throw new FormatException($"Ruin rules: {name}: only a fixed-size type has a cost; a district holds what's made in it");
                t.Cost = new int[resources.Count];
                foreach (var (r, v) in cost)
                    t.Cost[resources.IndexOf(r)] = v >= 1 ? v : throw new FormatException($"Ruin rules: {name}: cost {r} {v} must be at least 1");
            }
            if (dto?.Budget is { Count: > 0 } budget)
            {
                t.Budget = new float[resources.Count];
                foreach (var (r, v) in budget)
                    t.Budget[resources.IndexOf(r)] = v >= 0 ? v : throw new FormatException($"Ruin rules: {name}: budget {r} {v} is below 0");
            }
            if (t.Virtual && (t.Size != null || t.Style != null || t.Budget != null || t.Entrance != EntranceRule.No))
                throw new FormatException($"Ruin rules: {name}: a virtual type is only a placeholder; it has no size, cost, style, budget or entrance");
            types.Add(name, t);
        }

        NodeType TypeNamed(string? n, string where) =>
            n != null && types.TryGetValue(n, out var t) ? t : throw new FormatException($"Ruin rules: {where}: no type '{n}'");
        foreach (var (dto, k) in file.Rules.Select((r, k) => (r, k)))
        {
            var type = TypeNamed(dto.Type, $"rule {k + 1}");
            string where = $"rule {k + 1} ({type.Name})";
            var rule = new Rule(type) { Weight = dto.Weight ?? 1 };
            if (rule.Weight < 0) throw new FormatException($"Ruin rules: {where}: weight {rule.Weight} is below 0");
            if (dto.When?.Population is { } pop)
            {
                if (pop.Count != 2) throw new FormatException($"Ruin rules: {where}: population needs [min, max]");
                rule.Population = (pop[0], pop[1]);
            }
            if ((dto.Children == null || dto.Children.Count == 0) && !type.Virtual)
                throw new FormatException($"Ruin rules: {where}: no children (only a virtual type's rule can make nothing)");
            foreach (var c in dto.Children ?? [])
            {
                var child = TypeNamed(c.Type, where);
                rule.Children.Add(new RuleChild(child, Count(c.Count, $"{where}: {child.Name}")));
            }
            type.Rules.Add(rule);
        }

        // Real types are expanded as soon as they're made, so they can't contain themselves except through a virtual
        // type (which is only expanded by a pick).
        var state = new Dictionary<NodeType, int>();
        void Check(NodeType t)
        {
            switch (state.GetValueOrDefault(t))
            {
                case 2: return;
                case 1: throw new FormatException($"Ruin rules: {t.Name} contains itself (put a virtual type between)");
            }
            state[t] = 1;
            foreach (var r in t.Rules) foreach (var c in r.Children) if (!c.Type.Virtual) Check(c.Type);
            state[t] = 2;
        }
        foreach (var t in types.Values) if (!t.Virtual) Check(t);
        foreach (var t in types.Values)
            if (t.Virtual && t.Rules.Count == 0) throw new FormatException($"Ruin rules: virtual {t.Name} has no rules");
        var root = file.Root != null && types.TryGetValue(file.Root, out var rt) ? rt
            : throw new FormatException($"Ruin rules: root '{file.Root}' isn't a type");
        if (root.Virtual) throw new FormatException($"Ruin rules: root {root.Name} can't be virtual");
        if (root.Budget == null) throw new FormatException($"Ruin rules: root {root.Name} has no budget");
        return new RuinGrammar(types, root, resources);
    }

    /// <summary>A child's count: <c>n</c>, or <c>min-max</c> for a random number in that range; default 1.</summary>
    private static IntRange Count(string? text, string where)
    {
        string s = (text ?? "1").Trim();
        int dash = s.IndexOf('-');
        int lo, hi;
        bool ok = dash > 0
            ? int.TryParse(s[..dash], out lo) & int.TryParse(s[(dash + 1)..], out hi) && lo >= 0 && hi >= lo
            : int.TryParse(s, out lo) & (hi = lo) >= 1;
        return ok ? new IntRange(lo, hi) : throw new FormatException($"Ruin rules: {where}: count '{s}' isn't n or min-max");
    }

    private static IntRange Range(List<int>? v, string where) =>
        v is { Count: 2 } && v[0] <= v[1] ? new IntRange(v[0], v[1]) : throw new FormatException($"Ruin rules: {where} needs [min, max]");

    /// <summary>What a rule costs at once (see <see cref="Rule.Cost"/>).</summary>
    private int[] RuleCost(Rule r)
    {
        var cost = new int[Resources.Count];
        foreach (var c in r.Children)
        {
            if (c.Type.Virtual) continue;
            var each = c.Type.Cost ?? (c.Type.Size == null ? MinCost(c.Type) : null);
            if (each != null) for (int k = 0; k < cost.Length; k++) cost[k] += each[k] * c.Count.Min;
        }
        return cost;
    }

    /// <summary>The least a real node of type t costs at once, per resource, over its rules.</summary>
    private int[] MinCost(NodeType t)
    {
        if (_typeMin.TryGetValue(t, out var cost)) return cost;
        cost = new int[Resources.Count];
        if (t.Rules.Count > 0)
        {
            var each = t.Rules.Select(RuleCost).ToList();
            for (int k = 0; k < cost.Length; k++) cost[k] = each.Min(c => c[k]);
        }
        return _typeMin[t] = cost;
    }

    /// <summary>The least cost of anything that can be made under each type, through virtual types too (which can refer
    /// to themselves): worked out until nothing changes.</summary>
    private void LeastUnder()
    {
        foreach (var t in _types.Values) _leastUnder[t] = Enumerable.Repeat(int.MaxValue, Resources.Count).ToArray();
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var t in _types.Values)
            {
                var least = _leastUnder[t];
                foreach (var r in t.Rules)
                foreach (var c in r.Children)
                {
                    var under = c.Type.Cost ?? _leastUnder[c.Type];
                    for (int k = 0; k < least.Length; k++)
                        if (under[k] > 0 && under[k] < least[k]) { least[k] = under[k]; changed = true; }
                }
            }
        }
    }

    private static bool Within(int[] cost, int[] left)
    {
        for (int k = 0; k < left.Length; k++) if (cost[k] > left[k]) return false;
        return true;
    }

    /// <summary>The working state of one <see cref="Expand"/>.</summary>
    private sealed class Growth(int[] left, Func<RuinNode, NodeType, double>? spaceCost, double space, long population)
    {
        public readonly int[] Left = left;
        public readonly Func<RuinNode, NodeType, double>? SpaceCost = spaceCost;
        public readonly double Space = space;
        public double Used;
        public readonly long Population = population;
        /// <summary>The virtual nodes in the tree.</summary>
        public readonly List<RuinNode> Open = new();
    }

    /// <summary>
    /// A settlement for <paramref name="population"/> people (see the class summary). The root's budgets (per person) are
    /// spent as nodes are made: a rule is applied only if its cost fits, and, if <paramref name="spaceCost"/> is given,
    /// its fixed-size children fit the <paramref name="space"/> left. Each step picks a rule by weight among those that
    /// could replace some virtual node, then one such node, leaning to parents that already hold more (see
    /// <see cref="JoinBase"/>). Small districts then merge (<see cref="MergeBelow"/>) and empty ones go. The same seed
    /// gives the same tree.
    /// </summary>
    /// <param name="spaceCost">Space one more of a fixed-size type takes in a node (layout's estimate), or null for no
    /// limit on space.</param>
    public RuinNode Expand(ulong seed, long population, Func<RuinNode, NodeType, double>? spaceCost = null, double space = double.PositiveInfinity)
    {
        var g = new Growth(Root.Budget!.Select(b => (int)(b * population)).ToArray(), spaceCost, space, population);
        var root = new RuinNode(Root, null, 0, seed, population);
        Grow(root, g);
        var rng = new SplitMix64Rng(seed ^ 0x9_1C4E5UL);
        var byRule = new Dictionary<Rule, List<int>>();
        var rules = new List<Rule>();
        bool lastFree = false;

        while (true)
        {
            // Every rule that could replace some virtual node now, and where.
            byRule.Clear();
            rules.Clear();
            bool anyPaid = false;
            for (int v = 0; v < g.Open.Count; v++)
            {
                var node = g.Open[v];
                foreach (var r in node.Type.Rules)
                {
                    if (r.Weight <= 0 || !r.Applies(population) || !Fits(r, node.Parent!, g)) continue;
                    anyPaid |= !IsFree(r);
                    if (!byRule.TryGetValue(r, out var at)) { byRule[r] = at = new List<int>(); rules.Add(r); }
                    at.Add(v);
                }
            }
            // Only free rewrites left, straight after a free one: nothing they lead to fits either (out of space).
            if (rules.Count == 0 || (!anyPaid && lastFree)) break;

            var rule = Pick(rules, r => r.Weight, ref rng);
            int v0 = Pick(byRule[rule], v => JoinBase + g.Open[v].Parent!.Picks, ref rng);
            var virt = g.Open[v0];
            g.Open.RemoveAt(v0);
            var parent = virt.Parent!;
            parent.Children.Remove(virt);
            lastFree = IsFree(rule);
            Apply(rule, parent, g);
        }

        // Districts with few picks join the biggest of their kind; places left to grow and empty districts are dropped.
        Merge(root);
        Prune(root);
        return root;
    }

    private static bool IsFree(Rule r) => !r.Cost.Any(c => c > 0);

    /// <summary>Rule r fits the budgets in parent: its cost, its fixed-size children's space, and, if it costs nothing,
    /// something it leads to could still be paid for.</summary>
    private bool Fits(Rule r, RuinNode parent, Growth g)
    {
        if (!Within(r.Cost, g.Left)) return false;
        if (g.SpaceCost != null && g.Used + MinSpace(r, parent, g.SpaceCost) > g.Space) return false;
        if (!IsFree(r)) return true;
        foreach (var c in r.Children)
        {
            var least = c.Type.Cost ?? _leastUnder[c.Type];
            for (int k = 0; k < least.Length; k++) if (least[k] <= g.Left[k]) return true;
        }
        return false;
    }

    /// <summary>The space rule r's paid-for children take at once, made in parent (nodes it makes further down are
    /// counted as if in parent too: near enough for a limit).</summary>
    private static double MinSpace(Rule r, RuinNode parent, Func<RuinNode, NodeType, double> spaceCost)
    {
        double more = 0;
        foreach (var c in r.Children)
        {
            if (c.Type.Virtual || c.Count.Min == 0) continue;
            if (c.IsFixedSize) { if (c.Type.Cost != null) more += spaceCost(parent, c.Type) * c.Count.Min; }
            else if (c.Type.Rules.Count > 0) more += c.Count.Min * c.Type.Rules.Min(x => MinSpace(x, parent, spaceCost));
        }
        return more;
    }

    /// <summary>Makes rule r's children in parent: fixed-size ones as requests (charged), real flexible ones expanded at
    /// once, virtual ones left open.</summary>
    private void Apply(Rule r, RuinNode parent, Growth? g)
    {
        var rng = new SplitMix64Rng(Mix(parent.Seed, (ulong)parent.Made + 0x5_17E5UL));
        foreach (var c in r.Children)
        {
            int n = c.Count.Max <= c.Count.Min ? c.Count.Min : c.Count.Min + (int)(rng.NextUInt64() % (ulong)(c.Count.Max - c.Count.Min + 1));
            if (n == 0) continue;
            if (c.IsFixedSize)
            {
                var req = parent.Requests.FirstOrDefault(q => q.Type == c.Type);
                if (req == null) parent.Requests.Add(req = new Request(c.Type));
                req.Count += n;
                if (g != null) Charge(parent, c.Type, n, g);
                continue;
            }
            for (int i = 0; i < n; i++)
            {
                var d = new RuinNode(c.Type, parent, parent.Children.Count, Mix(parent.Seed, (ulong)parent.Made++), 0);
                parent.Children.Add(d);
                if (c.Type.Virtual) g?.Open.Add(d);
                else Grow(d, g);
            }
        }
    }

    private static void Charge(RuinNode at, NodeType type, int count, Growth g)
    {
        if (type.Cost is not { } cost) return;
        for (int k = 0; k < g.Left.Length; k++) g.Left[k] -= cost[k] * count;
        if (g.SpaceCost != null) g.Used += g.SpaceCost(at, type) * count;
        for (var n = at; n != null; n = n.Parent)
        {
            n.Picks += count;
            if (n.Parent != null) n.Population += cost.Sum() * count;
        }
    }

    /// <summary>Expands a real node as it's made: picks its rule by weight among those that apply to the settlement's
    /// population (and whose cost the budgets still hold, if any do: the root may overrun), and makes its children.</summary>
    private void Grow(RuinNode node, Growth? g)
    {
        var type = node.Type;
        if (type.IsRoom) return;
        long population = g?.Population ?? node.Population;
        var fits = type.Rules.Where(r => r.Applies(population)).ToList();
        if (fits.Count == 0) return; // (no rule for this many people: left as one room)
        if (g != null && fits.Any(r => Within(r.Cost, g.Left))) fits.RemoveAll(r => !Within(r.Cost, g.Left));
        var rng = new SplitMix64Rng(node.Seed ^ 0x5EED_0F_7A1E5UL);
        node.Rule = Pick(fits, r => r.Weight, ref rng);
        Apply(node.Rule, node, g);
    }

    /// <summary>A fixed-size child that layout placed for <paramref name="request"/> (one of the parent's), in a box
    /// <paramref name="w"/> by <paramref name="d"/> blocks: added to the parent and expanded (virtual nodes in it are
    /// dropped: there is no picking once layout runs).</summary>
    public RuinNode Place(RuinNode parent, Request request, int w, int d)
    {
        int index = parent.Children.Count;
        var child = new RuinNode(request.Type, parent, index, Mix(parent.Seed, (ulong)parent.Made++), request.Type.Cost?.Sum() ?? 0) { Area = (long)w * d };
        parent.Children.Add(child);
        Grow(child, null);
        foreach (var n in child.All().ToList()) n.Children.RemoveAll(c => c.Type.Virtual);
        return child;
    }

    private static void Merge(RuinNode n)
    {
        foreach (var group in n.Children.Where(c => c.Type.Size == null && !c.Type.Virtual && c.Rule != null).GroupBy(c => c.Type).ToList())
        {
            var biggest = group.MaxBy(c => c.Picks)!;
            foreach (var small in group)
            {
                if (small == biggest || small.Picks >= MergeBelow || small.Children.Any(c => !c.Type.Virtual)) continue;
                foreach (var r in small.Requests)
                {
                    var into = biggest.Requests.FirstOrDefault(b => b.Type == r.Type);
                    if (into == null) biggest.Requests.Add(into = new Request(r.Type));
                    into.Count += r.Count;
                    biggest.Picks += r.Count;
                    biggest.Population += (long)r.Count * (r.Type.Cost?.Sum() ?? 0);
                    r.Count = 0;
                }
                small.Picks = 0;
                small.Population = 0;
            }
        }
        foreach (var c in n.Children) if (c.Type.Size == null && !c.Type.Virtual) Merge(c);
    }

    private static bool Prune(RuinNode n)
    {
        n.Children.RemoveAll(c => c.Type.Virtual || (c.Type.Size == null && !Prune(c)));
        n.Requests.RemoveAll(r => r.Count == 0);
        return n.Parent == null || n.Children.Count > 0 || n.Requests.Count > 0;
    }

    private static T Pick<T>(List<T> items, Func<T, double> weight, ref SplitMix64Rng rng)
    {
        double total = 0;
        foreach (var x in items) total += weight(x);
        double pick = rng.NextFloat01() * total;
        foreach (var x in items)
            if ((pick -= weight(x)) < 0) return x;
        return items[^1];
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
        public bool? Virtual { get; set; }
        public string? Style { get; set; }
        public SizeDto? Size { get; set; }
        public Dictionary<string, int>? Cost { get; set; }
        public Dictionary<string, float>? Budget { get; set; }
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
        public string? Count { get; set; }
    }
}
