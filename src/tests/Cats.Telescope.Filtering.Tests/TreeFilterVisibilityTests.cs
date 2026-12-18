using System.Collections.Generic;
using Cats.Telescope.VsExtension.Core.Utils;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

public class TreeFilterVisibilityTests
{
    [Fact]
    public void NameMatch_ShowsChildrenAndNestedDescendants_WithoutCountingThem()
    {
        FakeNode grandchild = Node();
        FakeNode slot = Node(children: new[] { grandchild });
        FakeNode app = Node(selfMatched: true, nameMatched: true, matchCount: 1, children: new[] { slot });

        TreeFilterVisibility.Apply(app, hasQuery: true);

        Assert.True(app.Visible);
        Assert.True(app.Expanded);
        Assert.True(slot.Visible);
        Assert.True(slot.Expanded);
        Assert.True(grandchild.Visible);
        Assert.False(slot.SelfMatched);
        Assert.False(grandchild.SelfMatched);
        Assert.Equal(1, VisibleOwnMatches(app));
        Assert.False(TreeFilterVisibility.CountsAsMatch(slot.Visible, slot.SelfMatched));
        Assert.True(TreeFilterVisibility.CountsAsMatch(app.Visible, app.SelfMatched));
    }

    [Fact]
    public void NameMatch_ExpandsTheResource_WhenChildrenAreNotLoadedYet()
    {
        FakeNode app = Node(selfMatched: true, nameMatched: true, matchCount: 1);

        TreeFilterVisibility.Apply(app, hasQuery: true);

        Assert.True(app.Visible);
        Assert.True(app.Expanded);
        Assert.Equal(1, VisibleOwnMatches(app));
    }

    [Fact]
    public void ChildMatch_ShowsTheParentPath_AndHidesTheUnmatchedSibling()
    {
        FakeNode staging = Node(selfMatched: true, nameMatched: true, matchCount: 1);
        FakeNode production = Node(matchCount: 4);
        FakeNode app = Node(children: new[] { staging, production });
        FakeNode group = Container(app);

        TreeFilterVisibility.Apply(group, hasQuery: true);

        Assert.True(group.Visible);
        Assert.True(group.Expanded);
        Assert.True(app.Visible);
        Assert.True(app.Expanded);
        Assert.False(app.SelfMatched);
        Assert.True(staging.Visible);
        Assert.False(production.Visible);
        Assert.Equal(1, VisibleOwnMatches(group));
    }

    [Fact]
    public void OtherScopeMatch_DoesNotShowUnmatchedChildren()
    {
        FakeNode slot = Node(matchCount: 2);
        FakeNode app = Node(selfMatched: true, nameMatched: false, matchCount: 3, children: new[] { slot });

        TreeFilterVisibility.Apply(app, hasQuery: true);

        Assert.True(app.Visible);
        Assert.False(app.Expanded);
        Assert.False(slot.Visible);
        Assert.Equal(3, VisibleOwnMatches(app));
        Assert.False(TreeFilterVisibility.CountsAsMatch(slot.Visible, slot.SelfMatched));
    }

    [Fact]
    public void ChildMatchOnAnotherScope_ShowsThePath_AndHidesTheUnmatchedSibling()
    {
        FakeNode staging = Node(selfMatched: true, nameMatched: false, matchCount: 1);
        FakeNode production = Node(matchCount: 1);
        FakeNode app = Node(children: new[] { staging, production });

        TreeFilterVisibility.Apply(app, hasQuery: true);

        Assert.True(app.Visible);
        Assert.True(app.Expanded);
        Assert.True(staging.Visible);
        Assert.False(production.Visible);
        Assert.Equal(1, VisibleOwnMatches(app));
    }

    [Fact]
    public void ContainerNameFlag_DoesNotRevealEveryChild()
    {
        FakeNode unmatched = Node(matchCount: 5);
        FakeNode matched = Node(selfMatched: true, nameMatched: false, matchCount: 1);
        FakeNode group = new FakeNode(isContainer: true, selfMatched: false, nameMatched: true, matchCount: 0, unmatched, matched);

        TreeFilterVisibility.Apply(group, hasQuery: true);

        Assert.False(unmatched.Visible);
        Assert.True(matched.Visible);
        Assert.True(group.Visible);
        Assert.Equal(1, VisibleOwnMatches(group));
    }

    [Fact]
    public void NoQuery_ShowsTheLoadedTree()
    {
        FakeNode slot = Node();
        FakeNode app = Node(children: new[] { slot });
        FakeNode group = Container(app);

        TreeFilterVisibility.Apply(group, hasQuery: false);

        Assert.True(group.Visible);
        Assert.True(group.Expanded);
        Assert.True(app.Visible);
        Assert.True(slot.Visible);
        Assert.False(app.Expanded);
    }

    private static int VisibleOwnMatches(FakeNode node)
    {
        int total = TreeFilterVisibility.CountsAsMatch(node.Visible, node.SelfMatched) ? node.MatchCount : 0;

        foreach (FakeNode child in node.Children)
            total += VisibleOwnMatches(child);

        return total;
    }

    private static FakeNode Container(params FakeNode[] children) =>
        new FakeNode(isContainer: true, selfMatched: false, nameMatched: false, matchCount: 0, children);

    private static FakeNode Node(bool selfMatched = false, bool nameMatched = false, int matchCount = 0, params FakeNode[] children) =>
        new FakeNode(isContainer: false, selfMatched, nameMatched, matchCount, children);

    private sealed class FakeNode : IFilterTreeNode
    {
        public FakeNode(bool isContainer, bool selfMatched, bool nameMatched, int matchCount, params FakeNode[] children)
        {
            IsContainer = isContainer;
            SelfMatched = selfMatched;
            NameMatched = nameMatched;
            MatchCount = matchCount;
            Children = children ?? System.Array.Empty<FakeNode>();
        }

        public bool IsContainer { get; }

        public bool SelfMatched { get; }

        public bool NameMatched { get; }

        public int MatchCount { get; }

        public FakeNode[] Children { get; }

        public IReadOnlyList<IFilterTreeNode> FilterChildren => Children;

        public bool Visible { get; private set; }

        public bool Expanded { get; private set; }

        public void ApplyFilterVisibility(bool isVisible, bool isExpanded)
        {
            Visible = isVisible;
            Expanded = isExpanded;
        }
    }
}
