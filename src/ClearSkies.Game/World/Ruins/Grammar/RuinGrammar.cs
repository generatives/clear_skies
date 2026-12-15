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
    /// <summary>The style that places its children; null to use its parent's.</summary>
    public string? Style { get; internal set; }
    /// <summary>Its box size ranges, for a fixed-size type; null for a flexible one (sized by what it holds).</summary>
    public BoxSize? Size { get; internal set; }
    /// <summary>People of each resource (by <see cref="RuinGrammar.Resources"/> index) one of it serves, taken from the
    /// settlement's budgets when it's picked; null if it costs nothing.</summary>
    public int[]? Cost { get; internal set; }
    /// <summary>For a settlement type: its budget of each resource, per person of the population.</summary>
    public float[]? Budget { get; internal set; }
    public EntranceRule Entrance { get; internal set; }
    public List<Rule> Rules { get; } = new();
    /// <summary>No rules: a room, carved empty.</summary>
    public bool IsRoom => Rules.Count == 0;

    public override string ToString() => Name;
}

/// <summary>
/// One child entry of a rule: a slot for between <see cref="Min"/> and <see cref="Max"/> (null: no limit) copies of a
/// type. The minimum is made with the parent; the picker fills the rest, choosing slots by <see cref="Weight"/>.
/// </summary>
public sealed record RuleChild(NodeType Type, int Min, int? Max, float Weight)
{
    public bool IsFixedSize => Type.Size != null;
}

/// <summary>A fixed-size child the node asks its style to place, and exactly how many.</summary>
public sealed class Request(RuleChild child)
{
    public RuleChild Child { get; } = child;
    public NodeType Type => Child.Type;
    public int Count { get; internal set; }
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
/// its header describes the format). <see cref="Expand"/> grows a settlement from demand: the settlement type's budgets
/// (per person) are spent by a picker that fills the open slots of the tree one pick at a time, until nothing more fits.
/// Fixed-size picks become <see cref="RuinNode.Requests"/> that layout places and grows with <see cref="Place"/>.
/// </summary>
public sealed class RuinGrammar
{
    /// <summary>A new slot's pull, in picks: a slot in a district with p picks is chosen in proportion to
    /// JoinBase + p among the slots of its type, so big districts grow faster but a new one still fills.</summary>
    public const float JoinBase = 40;

    public IReadOnlyDictionary<string, NodeType> Types => _types;
    public NodeType Root { get; }
    /// <summary>The resource names budgets and costs are given in, in index order.</summary>
    public IReadOnlyList<string> Resources { get; }
    private readonly Dictionary<string, NodeType> _types;
    /// <summary>Per type: the least cost, per resource, of anything that can be picked in it (int.MaxValue for none).</summary>
    private readonly Dictionary<NodeType, int[]> _leastUnder = new();
    private readonly Dictionary<Rule, int[]> _ruleMin = new();
    private readonly Dictionary<NodeType, int[]> _typeMin = new();

    private RuinGrammar(Dictionary<string, NodeType> types, NodeType root, List<string> resources)
    {
        _types = types;
        Root = root;
        Resources = resources;
        // Worked out once from the rules: what each type and rule costs at once, and the least anything under a type costs.
        foreach (var t in types.Values) { LeastUnder(t); MinCost(t); }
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
        int ResourceIndex(string r)
        {
            int k = resources.IndexOf(r);
            if (k < 0) { k = resources.Count; resources.Add(r); }
            return k;
        }
        foreach (var dto in file.Types.Values)
        {
            foreach (var r in dto?.Budget?.Keys ?? Enumerable.Empty<string>()) ResourceIndex(r);
            foreach (var r in dto?.Cost?.Keys ?? Enumerable.Empty<string>()) ResourceIndex(r);
        }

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
            if (dto?.Cost is { Count: > 0 } cost)
            {
                if (t.Size == null) throw new FormatException($"Ruin rules: {name}: only a fixed-size type has a cost; a district holds what's picked in it");
                t.Cost = new int[resources.Count];
                foreach (var (r, v) in cost)
                    t.Cost[ResourceIndex(r)] = v >= 1 ? v : throw new FormatException($"Ruin rules: {name}: cost {r} {v} must be at least 1");
            }
            if (dto?.Budget is { Count: > 0 } budget)
            {
                t.Budget = new float[resources.Count];
                foreach (var (r, v) in budget)
                    t.Budget[ResourceIndex(r)] = v >= 0 ? v : throw new FormatException($"Ruin rules: {name}: budget {r} {v} is below 0");
            }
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
                var (min, max) = Cardinality(c.Count, what);
                float weight = c.Weight ?? 1;
                if (weight < 0) throw new FormatException($"Ruin rules: {what}: weight {weight} is below 0");
                rule.Children.Add(new RuleChild(child, min, max, weight));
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
        if (root.Budget == null) throw new FormatException($"Ruin rules: root {root.Name} has no budget");
        // Pad arrays made before every resource was known.
        foreach (var t in types.Values)
        {
            if (t.Cost != null && t.Cost.Length < resources.Count) t.Cost = [.. t.Cost, .. new int[resources.Count - t.Cost.Length]];
            if (t.Budget != null && t.Budget.Length < resources.Count) t.Budget = [.. t.Budget, .. new float[resources.Count - t.Budget.Length]];
        }
        return new RuinGrammar(types, root, resources);
    }

    /// <summary>A child's count: <c>n</c>, <c>min-max</c>, <c>min+</c> or <c>*</c> (any number); default exactly 1.</summary>
    private static (int Min, int? Max) Cardinality(string? text, string where)
    {
        string s = (text ?? "1").Trim();
        try
        {
            if (s == "*") return (0, null);
            if (s.EndsWith('+')) return (Count(s[..^1]), null);
            int dash = s.IndexOf('-');
            if (dash > 0)
            {
                int lo = Count(s[..dash]), hi = Count(s[(dash + 1)..]);
                if (hi < lo || hi < 1) throw new FormatException();
                return (lo, hi);
            }
            int n = Count(s);
            return n >= 1 ? (n, n) : throw new FormatException();
        }
        catch (FormatException)
        {
            throw new FormatException($"Ruin rules: {where}: count '{s}' isn't n, min-max, min+ or *");
        }
        static int Count(string v) => int.TryParse(v.Trim(), out int n) && n >= 0 ? n : throw new FormatException();
    }

    private static IntRange Range(List<int>? v, string where) =>
        v is { Count: 2 } && v[0] <= v[1] ? new IntRange(v[0], v[1]) : throw new FormatException($"Ruin rules: {where} needs [min, max]");

    /// <summary>What a node expanded by rule r costs at once: its minimum fixed-size children's costs, and for its
    /// minimum flexible children, the cheapest of their types' rules (all the way down).</summary>
    private int[] MinCost(Rule r)
    {
        if (_ruleMin.TryGetValue(r, out var cost)) return cost;
        cost = new int[Resources.Count];
        foreach (var c in r.Children)
        {
            var each = c.Type.Cost ?? (c.Type.Size == null ? MinCost(c.Type) : null);
            if (each != null) for (int k = 0; k < cost.Length; k++) cost[k] += each[k] * c.Min;
        }
        return _ruleMin[r] = cost;
    }

    /// <summary>The least a node of type t costs at once, per resource, over its rules.</summary>
    private int[] MinCost(NodeType t)
    {
        if (_typeMin.TryGetValue(t, out var cost)) return cost;
        cost = new int[Resources.Count];
        if (t.Rules.Count > 0)
            for (int k = 0; k < cost.Length; k++) cost[k] = t.Rules.Min(r => MinCost(r)[k]);
        return _typeMin[t] = cost;
    }

    private static bool Within(int[] cost, int[] left)
    {
        for (int k = 0; k < left.Length; k++) if (cost[k] > left[k]) return false;
        return true;
    }

    private int[] LeastUnder(NodeType t)
    {
        if (_leastUnder.TryGetValue(t, out var least)) return least;
        least = Enumerable.Repeat(int.MaxValue, Resources.Count).ToArray();
        _leastUnder[t] = least;
        foreach (var r in t.Rules)
        foreach (var c in r.Children)
        {
            var under = c.Type.Cost ?? LeastUnder(c.Type);
            for (int k = 0; k < least.Length; k++)
                if (under[k] > 0) least[k] = Math.Min(least[k], under[k]);
        }
        return least;
    }

    /// <summary>
    /// A settlement for <paramref name="population"/> people. The root's budgets (per person) are spent by picks: each
    /// pick chooses an open slot (a rule child below its maximum) and adds one copy, a request for layout if it's
    /// fixed-size or a new district if it's flexible. Slot types are chosen by weight; among the slots of one type, by
    /// how much their node already holds (see <see cref="JoinBase"/>). A fixed-size pick must fit the budgets it costs
    /// and, if <paramref name="spaceCost"/> is given, the <paramref name="space"/> left; a district only while something
    /// under it still fits. Districts left empty are removed. The same seed gives the same tree.
    /// </summary>
    /// <param name="spaceCost">Space one more of a fixed-size type takes in a node (layout's estimate), or null for no
    /// limit on space.</param>
    public RuinNode Expand(ulong seed, long population, Func<RuinNode, NodeType, double>? spaceCost = null, double space = double.PositiveInfinity)
    {
        var root = new RuinNode(Root, null, 0, seed, population);
        var left = Root.Budget!.Select(b => (int)(b * population)).ToArray();
        var slots = new List<(RuinNode Node, int Child)>();
        double used = 0;
        // Minimums are spent first: the founding's own, then each district's as it's founded (and may overrun).
        void Charge(RuinNode at, NodeType type, int count)
        {
            if (type.Cost is not { } cost || count == 0) return;
            for (int k = 0; k < left.Length; k++) left[k] -= cost[k] * count;
            if (spaceCost != null) used += spaceCost(at, type) * count;
            for (var n = at; n != null; n = n.Parent)
            {
                n.Picks += count;
                if (n.Parent != null) n.Population += cost.Sum() * count;
            }
        }
        Grow(root, population, slots, Charge, left);
        var rng = new SplitMix64Rng(seed ^ 0x9_1C4E5UL);
        bool founded = false;
        var weights = new List<double>();
        var byType = new Dictionary<NodeType, (double Weight, List<int> Slots)>();

        while (true)
        {
            // The slots that can take one more, grouped by type.
            byType.Clear();
            bool anyFixed = false;
            for (int s = 0; s < slots.Count; s++)
            {
                var (node, k) = slots[s];
                var c = node.Rule!.Children[k];
                if (c.Weight <= 0 || !Fits(c.Type, node)) continue;
                anyFixed |= c.IsFixedSize;
                if (!byType.TryGetValue(c.Type, out var g)) byType[c.Type] = g = (0, new List<int>());
                byType[c.Type] = (Math.Max(g.Weight, c.Weight), g.Slots);
                g.Slots.Add(s);
            }
            // Only districts left to found, straight after founding one: nothing fits in them either (out of space).
            if (byType.Count == 0 || (!anyFixed && founded)) break;

            var (type, group) = PickType();
            weights.Clear();
            foreach (int s in group.Slots) weights.Add(JoinBase + slots[s].Node.Picks);
            int slot = group.Slots[PickIndex(weights)];
            var (at, child) = slots[slot];
            var entry = at.Rule!.Children[child];

            founded = !entry.IsFixedSize;
            if (entry.IsFixedSize)
            {
                at.Requests.First(r => ReferenceEquals(r.Child, entry)).Count++;
                Charge(at, type, 1);
            }
            else
            {
                var d = new RuinNode(type, at, at.Children.Count, Mix(at.Seed, (ulong)at.Children.Count), 0);
                at.Children.Add(d);
                Grow(d, population, slots, Charge, left);
            }
            if (++at.Counts[child] >= entry.Max) slots.RemoveAt(slot);
        }

        // Districts nothing was picked in hold no one; ones with only a few picks join the biggest of their kind.
        Merge(root);
        Prune(root);
        return root;

        bool Fits(NodeType t, RuinNode at)
        {
            if (t.Cost is { } cost)
            {
                for (int k = 0; k < left.Length; k++) if (cost[k] > left[k]) return false;
                return spaceCost == null || used + spaceCost(at, t) <= space;
            }
            if (t.Size != null) return false; // fixed-size and free: only its minimum
            // A district: the minimum of one of its rules must fit, and then something more under it.
            if (!t.Rules.Any(r => r.Applies(population) && Within(MinCost(r), left))) return false;
            var least = _leastUnder[t];
            for (int k = 0; k < left.Length; k++) if (least[k] <= left[k]) return true;
            return false;
        }

        (NodeType, (double Weight, List<int> Slots)) PickType()
        {
            double total = byType.Values.Sum(g => g.Weight);
            double pick = rng.NextFloat01() * total;
            foreach (var (t, g) in byType)
                if ((pick -= g.Weight) < 0) return (t, g);
            var last = byType.Last();
            return (last.Key, last.Value);
        }

        int PickIndex(List<double> w)
        {
            double pick = rng.NextFloat01() * w.Sum();
            for (int i = 0; i < w.Count; i++)
                if ((pick -= w[i]) < 0) return i;
            return w.Count - 1;
        }
    }

    /// <summary>A fixed-size child that layout placed for <paramref name="request"/> (one of the parent's), in a box
    /// <paramref name="w"/> by <paramref name="d"/> blocks: added to the parent with the minimum of what it holds.</summary>
    public RuinNode Place(RuinNode parent, Request request, int w, int d)
    {
        int index = parent.Children.Count;
        var child = new RuinNode(request.Type, parent, index, Mix(parent.Seed, (ulong)index), request.Type.Cost?.Sum() ?? 0) { Area = (long)w * d };
        parent.Children.Add(child);
        Grow(child, parent.Population, null, null);
        return child;
    }

    /// <summary>Picks node's rule (by weight among those that apply to the settlement's population), makes the minimum of
    /// each child, and adds the entries that can take more to <paramref name="slots"/>.</summary>
    private void Grow(RuinNode node, long population, List<(RuinNode, int)>? slots, Action<RuinNode, NodeType, int>? charge, int[]? left = null)
    {
        var type = node.Type;
        if (type.IsRoom) return;
        var rng = new SplitMix64Rng(node.Seed ^ 0x5EED_0F_7A1E5UL);
        var fits = type.Rules.Where(r => r.Applies(population)).ToList();
        if (fits.Count == 0) return; // (no rule for this many people: left as one room)
        // Of those, the ones whose minimum the budgets still hold (all of them if none: the root may overrun).
        if (left != null && fits.Any(r => Within(MinCost(r), left))) fits.RemoveAll(r => !Within(MinCost(r), left));
        float pick = rng.NextFloat01() * fits.Sum(r => r.Weight);
        var rule = fits[^1];
        foreach (var r in fits)
            if ((pick -= r.Weight) < 0) { rule = r; break; }
        node.Rule = rule;
        node.Counts = new int[rule.Children.Count];

        for (int k = 0; k < rule.Children.Count; k++)
        {
            var c = rule.Children[k];
            if (c.IsFixedSize)
            {
                node.Requests.Add(new Request(c) { Count = c.Min });
                charge?.Invoke(node, c.Type, c.Min);
            }
            else
                for (int i = 0; i < c.Min; i++)
                {
                    var d = new RuinNode(c.Type, node, node.Children.Count, Mix(node.Seed, (ulong)node.Children.Count), 0);
                    node.Children.Add(d);
                    Grow(d, population, slots, charge, left);
                }
            node.Counts[k] = c.Min;
            if (slots != null && (c.Max == null || c.Min < c.Max)) slots.Add((node, k));
        }
    }

    /// <summary>Districts with fewer picks than this (beyond the first of a kind) hand them to the biggest one of their
    /// type under the same parent: too small to lay out sensibly, or to read as a place.</summary>
    public const int MergeBelow = 10;

    private static void Merge(RuinNode n)
    {
        foreach (var group in n.Children.Where(c => c.Type.Size == null && c.Rule != null).GroupBy(c => c.Type).ToList())
        {
            var biggest = group.MaxBy(c => c.Picks)!;
            foreach (var small in group)
            {
                if (small == biggest || small.Picks >= MergeBelow || small.Children.Count > 0) continue;
                foreach (var r in small.Requests)
                {
                    var into = biggest.Requests.FirstOrDefault(b => b.Type == r.Type);
                    if (into == null) continue;
                    into.Count += r.Count;
                    biggest.Picks += r.Count;
                    biggest.Population += (long)r.Count * (r.Type.Cost?.Sum() ?? 0);
                    r.Count = 0;
                }
                small.Picks = 0;
                small.Population = 0;
            }
        }
        foreach (var c in n.Children) if (c.Type.Size == null) Merge(c);
    }

    private static bool Prune(RuinNode n)
    {
        n.Children.RemoveAll(c => c.Type.Size == null && !Prune(c));
        n.Requests.RemoveAll(r => r.Count == 0);
        return n.Parent == null || n.Children.Count > 0 || n.Requests.Count > 0;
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
        public float? Weight { get; set; }
    }
}
