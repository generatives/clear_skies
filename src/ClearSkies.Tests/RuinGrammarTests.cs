using ClearSkies.Game.Ruins.Grammar;
using Xunit;

namespace ClearSkies.Tests;

public class RuinGrammarTests
{
    private const string Small = """
        root: Town
        types:
          Town:   { style: grow, areaPerPerson: 10 }
          Square: { }
          House:  { style: split, size: { w: [10, 10], d: [10, 10], h: [5, 5] } }
          Room:   { size: { w: [4, 4], d: [4, 4], h: [5, 5] } }
        rules:
          - type: Town
            children:
              - { type: Square, share: 0.2, count: [2, 2] }
              - { type: House, fill: 0.8 }
          - type: House
            children: [ { type: Room, count: [2, 2] } ]
        """;

    [Fact]
    public void TheGamesRulesLoadAndExpand()
    {
        var root = RuinGrammar.LoadDefault().Expand(1337, 150_000, 16_000_000);
        Assert.Equal("Town", root.Type.Name);
        Assert.All(root.All(), n => Assert.True(n.IsRoom || n.Style != null, $"{n.Type.Name} has children but no style"));
    }

    [Fact]
    public void TheSameSeedGivesTheSameTree()
    {
        var grammar = RuinGrammar.LoadDefault();
        Assert.Equal(grammar.Expand(7, 150_000, 16_000_000).Describe(full: true), grammar.Expand(7, 150_000, 16_000_000).Describe(full: true));
    }

    [Fact]
    public void ATownHasResidentialAndBazaarDistrictsThatAskForRoomsAndHalls()
    {
        var town = RuinGrammar.LoadDefault().Expand(1, 150_000, 16_000_000);
        Assert.Equal(6_000_000, town.Area); // 150k people x 40
        Assert.InRange(town.Children.Count(c => c.Type.Name == "Residential"), 3, 6);
        Assert.InRange(town.Children.Count(c => c.Type.Name == "Bazaar"), 1, 3);
        Assert.All(town.Children, d => Assert.Equal(d.Type.Name == "Bazaar" ? "MarketHall" : "Room", Assert.Single(d.Requests).Type.Name));
        Assert.All(town.Children, d => Assert.Empty(d.Children)); // layout places them
    }

    [Fact]
    public void AreaIsThePopulationsNeedCappedByTheLand()
    {
        var grammar = RuinGrammar.Load(Small);
        Assert.Equal(10_000, grammar.Expand(1, 1_000, 1_000_000).Area); // 1000 people x 10
        Assert.Equal(5_000, grammar.Expand(1, 1_000, 5_000).Area);      // capped by the land
    }

    [Fact]
    public void FlexibleChildrenSplitTheirShareAndFixedSizeOnesWaitForLayout()
    {
        var grammar = RuinGrammar.Load(Small);
        var town = grammar.Expand(1, 1_000, 1_000_000);
        Assert.Equal(2, town.Children.Count);
        Assert.All(town.Children, sq => Assert.Equal(1_000, sq.Area)); // 20% of 10,000 over 2 squares
        var house = Assert.Single(town.Requests);
        Assert.Equal(0.8f, house.Fill);

        var placed = grammar.Place(town, house, 10, 10);
        Assert.Equal(100, placed.Area);
        Assert.Same(town, placed.Parent);
        Assert.Equal(2, Assert.Single(placed.Requests).Count.Min); // a house asks for 2 rooms
    }

    [Fact]
    public void ANodeTooSmallForAnyRuleIsLeftAsARoom()
    {
        // 50 people x 10 = 500 blocks², room for a house (100) in 80% of it; 5 people's 50 blocks² isn't.
        var grammar = RuinGrammar.Load(Small);
        Assert.False(grammar.Expand(1, 50, 1_000_000).IsRoom);
        Assert.True(grammar.Expand(1, 5, 1_000_000).IsRoom);
    }

    [Theory]
    [InlineData("root: S\ntypes: { S: {} }\nrules: [ { type: S, children: [ { type: Nope, share: 1 } ] } ]", "no type 'Nope'")]
    [InlineData("root: S\ntypes: { S: {}, A: {} }\nrules: [ { type: S, children: [ { type: A, share: 0.7 }, { type: A, share: 0.7 } ] } ]", "over 1")]
    [InlineData("root: S\ntypes: { S: {}, A: {} }\nrules: [ { type: S, children: [ { type: A, share: 1 } ] }, { type: A, children: [ { type: S, share: 1 } ] } ]", "contains itself")]
    [InlineData("root: S\ntypes: { A: {} }\nrules: []", "root 'S'")]
    [InlineData("root: S\ntypes: { S: {}, A: { size: { w: [1, 2], d: [1, 2], h: [1, 2] } } }\nrules: [ { type: S, children: [ { type: A, share: 0.5 } ] } ]", "use fill or count")]
    [InlineData("root: S\ntypes: { S: {}, A: {} }\nrules: [ { type: S, children: [ { type: A, fill: 0.5 } ] } ]", "use share")]
    public void BadRulesSayWhatsWrong(string yaml, string message)
    {
        var e = Assert.Throws<FormatException>(() => RuinGrammar.Load(yaml));
        Assert.Contains(message, e.Message);
    }
}
