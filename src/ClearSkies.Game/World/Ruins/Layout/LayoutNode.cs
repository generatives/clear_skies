using ClearSkies.Game.Generation;
using ClearSkies.Game.Ruins.Grammar;

namespace ClearSkies.Game.Ruins.Layout;

/// <summary>A box of cells, I0..I1-1 by J0..J1-1, from layer <see cref="Bottom"/> up through <see cref="Layers"/> layers;
/// the room in it stands <see cref="Height"/> blocks from the bottom layer's floor.</summary>
public readonly record struct CellBox(int I0, int J0, int I1, int J1, int Bottom, int Layers, int Height)
{
    public int Width => I1 - I0;
    public int Depth => J1 - J0;
    public int Top => Bottom - Layers + 1;
}

/// <summary>
/// A node of the settlement's tree as layout sees it: the cells its parent gave it, its doorways (<see cref="Ports"/>,
/// placed by its parent), and the doors its own layout made. A fixed-size child also has its <see cref="Box"/>.
/// </summary>
public sealed class LayoutNode
{
    public RuinNode Node { get; }
    public int Id { get; }
    public LayoutNode? Parent { get; }
    public List<LayoutNode> Children { get; } = [];
    /// <summary>Cells it was given. Some may have gone on to its children (or an entrance) since: its own are those whose
    /// owner is still <see cref="Id"/>.</summary>
    public List<int> Cells { get; } = [];
    public List<Port> Ports { get; } = [];
    /// <summary>Doors its layout cut: each between two side-by-side cells on one layer.</summary>
    public List<(int A, int B)> Doors { get; } = [];
    public CellBox? Box { get; init; }

    internal LayoutNode(RuinNode node, int id, LayoutNode? parent) { Node = node; Id = id; Parent = parent; }

    /// <summary>Dropped from the layout: a room nothing could reach (its cells went back to its parent).</summary>
    public bool Dropped { get; internal set; }
    /// <summary>Carved as one room: a node with no children of its own.</summary>
    public bool IsRoom => Node.IsRoom && Box != null && !Dropped;
    public override string ToString() => $"{Node.Type.Name}#{Id}";
}

/// <summary>Seeded random draws for layout.</summary>
public sealed class Rng(ulong seed)
{
    private SplitMix64Rng _rng = new(seed);
    public float Float() => _rng.NextFloat01();
    /// <summary>A whole number from <paramref name="min"/> to <paramref name="max"/>, both included.</summary>
    public int Int(int min, int max) => max <= min ? min : min + (int)(_rng.NextUInt64() % (ulong)(max - min + 1));
    public bool Chance(float p) => _rng.NextFloat01() < p;
    public void Shuffle<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int k = Int(0, i);
            (list[i], list[k]) = (list[k], list[i]);
        }
    }
}
