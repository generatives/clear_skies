using System.Text;

namespace ClearSkies.Game.Ruins.Grammar;

/// <summary>
/// One node of a settlement's tree (see <see cref="RuinGrammar.Expand"/>): its type, the rule that expanded it and its
/// children. Layout gives flexible children cells and places fixed-size ones as boxes.
/// </summary>
public sealed class RuinNode
{
    public NodeType Type { get; }
    /// <summary>Its parent (changed only when a small district merges into a bigger one).</summary>
    public RuinNode? Parent { get; internal set; }
    public ulong Seed { get; }
    /// <summary>The people it serves: the settlement's population for the root, the cost of everything picked in it for
    /// a district, its own cost for a fixed-size node.</summary>
    public long Population { get; internal set; }
    /// <summary>How many fixed-size children with a cost were made in it (and under it), so far.</summary>
    public int Picks { get; internal set; }
    /// <summary>Children made under it so far, for their seeds.</summary>
    internal int Made;
    /// <summary>Its floor area (blocks²) once layout has given it space: its cells, or its box for a fixed-size type.</summary>
    public long Area { get; internal set; }
    /// <summary>The rule that expanded it; null for a room.</summary>
    public Rule? Rule { get; internal set; }
    public List<RuinNode> Children { get; } = new();

    internal RuinNode(NodeType type, RuinNode? parent, ulong seed, long population)
    {
        Type = type; Parent = parent; Seed = seed; Population = population;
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

    /// <summary>The tree as indented text, one line per node; fixed-size children of one type show their first in full
    /// and the count of the rest (all of them with <paramref name="full"/>).</summary>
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
        sb.Append($"  serves {Population:N0}");
        if (!IsRoom) sb.Append($", style {Style ?? "-"}");
        sb.AppendLine();
        if (full)
        {
            foreach (var c in Children) c.Describe(sb, depth + 1, 1, full);
            return;
        }
        foreach (var c in Children) if (c.Type.Size == null) c.Describe(sb, depth + 1, 1, full);
        foreach (var g in Children.Where(c => c.Type.Size != null).GroupBy(c => c.Type)) g.First().Describe(sb, depth + 1, g.Count(), full);
    }
}
