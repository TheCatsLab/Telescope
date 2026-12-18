using Cats.Telescope.VsExtension.Core.Enums;
using System.Collections.Generic;
using System.Text;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// One row of the resource tree, as far as copying the checked rows needs to see it.
/// </summary>
internal interface IClipboardTreeNode
{
    string Id { get; }

    ResourceNodeType Type { get; }

    bool IsSelected { get; }

    bool IsVisible { get; }

    bool IsExpanded { get; }

    IEnumerable<IClipboardTreeNode> Children { get; }
}

/// <summary>
/// Which copy button produced a clipboard payload.
/// </summary>
internal enum ClipboardCopyKind
{
    /// <summary>The tree button. Only rows that are checked and actually shown.</summary>
    Tree,

    /// <summary>The resource-name button in the details header.</summary>
    Name,

    /// <summary>The configuration-JSON button in the details header.</summary>
    Data,

    /// <summary>A value passed in, such as one environment variable.</summary>
    Value,

    /// <summary>No payload. A missing parameter is not a request to copy the tree.</summary>
    None
}

/// <summary>
/// The text a copy command puts on the clipboard, and which button it came from.
/// </summary>
internal readonly struct ClipboardCopyPlan
{
    public ClipboardCopyPlan(ClipboardCopyKind kind, string text)
    {
        Kind = kind;
        Text = text;
    }

    public ClipboardCopyKind Kind { get; }

    public string Text { get; }
}

/// <summary>
/// Decides what a copy command writes.
/// The tree button passes <see cref="TreeSelection"/>. A context-menu copy passes
/// the item text. A null parameter is neither: the shared context menu used to
/// clear its data context before the command ran, and null then copied every
/// checked node instead of the environment value.
/// </summary>
public static class ClipboardCopy
{
    /// <summary>
    /// Command parameter of the tree copy button.
    /// </summary>
    public static readonly object TreeSelection = new object();

    /// <summary>
    /// Command parameter of the resource-name button in the details header.
    /// A plain string is an environment or tag name, never this button.
    /// </summary>
    public static readonly object ResourceName = new object();

    /// <summary>
    /// Command parameter of the configuration-JSON button in the details header.
    /// </summary>
    public static readonly object ResourceData = new object();

    /// <summary>
    /// Builds the clipboard text for <paramref name="parameter"/>.
    /// An environment name or value is copied as itself, including when <paramref name="roots"/>
    /// has checked nodes. The tree text includes a checked row only when that row
    /// is on screen: the node is visible and every ancestor is expanded.
    /// </summary>
    internal static ClipboardCopyPlan Plan(
        object parameter,
        IEnumerable<IClipboardTreeNode> roots,
        string selectedId,
        string selectedData)
    {
        if (ReferenceEquals(parameter, TreeSelection))
            return new ClipboardCopyPlan(ClipboardCopyKind.Tree, FormatVisibleChecked(roots));

        if (ReferenceEquals(parameter, ResourceName))
            return new ClipboardCopyPlan(ClipboardCopyKind.Name, Line(selectedId));

        if (ReferenceEquals(parameter, ResourceData))
            return new ClipboardCopyPlan(ClipboardCopyKind.Data, Line(selectedData));

        if (parameter is null)
            return new ClipboardCopyPlan(ClipboardCopyKind.None, string.Empty);

        // A variable named "name" or "data" is that word, not the header button.
        return new ClipboardCopyPlan(ClipboardCopyKind.Value, Line(parameter.ToString()));
    }

    /// <summary>
    /// Checked rows that the tree is actually showing, top to bottom.
    /// A collapsed app's slots are omitted, and so is a slot hidden by the filter.
    /// </summary>
    internal static string FormatVisibleChecked(IEnumerable<IClipboardTreeNode> roots)
    {
        StringBuilder sb = new();

        if (roots != null)
        {
            foreach (IClipboardTreeNode root in roots)
                AppendVisibleChecked(root, ancestorsOpen: true, sb);
        }

        return sb.ToString();
    }

    private static void AppendVisibleChecked(IClipboardTreeNode node, bool ancestorsOpen, StringBuilder sb)
    {
        if (node is null)
            return;

        bool shown = ancestorsOpen && node.IsVisible;

        if (shown && node.IsSelected && node.Type != ResourceNodeType.Empty && node.Type != ResourceNodeType.Error)
            sb.Append('[').Append(node.Type).Append("] ").AppendLine(node.Id);

        // a collapsed or hidden row takes its children with it
        if (!shown || !node.IsExpanded || node.Children is null)
            return;

        foreach (IClipboardTreeNode child in node.Children)
            AppendVisibleChecked(child, ancestorsOpen: true, sb);
    }

    private static string Line(string text)
    {
        return (text ?? string.Empty) + System.Environment.NewLine;
    }
}
