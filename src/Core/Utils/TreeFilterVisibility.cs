using System.Collections.Generic;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// One node in a filter visibility walk. The Visual Studio tree adapts
/// <c>ResourceNode</c> to this; tests use a fake. Match flags are the node's
/// own results and are not rewritten when a relative is shown or hidden.
/// </summary>
internal interface IFilterTreeNode
{
    /// <summary>
    /// Subscription or resource group. Containers are not name-search hits;
    /// they only stay visible when something inside them is.
    /// </summary>
    bool IsContainer { get; }

    /// <summary>
    /// The node itself matched the active query on any scope.
    /// </summary>
    bool SelfMatched { get; }

    /// <summary>
    /// The node itself matched on the resource-name scope.
    /// </summary>
    bool NameMatched { get; }

    IReadOnlyList<IFilterTreeNode> FilterChildren { get; }

    /// <summary>
    /// Applies the walk's decision. <paramref name="isExpanded"/> false leaves a
    /// non-container's expansion alone so a leaf the user opened stays open;
    /// containers always take the value, which closes a group nothing matched.
    /// </summary>
    void ApplyFilterVisibility(bool isVisible, bool isExpanded);
}

/// <summary>
/// Decides which tree nodes stay on screen for one filter pass.
/// A resource-name hit shows that node and every descendant (slots and nested
/// resources) even when those descendants do not match. Every other scope keeps
/// the previous rule: a node is shown when it matches or it is the path to a match.
/// </summary>
internal static class TreeFilterVisibility
{
    public static bool Apply(IFilterTreeNode node, bool hasQuery, bool revealedByNamedAncestor = false)
    {
        if (node is null)
            return false;

        if (node.IsContainer)
            return ApplyContainer(node, hasQuery, revealedByNamedAncestor);

        // A name hit reveals this node and everything under it. An ancestor's
        // name hit does the same. Other scopes do not.
        bool revealDescendants = revealedByNamedAncestor || (hasQuery && node.NameMatched);
        bool anyDescendantVisible = false;

        IReadOnlyList<IFilterTreeNode> children = node.FilterChildren;
        if (children != null)
        {
            foreach (IFilterTreeNode child in children)
            {
                if (Apply(child, hasQuery, revealDescendants) && !anyDescendantVisible)
                    anyDescendantVisible = true;
            }
        }

        bool visible = !hasQuery || node.SelfMatched || anyDescendantVisible || revealedByNamedAncestor;

        // Open a name hit even before its children have loaded, so the expand
        // loads the slots. Open a path that leads to a match, as before.
        bool expand = hasQuery && (anyDescendantVisible || revealDescendants);
        node.ApplyFilterVisibility(visible, expand);
        return visible;
    }

    /// <summary>
    /// A shown node counts toward "N of M apps match" only when it matched
    /// itself. Children revealed by a parent's name, and parents shown only
    /// as the path to a match, do not.
    /// </summary>
    public static bool CountsAsMatch(bool isVisible, bool selfMatched) => isVisible && selfMatched;

    private static bool ApplyContainer(IFilterTreeNode node, bool hasQuery, bool revealedByNamedAncestor)
    {
        bool anyChildVisible = false;
        IReadOnlyList<IFilterTreeNode> children = node.FilterChildren;

        if (children != null)
        {
            foreach (IFilterTreeNode child in children)
            {
                if (Apply(child, hasQuery, revealedByNamedAncestor) && !anyChildVisible)
                    anyChildVisible = true;
            }
        }

        bool hasChildren = children != null && children.Count > 0;

        if (!hasQuery)
        {
            bool visible = hasChildren;
            node.ApplyFilterVisibility(visible, visible);
            return anyChildVisible;
        }

        // A container's own name is not a search hit. It stays only when a
        // descendant is visible, or an ancestor resource matched by name.
        bool shown = anyChildVisible || revealedByNamedAncestor;
        node.ApplyFilterVisibility(shown, shown);
        return shown;
    }
}
