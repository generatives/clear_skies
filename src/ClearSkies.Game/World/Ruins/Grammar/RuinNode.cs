using System.Text;

namespace ClearSkies.Game.Ruins.Grammar;

/// <summary>
/// One node of a settlement's tree (see <see cref="RuinGrammar.Expand"/>): its type, the rule that expanded it, the
/// children made so far, and the fixed-size children it still asks layout to place (<see cref="Requests"/>).
/// </summary>
public sealed class RuinNode
{
    public NodeType Type { get; }
    public RuinNode? Parent { get; }
    /// <summary>Its index among its parent's children.</summary>
    public int Index { get; }
    public ulong Seed { get; }
    /// <summary>The settlement's population (rules can depend on it).</summary>
    public long Population { get; }
    /// <summary>Its floor area (blocks², summed over floors): its share of its parent's, its population's need for a
    /// settlement type, or its box for a fixed-size type.</summary>
    public long Area { get; internal set; }
    /// <summary>The rule that expanded it; null for a room.</summary>
    public Rule? Rule { get; internal set; }
    public List<RuinNode> Children { get; } = new();
    /// <summary>Fixed-size children for its layout style to place, as many as the rock allows (see RuleChild).</summary>
    public List<RuleChild> Requests { get; } = new();

    internal RuinNode(NodeType type, RuinNode? parent, int index, ulong seed, long area, long population)
    {
        Type = type; Parent = parent; Index = index; Seed = seed; Area = area; Population = population;
    }

    /// <summary>The style that places its children: its type's, else its parent's (null if none up the tree).</summary>
    public string? Style => Type.Style ?? Parent?.Style;

    public bool IsRoom => Rule == null;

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

    /// <summary>The tree as indented text, one line per node and per request; a run of siblings of one type shows its
    /// first in full and the count of the rest (all of them with <paramref name="full"/>).</summary>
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
        sb.AppendLine();
        for (int i = 0; i < Children.Count;)
        {
            int j = i + 1;
            if (!full) while (j < Children.Count && Children[j].Type == Children[i].Type) j++;
            Children[i].Describe(sb, depth + 1, j - i, full);
            i = j;
        }
        foreach (var r in Requests)
        {
            var s = r.Type.Size!;
            string count = r.Count.Max == int.MaxValue ? $"at least {r.Count.Min}" : r.Count.Min == r.Count.Max ? $"{r.Count.Min}" : $"{r.Count.Min}-{r.Count.Max}";
            string how = r.Fill > 0 ? $"fill {r.Fill:P0} ({count})" : $"x{count}";
            sb.Append(' ', depth * 2 + 2).AppendLine($"[layout places] {r.Type.Name} {how}, box {s.W.Min}-{s.W.Max} x {s.D.Min}-{s.D.Max} x {s.H.Min}-{s.H.Max}");
        }
    }
}
