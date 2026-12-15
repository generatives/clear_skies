using System.Text;

namespace ClearSkies.Game.Ruins.Grammar;

/// <summary>A walkable connection between two children of a node (indices into its Children).</summary>
public readonly record struct RuinLink(int A, int B, LinkStrength Strength);

/// <summary>
/// One node of a settlement's tree (see <see cref="RuinGrammar.Expand"/>): its type, the rule that expanded it, its
/// children and the links between them. Layout gives it a volume later.
/// </summary>
public sealed class RuinNode
{
    public NodeType Type { get; }
    public RuinNode? Parent { get; }
    /// <summary>Its index among its parent's children.</summary>
    public int Index { get; }
    public ulong Seed { get; }
    /// <summary>The area (blocks²) it was given: its share of its parent's, its population's need for a settlement
    /// type, or a typical box of its size for a fixed-size type.</summary>
    public long Area { get; internal set; }
    /// <summary>The rule that expanded it; null for a room.</summary>
    public Rule? Rule { get; internal set; }
    public List<RuinNode> Children { get; } = new();
    public List<RuinLink> Links { get; } = new();
    /// <summary>Runs of copies (children First .. First + N - 1) whose neighbours are joined: layout links each copy to
    /// the copies it ends up beside.</summary>
    public List<(int First, int N, LinkStrength Strength)> NeighbourLinks { get; } = new();
    /// <summary>The child that takes over this node's outside links (-1 for none).</summary>
    public int Inherit { get; internal set; } = -1;

    internal RuinNode(NodeType type, RuinNode? parent, int index, ulong seed, long area)
    {
        Type = type; Parent = parent; Index = index; Seed = seed; Area = area;
    }

    /// <summary>The style that places its children: its type's, else its parent's (null if none up the tree).</summary>
    public string? Style => Type.Style ?? Parent?.Style;

    public bool IsRoom => Children.Count == 0;

    /// <summary>It and every node under it, parents first.</summary>
    public IEnumerable<RuinNode> All()
    {
        var stack = new Stack<RuinNode>();
        stack.Push(this);
        while (stack.TryPop(out var n))
        {
            yield return n;
            for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
        }
    }

    /// <summary>The tree as indented text, one line per node; a run of siblings of one type shows its first in full and
    /// the count of the rest (all of them with <paramref name="full"/>).</summary>
    public string Describe(bool full = false)
    {
        var sb = new StringBuilder();
        Describe(sb, 0, 1, full);
        return sb.ToString();
    }

    private void Describe(StringBuilder sb, int depth, int copies, bool full)
    {
        sb.Append(' ', depth * 2).Append(Type.Name);
        if (copies > 1) sb.Append(" x").Append(copies).Append(" (first shown)");
        sb.Append($"  area {Area:N0}");
        if (!IsRoom) sb.Append($", style {Style ?? "-"}");
        if (Links.Count > 0)
        {
            var byStrength = Links.GroupBy(l => l.Strength).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}");
            sb.Append(", links ").Append(string.Join(", ", byStrength));
        }
        foreach (var (first, n, strength) in NeighbourLinks)
            sb.Append($", {Children[first].Type.Name} x{n} joined to neighbours ({strength.ToString().ToLowerInvariant()})");
        if (Inherit >= 0)
            sb.Append(", outside links to ").Append(Children[Inherit].Type.Name);
        sb.AppendLine();
        for (int i = 0; i < Children.Count;)
        {
            int j = i + 1;
            if (!full) while (j < Children.Count && Children[j].Type == Children[i].Type) j++;
            Children[i].Describe(sb, depth + 1, j - i, full);
            i = j;
        }
    }
}
