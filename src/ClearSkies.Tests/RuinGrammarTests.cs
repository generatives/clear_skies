using ClearSkies.Game.Ruins.Grammar;
using Xunit;

namespace ClearSkies.Tests;

public class RuinGrammarTests
{
    private const string Small = """
        root: Settlement
        types:
          Settlement: { style: grow }
          Town:       { areaPerPerson: 10 }
          House:      { style: split, size: { w: [10, 10], d: [10, 10], h: [5, 5] } }
          Room:       { size: { w: [4, 4], d: [4, 4], h: [5, 5] } }
          Hut:        { size: { w: [3, 3], d: [3, 3], h: [4, 4] } }
          Square:     { }
        rules:
          - type: Settlement
            children: [ { type: Town, share: 1 } ]
          - type: Town
            children:
              - { type: Square, share: 0.2 }
              - { type: House, share: 0.8, count: [1, 1000] }
            links: [ [Square, House, sparse] ]
            inherit: Square
          - type: House
            children: [ { type: Room, share: 0.5, count: [2, 2] } ]
        """;

    [Fact]
    public void TheGamesRulesLoadAndExpand()
    {
        var grammar = RuinGrammar.LoadDefault();
        var root = grammar.Expand(1337, 150_000, 16_000_000);
        Assert.Equal("Town", root.Type.Name);
        Assert.True(root.All().Count() > 100);
        Assert.All(root.All(), n => Assert.True(n.IsRoom || n.Style != null, $"{n.Type.Name} has children but no style"));
    }

    [Fact]
    public void TheSameSeedGivesTheSameTree()
    {
        var grammar = RuinGrammar.LoadDefault();
        Assert.Equal(grammar.Expand(7, 150_000, 16_000_000).Describe(full: true), grammar.Expand(7, 150_000, 16_000_000).Describe(full: true));
    }

    [Fact]
    public void ATownHasResidentialAndBazaarDistrictsJoinedUp()
    {
        var town = RuinGrammar.LoadDefault().Expand(1, 150_000, 16_000_000);
        int residential = town.Children.Count(c => c.Type.Name == "Residential"), bazaars = town.Children.Count(c => c.Type.Name == "Bazaar");
        Assert.InRange(residential, 3, 6);
        Assert.InRange(bazaars, 1, 3);
        Assert.Equal(residential * bazaars, town.Links.Count);
        Assert.Equal("Bazaar", town.Children[town.Inherit].Type.Name);
        Assert.Single(town.NeighbourLinks); // residential districts join their neighbours
        Assert.All(town.Children.Where(c => c.Type.Name == "Bazaar"), b => Assert.Single(b.NeighbourLinks));
    }

    [Fact]
    public void AreaIsThePopulationsNeedCappedByTheLand()
    {
        var grammar = RuinGrammar.Load(Small);
        Assert.Equal(10_000, grammar.Expand(1, 1_000, 1_000_000).Children[0].Area); // 1000 people x 10
        Assert.Equal(5_000, grammar.Expand(1, 1_000, 5_000).Children[0].Area);      // capped by the land
    }

    [Fact]
    public void CountedChildrenFillTheirShareAndLinkEveryCopy()
    {
        var town = RuinGrammar.Load(Small).Expand(1, 1_000, 1_000_000).Children[0];
        int houses = town.Children.Count(c => c.Type.Name == "House");
        Assert.Equal(80, houses); // 8000 blocks² / 100 a house
        Assert.Equal(houses, town.Links.Count);
        Assert.All(town.Links, l => Assert.Equal(LinkStrength.Sparse, l.Strength));
        Assert.Equal("Square", town.Children[town.Inherit].Type.Name);
        Assert.All(town.Children.Where(c => c.Type.Name == "House"), h => Assert.Equal(2, h.Children.Count));
    }

    [Fact]
    public void ANodeTooSmallForAnyRuleIsLeftAsARoom()
    {
        // 50 people x 10 = 500 blocks²: the Town rule needs a house (100) in 80% of it, so 125; this fits.
        // 5 people: 50 blocks² can't hold a house, so the town stays a room.
        var grammar = RuinGrammar.Load(Small);
        Assert.False(grammar.Expand(1, 50, 1_000_000).Children[0].IsRoom);
        Assert.True(grammar.Expand(1, 5, 1_000_000).Children[0].IsRoom);
    }

    [Theory]
    [InlineData("root: S\ntypes: { S: {} }\nrules: [ { type: S, children: [ { type: Nope, share: 1 } ] } ]", "no type 'Nope'")]
    [InlineData("root: S\ntypes: { S: {}, A: {} }\nrules: [ { type: S, children: [ { type: A, share: 0.7 }, { type: A, share: 0.7 } ] } ]", "over 1")]
    [InlineData("root: S\ntypes: { S: {}, A: {} }\nrules: [ { type: S, children: [ { type: A, share: 1 } ] }, { type: A, children: [ { type: S, share: 1 } ] } ]", "contains itself")]
    [InlineData("root: S\ntypes: { A: {} }\nrules: []", "root 'S'")]
    public void BadRulesSayWhatsWrong(string yaml, string message)
    {
        var e = Assert.Throws<FormatException>(() => RuinGrammar.Load(yaml));
        Assert.Contains(message, e.Message);
    }
}
