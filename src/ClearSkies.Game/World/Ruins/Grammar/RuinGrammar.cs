using ClearSkies.Engine.Voxels;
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
    /// <summary>For a flexible type: one with fewer picks than this (and no flexible nodes of its own) hands what it holds
    /// to the biggest of its type beside it: too small to lay out sensibly, or to read as a place. 0 never merges.</summary>
    public int MergeBelow { get; internal set; }
    /// <summary>For a room: what its walls and ceiling are made of, and its floor (null: stone brick).</summary>
    public BlockId? Walls { get; internal set; }
    public BlockId? Floor { get; internal set; }
    /// <summary>For a room: what's left in it (see Layout.RuinFurnishing: hearth, bedroom, store, market), or null for
    /// nothing but debris.</summary>
    public string? Furnish { get; internal set; }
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

/// <summary>A way to expand a type: its children. For a real type they're made under it; for a virtual type they take
/// its place in its parent.</summary>
public sealed class Rule(NodeType type)
{
    public NodeType Type { get; } = type;
    public float Weight { get; internal set; } = 1;
    /// <summary>Population range it applies to (either end open), or null for any.</summary>
    public (long? Min, long? Max)? Population { get; internal set; }
    public List<RuleChild> Children { get; } = new();
    /// <summary>What applying it costs at once, per resource (worked out when the rules load): everything it makes at
    /// once with a cost, through real children made the cheapest way. Virtual children cost nothing: they may vanish.</summary>
    public int[] Cost { get; internal set; } = [];
    /// <summary>It costs nothing at once.</summary>
    public bool IsFree { get; internal set; }
    /// <summary>For a free rule: the rules that cost something it can lead to, through free rules only. A free rule is
    /// worth applying only while one of these fits.</summary>
    public List<Rule> PaidReach { get; } = new();

    public bool Applies(long population) =>
        Population is not { } p || ((p.Min is not { } lo || population >= lo) && (p.Max is not { } hi || population < hi));
}

/// <summary>
/// The ruin grammar: node types and the rules that expand them, read from a YAML rules file (Resources/Ruins/rules.yaml;
/// its header describes the format). <see cref="Expand"/> grows a settlement by rewriting: real nodes (fixed-size ones
/// too) are expanded as soon as they're made, and virtual nodes are kept as places it can grow. Then, step by step, the
/// picker gathers every rule that could replace a virtual node and still fits the budgets, and applies one at random
/// (by weight), until none fits. Layout then places the tree as it is.
/// </summary>
public sealed class RuinGrammar
{
    /// <summary>A virtual node's pull, in picks: of the nodes a rule could replace, one under a parent holding p picks is
    /// chosen in proportion to JoinBase + p, so big districts grow faster but a new one still fills.</summary>
    public const float JoinBase = 40;

    public IReadOnlyDictionary<string, NodeType> Types => _types;
    public NodeType Root { get; }
    /// <summary>The resource names budgets and costs are given in, in index order.</summary>
    public IReadOnlyList<string> Resources { get; }
    private readonly Dictionary<string, NodeType> _types;
    /// <summary>Every virtual type's rules: the ones the picker chooses from.</summary>
    private readonly List<Rule> _picks;
    private readonly List<NodeType> _virtuals;

    private RuinGrammar(Dictionary<string, NodeType> types, NodeType root, List<string> resources)
    {
        _types = types;
        Root = root;
        Resources = resources;
        _virtuals = types.Values.Where(t => t.Virtual).ToList();
        _picks = _virtuals.SelectMany(t => t.Rules).ToList();
        // Worked out once from the rules: what each rule costs at once, and which paid rules a free one leads to.
        var least = new Dictionary<NodeType, int[]>();
        foreach (var t in types.Values) foreach (var r in t.Rules) r.Cost = RuleCost(r, least);
        foreach (var t in types.Values) foreach (var r in t.Rules) r.IsFree = r.Cost.All(c => c == 0);
        foreach (var t in types.Values) foreach (var r in t.Rules) if (r.IsFree) Reach(r, r, new HashSet<Rule>());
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
            var t = new NodeType(name)
            {
                Style = dto?.Style, Virtual = dto?.Virtual ?? false, MergeBelow = dto?.MergeBelow ?? 0, Furnish = dto?.Furnish,
                Walls = Block(dto?.Walls, $"{name}.walls"), Floor = Block(dto?.Floor, $"{name}.floor"),
            };
            if (t.MergeBelow < 0) throw new FormatException($"Ruin rules: {name}: mergeBelow {t.MergeBelow} is below 0");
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
            if (t.MergeBelow > 0 && t.Size != null) throw new FormatException($"Ruin rules: {name}: only a flexible type merges");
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

    private static BlockId? Block(string? name, string where) =>
        name == null ? null
        : Enum.TryParse<BlockId>(name, ignoreCase: true, out var b) && Enum.IsDefined(b) && b != BlockId.Air ? b
        : throw new FormatException($"Ruin rules: {where}: no block called '{name}'");

    private static IntRange Range(List<int>? v, string where) =>
        v is { Count: 2 } && v[0] <= v[1] ? new IntRange(v[0], v[1]) : throw new FormatException($"Ruin rules: {where} needs [min, max]");

    /// <summary>What rule r costs at once (see <see cref="Rule.Cost"/>): its real children's own costs and, through their
    /// cheapest rules (per resource), what they make at once in turn.</summary>
    private int[] RuleCost(Rule r, Dictionary<NodeType, int[]> least)
    {
        var cost = new int[Resources.Count];
        foreach (var c in r.Children)
        {
            if (c.Type.Virtual || c.Count.Min == 0) continue;
            var each = LeastCost(c.Type, least);
            for (int k = 0; k < cost.Length; k++) cost[k] += each[k] * c.Count.Min;
        }
        return cost;
    }

    /// <summary>The least a real node of type t costs as it's made, per resource: its own cost and its cheapest rule's.</summary>
    private int[] LeastCost(NodeType t, Dictionary<NodeType, int[]> least)
    {
        if (least.TryGetValue(t, out var cost)) return cost;
        cost = t.Cost?.ToArray() ?? new int[Resources.Count];
        if (t.Rules.Count > 0)
        {
            var each = t.Rules.Select(r => RuleCost(r, least)).ToList();
            for (int k = 0; k < cost.Length; k++) cost[k] += each.Min(c => c[k]);
        }
        return least[t] = cost;
    }

    /// <summary>Adds to free rule <paramref name="from"/>'s <see cref="Rule.PaidReach"/> the paid rules that r's children
    /// (and the free rules of theirs, on down) could be expanded by.</summary>
    private static void Reach(Rule from, Rule r, HashSet<Rule> seen)
    {
        foreach (var c in r.Children)
        foreach (var x in c.Type.Rules)
        {
            if (!seen.Add(x)) continue;
            if (!x.IsFree) from.PaidReach.Add(x);
            else Reach(from, x, seen);
        }
    }

    private static bool Within(int[] cost, int[] left)
    {
        for (int k = 0; k < left.Length; k++) if (cost[k] > left[k]) return false;
        return true;
    }

    /// <summary>The working state of one <see cref="Expand"/>.</summary>
    private sealed class Growth(int[] left, Func<NodeType, double>? spaceCost, double space, long population)
    {
        public readonly int[] Left = left;
        public readonly Func<NodeType, double>? SpaceCost = spaceCost;
        public readonly double Space = space;
        public double Used;
        public readonly long Population = population;
        /// <summary>Per rule, the least space it takes at once (worked out as needed).</summary>
        public readonly Dictionary<Rule, double> RuleSpace = new();
        /// <summary>Per virtual type: its places to grow.</summary>
        public readonly Dictionary<NodeType, Places> Open = new();
        /// <summary>Per node: its places to grow.</summary>
        public readonly Dictionary<RuinNode, List<Open>> OpenIn = new();
    }

    /// <summary>One virtual type's places to grow (by slot), the sum tree of their pull, and how many still have any.</summary>
    private sealed class Places
    {
        public readonly List<Open> BySlot = new();
        public readonly SumTree Pull = new();
        public int Live;
    }

    /// <summary>Some virtual nodes of one type in one parent: a place the settlement can still grow.</summary>
    private sealed class Open(RuinNode parent, NodeType type, int slot)
    {
        public readonly RuinNode Parent = parent;
        public readonly NodeType Type = type;
        public readonly int Slot = slot;
        public int Count;
        public double Pull => Count * (JoinBase + Parent.Picks);
    }

    /// <summary>
    /// A settlement for <paramref name="population"/> people (see the class summary). The root's budgets (per person) are
    /// spent as nodes are made: a rule is applied only if its cost fits, and, if <paramref name="spaceCost"/> is given,
    /// the space its fixed-size children take fits the <paramref name="space"/> left. Each step picks a rule by weight
    /// among those that could replace some virtual node, then one such node, leaning to parents that already hold more
    /// (see <see cref="JoinBase"/>). Small districts then merge (<see cref="NodeType.MergeBelow"/>) and empty ones go. The same
    /// seed gives the same tree.
    /// </summary>
    /// <param name="spaceCost">Space a fixed-size type's box takes in a flexible node, with its share of the ways round
    /// it (layout's estimate), or null for no limit on space.</param>
    public RuinNode Expand(ulong seed, long population, Func<NodeType, double>? spaceCost = null, double space = double.PositiveInfinity)
    {
        var g = new Growth(Root.Budget!.Select(b => (int)(b * population)).ToArray(), spaceCost, space, population);
        foreach (var v in _virtuals) g.Open[v] = new Places();
        var root = new RuinNode(Root, null, seed);
        Grow(root, g);
        var rng = new SplitMix64Rng(seed ^ 0x9_1C4E5UL);
        var rules = new List<Rule>();

        while (true)
        {
            // Every rule that could replace some virtual node now (where doesn't change what it costs).
            rules.Clear();
            foreach (var r in _picks)
                if (r.Weight > 0 && g.Open[r.Type].Live > 0 && r.Applies(population) && Fits(r, g)) rules.Add(r);
            if (rules.Count == 0) break;

            var rule = Pick(rules, r => r.Weight, ref rng);
            var places = g.Open[rule.Type];
            var at = places.BySlot[places.Pull.Find(rng.NextFloat01())];
            at.Count--;
            if (at.Count == 0) places.Live--;
            places.Pull.Set(at.Slot, at.Pull);
            Apply(rule, at.Parent, g);
        }

        // Districts with few picks join the biggest of their kind; empty districts are dropped.
        Merge(root);
        Prune(root);
        return root;
    }

    /// <summary>Rule r fits the budgets: its cost and space, and, if it costs nothing, something it leads to could still
    /// be paid for (else it would only make empty places).</summary>
    private bool Fits(Rule r, Growth g)
    {
        if (!Within(r.Cost, g.Left) || g.Used + LeastSpace(r, g) > g.Space) return false;
        if (!r.IsFree) return true;
        foreach (var x in r.PaidReach)
            if (x.Weight > 0 && x.Applies(g.Population) && Within(x.Cost, g.Left) && g.Used + LeastSpace(x, g) <= g.Space) return true;
        return false;
    }

    /// <summary>The space rule r's fixed-size children take at once in flexible nodes (theirs, or real flexible ones it
    /// makes, expanded the cheapest way; what's inside a box takes no more).</summary>
    private double LeastSpace(Rule r, Growth g)
    {
        if (g.SpaceCost == null) return 0;
        if (g.RuleSpace.TryGetValue(r, out double s)) return s;
        s = 0;
        if (r.Type.Size == null)
            foreach (var c in r.Children)
            {
                if (c.Type.Virtual || c.Count.Min == 0) continue;
                if (c.IsFixedSize) s += g.SpaceCost(c.Type) * c.Count.Min;
                else if (c.Type.Rules.Count > 0) s += c.Count.Min * c.Type.Rules.Min(x => LeastSpace(x, g));
            }
        return g.RuleSpace[r] = s;
    }

    /// <summary>Makes rule r's children in parent: real ones (charged, and expanded at once), virtual ones as places to
    /// grow (none in a fixed-size node: its box is set).</summary>
    private void Apply(Rule r, RuinNode parent, Growth g)
    {
        var rng = new SplitMix64Rng(SplitMix64Rng.Mix(parent.Seed, (ulong)parent.Made + 0x5_17E5UL));
        foreach (var c in r.Children)
        {
            int n = c.Count.Max <= c.Count.Min ? c.Count.Min : c.Count.Min + (int)(rng.NextUInt64() % (ulong)(c.Count.Max - c.Count.Min + 1));
            if (n == 0) continue;
            if (c.Type.Virtual)
            {
                if (parent.Type.Size == null) AddOpen(parent, c.Type, n, g);
                continue;
            }
            for (int i = 0; i < n; i++)
            {
                var d = new RuinNode(c.Type, parent, SplitMix64Rng.Mix(parent.Seed, (ulong)parent.Made++));
                parent.Children.Add(d);
                Charge(d, g);
                Grow(d, g);
            }
        }
    }

    private static void AddOpen(RuinNode parent, NodeType type, int count, Growth g)
    {
        if (!g.OpenIn.TryGetValue(parent, out var here)) g.OpenIn[parent] = here = [];
        var at = here.Find(o => o.Type == type);
        var places = g.Open[type];
        if (at == null)
        {
            here.Add(at = new Open(parent, type, places.Pull.Add()));
            places.BySlot.Add(at);
        }
        if (at.Count == 0) places.Live++;
        at.Count += count;
        places.Pull.Set(at.Slot, at.Pull);
    }

    /// <summary>Takes a new node's cost from the budgets, and its box's space if it's in a flexible node; counts it as a
    /// pick of everything over it (which pulls more picks their way).</summary>
    private static void Charge(RuinNode node, Growth g)
    {
        var parent = node.Parent!;
        if (g.SpaceCost != null && node.Type.Size != null && parent.Type.Size == null) g.Used += g.SpaceCost(node.Type);
        if (node.Type.Cost is not { } cost) return;
        for (int k = 0; k < g.Left.Length; k++) g.Left[k] -= cost[k];
        node.Serves = cost.Sum();
        for (var n = parent; n != null; n = n.Parent)
        {
            n.Picks++;
            n.Serves += node.Serves;
            if (g.OpenIn.TryGetValue(n, out var here))
                foreach (var o in here) if (o.Count > 0) g.Open[o.Type].Pull.Set(o.Slot, o.Pull);
        }
    }

    /// <summary>Expands a real node as it's made: picks its rule by weight among those that apply to the settlement's
    /// population (and fit the budgets, if any do: the root may overrun), and makes its children.</summary>
    private void Grow(RuinNode node, Growth g)
    {
        var type = node.Type;
        if (type.IsRoom) return;
        var fits = type.Rules.Where(r => r.Applies(g.Population)).ToList();
        if (fits.Count == 0) return; // (no rule for this many people: left as one room)
        if (fits.Any(r => Within(r.Cost, g.Left) && g.Used + LeastSpace(r, g) <= g.Space))
            fits.RemoveAll(r => !Within(r.Cost, g.Left) || g.Used + LeastSpace(r, g) > g.Space);
        var rng = new SplitMix64Rng(node.Seed ^ 0x5EED_0F_7A1E5UL);
        node.Rule = Pick(fits, r => r.Weight, ref rng);
        Apply(node.Rule, node, g);
    }

    /// <summary>Flexible nodes holding fewer than their type's <see cref="NodeType.MergeBelow"/> picks and no flexible
    /// nodes of their own hand what they hold to the biggest of their type beside them.</summary>
    private static void Merge(RuinNode n)
    {
        foreach (var group in n.Children.Where(c => c.Type.Size == null && c.Rule != null).GroupBy(c => c.Type).ToList())
        {
            var biggest = group.MaxBy(c => c.Picks)!;
            foreach (var small in group)
            {
                if (small == biggest || small.Picks >= small.Type.MergeBelow || small.Children.Any(c => c.Type.Size == null)) continue;
                foreach (var c in small.Children) { c.Parent = biggest; biggest.Children.Add(c); }
                small.Children.Clear();
                biggest.Picks += small.Picks;
                biggest.Serves += small.Serves;
                small.Picks = 0;
                small.Serves = 0;
            }
        }
        foreach (var c in n.Children) if (c.Type.Size == null) Merge(c);
    }

    private static bool Prune(RuinNode n)
    {
        n.Children.RemoveAll(c => c.Type.Size == null && !Prune(c));
        return n.Parent == null || n.Children.Count > 0;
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

    /// <summary>Weights in slots, with sums over powers of two (a Fenwick tree), so a slot is picked by weight in log time
    /// however many there are, and a weight changes in log time too.</summary>
    private sealed class SumTree
    {
        private double[] _w = new double[16], _sum = new double[16];
        private int _count;

        /// <summary>A new slot, weight 0.</summary>
        public int Add()
        {
            if (_count == _w.Length)
            {
                Array.Resize(ref _w, _w.Length * 2);
                _sum = (double[])_w.Clone();
                for (int i = 1; i <= _sum.Length; i++)
                    if (i + (i & -i) is int j && j <= _sum.Length) _sum[j - 1] += _sum[i - 1];
            }
            return _count++;
        }

        public void Set(int slot, double w)
        {
            double d = w - _w[slot];
            _w[slot] = w;
            for (int i = slot + 1; i <= _sum.Length; i += i & -i) _sum[i - 1] += d;
        }

        /// <summary>The slot at share <paramref name="u"/> (0-1) of the total weight.</summary>
        public int Find(float u)
        {
            double total = 0;
            for (int i = _sum.Length; i > 0; i -= i & -i) total += _sum[i - 1];
            double x = u * total;
            int pos = 0;
            for (int step = _sum.Length; step > 0; step >>= 1)
                if (pos + step <= _sum.Length && _sum[pos + step - 1] <= x) { pos += step; x -= _sum[pos - 1]; }
            if (pos < _count && _w[pos] > 0) return pos;
            // (rounding landed on an empty slot: take the nearest with weight)
            for (int k = 1; k < _count; k++)
            {
                if (pos - k >= 0 && pos - k < _count && _w[pos - k] > 0) return pos - k;
                if (pos + k < _count && _w[pos + k] > 0) return pos + k;
            }
            throw new InvalidOperationException("No slot has weight");
        }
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
        public int? MergeBelow { get; set; }
        public string? Walls { get; set; }
        public string? Floor { get; set; }
        public string? Furnish { get; set; }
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
