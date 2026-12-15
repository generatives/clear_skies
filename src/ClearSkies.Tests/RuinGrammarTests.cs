using ClearSkies.Game.Ruins.Grammar;
using Xunit;

namespace ClearSkies.Tests;

public class RuinGrammarTests
{
    private const string Small = """
        root: Town
        types:
          Town:   { style: grow }
          Ward:   { style: grow, serves: [100, 300] }
          Square: { }
          House:  { style: grow, size: { w: [10, 10], d: [10, 10], h: [5, 5] } }
          Room:   { size: { w: [4, 4], d: [4, 4], h: [5, 5] } }
        rules:
          - type: Town
            children:
              - { type: Ward }
              - { type: Square, count: [2, 2] }
          - type: Ward
            children: [ { type: House, per: 10 } ]
          - type: House
            children: [ { type: Room, count: [2, 2] } ]
        """;

    [Fact]
    public void TheGamesRulesLoadAndExpand()
    {
        var root = RuinGrammar.LoadDefault().Expand(1337, 2_000);
        Assert.Equal("Town", root.Type.Name);
        Assert.All(root.All(), n => Assert.True(n.IsRoom || n.Style != null, $"{n.Type.Name} has children but no style"));
    }

    [Fact]
    public void TheSameSeedGivesTheSameTree()
    {
        var grammar = RuinGrammar.LoadDefault();
        Assert.Equal(grammar.Expand(7, 5_000).Describe(full: true), grammar.Expand(7, 5_000).Describe(full: true));
    }

    [Fact]
    public void ATownsDistrictsServeEveryoneAndAskForRoomsPerPerson()
    {
        var town = RuinGrammar.LoadDefault().Expand(1, 2_000);
        var bazaars = town.Children.Where(c => c.Type.Name == "Bazaar").ToList();
        var homes = town.Children.Where(c => c.Type.Name == "Residential").ToList();
        Assert.Equal(2_000, bazaars.Sum(d => d.Population));
        Assert.Equal(2_000, homes.Sum(d => d.Population));
        // A market hall per 100 people, a room per 6, counted exactly.
        Assert.All(bazaars, d => Assert.Equal((int)Math.Ceiling(d.Population / 100.0), Assert.Single(d.Requests).Count));
        Assert.All(homes, d => Assert.Equal((int)Math.Ceiling(d.Population / 6.0), Assert.Single(d.Requests).Count));
        Assert.All(town.Children, d => Assert.Empty(d.Children)); // layout places them
    }

    [Fact]
    public void DistrictsAreSizedWithinTheirRangeAndTheLastOneTakesTheRest()
    {
        var grammar = RuinGrammar.Load(Small);
        for (ulong seed = 0; seed < 20; seed++)
        {
            var wards = grammar.Expand(seed, 1_000).Children.Where(c => c.Type.Name == "Ward").ToList();
            Assert.Equal(1_000, wards.Sum(w => w.Population));
            Assert.All(wards, w => Assert.InRange(w.Population, 100, 300 + 99)); // (a last one under 100 joins the one before)
        }
        // Fewer people than a ward's least: one ward for them all.
        Assert.Equal(50, Assert.Single(grammar.Expand(1, 50).Children, c => c.Type.Name == "Ward").Population);
    }

    [Fact]
    public void CountCopiesShareThePeopleAndFixedSizeOnesWaitForLayout()
    {
        var grammar = RuinGrammar.Load(Small);
        var town = grammar.Expand(1, 1_000);
        var squares = town.Children.Where(c => c.Type.Name == "Square").ToList();
        Assert.Equal(2, squares.Count);
        Assert.All(squares, s => Assert.Equal(500, s.Population));
        var ward = town.Children.First(c => c.Type.Name == "Ward");
        var houses = Assert.Single(ward.Requests);
        Assert.Equal((int)Math.Ceiling(ward.Population / 10.0), houses.Count);

        var placed = grammar.Place(ward, houses, 10, 10);
        Assert.Equal(100, placed.Area);
        Assert.Same(ward, placed.Parent);
        Assert.Equal(2, Assert.Single(placed.Requests).Count); // a house asks for 2 rooms
    }

    [Theory]
    [InlineData("root: S\ntypes: { S: {} }\nrules: [ { type: S, children: [ { type: Nope } ] } ]", "no type 'Nope'")]
    [InlineData("root: S\ntypes: { S: {}, A: {} }\nrules: [ { type: S, children: [ { type: A } ] }, { type: A, children: [ { type: S } ] } ]", "contains itself")]
    [InlineData("root: S\ntypes: { A: {} }\nrules: []", "root 'S'")]
    [InlineData("root: S\ntypes: { S: {}, A: { size: { w: [1, 2], d: [1, 2], h: [1, 2] } } }\nrules: [ { type: S, children: [ { type: A } ] } ]", "needs per or count")]
    [InlineData("root: S\ntypes: { S: {}, A: { size: { w: [1, 2], d: [1, 2], h: [1, 2] } } }\nrules: [ { type: S, children: [ { type: A, serves: [1, 2] } ] } ]", "use per or count")]
    [InlineData("root: S\ntypes: { S: {}, A: {} }\nrules: [ { type: S, children: [ { type: A, per: 5 } ] } ]", "per is for fixed-size")]
    [InlineData("root: S\ntypes: { S: {}, A: { serves: [0, 5] } }\nrules: []", "at least 1 person")]
    public void BadRulesSayWhatsWrong(string yaml, string message)
    {
        var e = Assert.Throws<FormatException>(() => RuinGrammar.Load(yaml));
        Assert.Contains(message, e.Message);
    }
}
