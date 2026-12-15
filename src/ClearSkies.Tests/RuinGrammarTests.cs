using ClearSkies.Game.Ruins.Grammar;
using Xunit;

namespace ClearSkies.Tests;

public class RuinGrammarTests
{
    // A town of wards, an optional garrison whose barracks house people too, and houses of two rooms.
    private const string Small = """
        root: Town
        types:
          Town:     { style: grow, budget: { residential: 1 } }
          Ward:     { style: grow }
          Garrison: { style: grow }
          House:    { style: grow, size: { w: [10, 10], d: [10, 10], h: [5, 5] }, cost: { residential: 4 } }
          Barracks: { size: { w: [20, 20], d: [20, 20], h: [5, 5] }, cost: { residential: 40 } }
          Room:     { size: { w: [4, 4], d: [4, 4], h: [5, 5] } }
        rules:
          - type: Town
            children:
              - { type: Ward, count: 1+, weight: 0.05 }
              - { type: Garrison, count: 0-1, weight: 0.001 }
          - type: Ward
            children: [ { type: House, count: "*" } ]
          - type: Garrison
            children: [ { type: Barracks, count: 3+ } ]
          - type: House
            children: [ { type: Room, count: 2 } ]
        """;

    private static int Count(RuinNode n, string type) =>
        n.All().Sum(x => x.Requests.Where(r => r.Type.Name == type).Sum(r => r.Count));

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

    [Theory]
    [InlineData(1UL)]
    [InlineData(2UL)]
    [InlineData(3UL)]
    public void ATownSpendsItsBudgetsOnRoomsAndHalls(ulong seed)
    {
        var town = RuinGrammar.LoadDefault().Expand(seed, 2_000);
        // A room per 6 people, a market hall per 100, as many as the budgets hold.
        Assert.Equal(2_000 / 6, Count(town, "Room"));
        Assert.Equal(2_000 / 100, Count(town, "MarketHall"));
        Assert.Contains(town.Children, c => c.Type.Name == "Residential");
        Assert.Contains(town.Children, c => c.Type.Name == "Bazaar");
        // Every district holds something, and serves what was picked in it.
        Assert.All(town.Children, d =>
        {
            Assert.NotEmpty(d.Requests);
            Assert.Equal(d.Requests.Sum(r => r.Count * r.Type.Cost!.Sum()), d.Population);
        });
    }

    [Fact]
    public void SomeTownsGetSeveralDistrictsOfAKind()
    {
        var grammar = RuinGrammar.LoadDefault();
        var counts = Enumerable.Range(0, 20).Select(s => grammar.Expand((ulong)s, 2_000).Children.Count(c => c.Type.Name == "Residential")).ToList();
        Assert.Contains(counts, c => c == 1 || c == 2);
        Assert.Contains(counts, c => c >= 3);
    }

    [Fact]
    public void MinimumsAreMadeAtOnceAndChargeTheBudget()
    {
        var grammar = RuinGrammar.Load(Small);
        for (ulong seed = 0; seed < 40; seed++)
        {
            var town = grammar.Expand(seed, 300);
            Assert.Contains(town.Children, c => c.Type.Name == "Ward"); // 1+
            var garrisons = town.Children.Where(c => c.Type.Name == "Garrison").ToList();
            Assert.True(garrisons.Count <= 1); // 0-1
            int barracks = Count(town, "Barracks");
            if (garrisons.Count == 1) Assert.True(barracks >= 3);
            // Barracks house 40, houses 4: together all 300 (a garrison is only founded if its 3 barracks fit).
            Assert.Equal(300, barracks * 40 + Count(town, "House") * 4);
        }
    }

    [Fact]
    public void ADistrictOnlyTakesARuleWhoseMinimumFits()
    {
        // Ward has a big rule (10 houses at once) and a small one (1); with 20 people only the small one fits.
        var grammar = RuinGrammar.Load("""
            root: Town
            types:
              Town:  { style: grow, budget: { residential: 1 } }
              Ward:  { style: grow }
              House: { size: { w: [10, 10], d: [10, 10], h: [5, 5] }, cost: { residential: 4 } }
            rules:
              - { type: Town, children: [ { type: Ward, count: 1+ } ] }
              - { type: Ward, weight: 1000, children: [ { type: House, count: 10+ } ] }
              - { type: Ward, weight: 1, children: [ { type: House, count: 1+ } ] }
            """);
        for (ulong seed = 0; seed < 20; seed++)
        {
            var town = grammar.Expand(seed, 20);
            Assert.All(town.Children, w => Assert.Equal(1, w.Rule!.Children[0].Min));
            Assert.Equal(5, Count(town, "House"));
        }
        // With plenty of people the big rule is (nearly) always picked.
        Assert.Equal(10, grammar.Expand(1, 1_000).Children[0].Rule!.Children[0].Min);
    }

    [Fact]
    public void SpaceLimitsThePicks()
    {
        var grammar = RuinGrammar.Load(Small);
        var town = grammar.Expand(1, 10_000, (_, t) => t.Name == "House" ? 1 : 10, 50);
        Assert.InRange(Count(town, "House") + 10 * Count(town, "Barracks"), 1, 50);
    }

    [Fact]
    public void LayoutGrowsAPlacedHouseItsRooms()
    {
        var grammar = RuinGrammar.Load(Small);
        var ward = grammar.Expand(1, 1_000).Children.First(c => c.Type.Name == "Ward");
        var houses = Assert.Single(ward.Requests);
        var placed = grammar.Place(ward, houses, 10, 10);
        Assert.Equal(100, placed.Area);
        Assert.Same(ward, placed.Parent);
        Assert.Equal(2, Assert.Single(placed.Requests).Count); // a house has 2 rooms
    }

    [Theory]
    [InlineData("root: S\ntypes: { S: { budget: { a: 1 } } }\nrules: [ { type: S, children: [ { type: Nope } ] } ]", "no type 'Nope'")]
    [InlineData("root: S\ntypes: { S: { budget: { a: 1 } }, A: {} }\nrules: [ { type: S, children: [ { type: A } ] }, { type: A, children: [ { type: S } ] } ]", "contains itself")]
    [InlineData("root: S\ntypes: { A: {} }\nrules: []", "root 'S'")]
    [InlineData("root: S\ntypes: { S: {} }\nrules: []", "no budget")]
    [InlineData("root: S\ntypes: { S: { budget: { a: 1 } }, A: {} }\nrules: [ { type: S, children: [ { type: A, count: 3-1 } ] } ]", "count '3-1'")]
    [InlineData("root: S\ntypes: { S: { budget: { a: 1 } }, A: {} }\nrules: [ { type: S, children: [ { type: A, count: lots } ] } ]", "count 'lots'")]
    [InlineData("root: S\ntypes: { S: { budget: { a: 1 } }, A: { cost: { a: 2 } } }\nrules: []", "only a fixed-size type has a cost")]
    public void BadRulesSayWhatsWrong(string yaml, string message)
    {
        var e = Assert.Throws<FormatException>(() => RuinGrammar.Load(yaml));
        Assert.Contains(message, e.Message);
    }
}
