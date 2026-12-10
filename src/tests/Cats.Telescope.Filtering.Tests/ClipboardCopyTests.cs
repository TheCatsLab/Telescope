using System.Collections.Generic;
using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Utils;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

public class ClipboardCopyTests
{
    [Fact]
    public void EnvironmentValue_IsCopiedEvenWhenTheTreeHasCheckedNodes()
    {
        CopyNode app = AppWithHiddenSlot();

        ClipboardCopyPlan plan = ClipboardCopy.Plan("from-the-slot-setting", new[] { app }, "app", "{ }");

        Assert.Equal(ClipboardCopyKind.Value, plan.Kind);
        Assert.Equal("from-the-slot-setting" + System.Environment.NewLine, plan.Text);
        Assert.DoesNotContain("staging", plan.Text);
        Assert.DoesNotContain("app-name", plan.Text);
    }

    [Fact]
    public void CapturedRowValue_IsCopiedEvenWhenTheTreeHasCheckedNodes()
    {
        var row = new KeyValuePair<string, string>("API_TOKEN", "secret-value");
        Assert.True(ContextMenuRow.TryCopyParameter(row, "Value", out object parameter));

        ClipboardCopyPlan plan = ClipboardCopy.Plan(parameter, new[] { AppWithHiddenSlot() }, "app", "{ }");

        Assert.Equal(ClipboardCopyKind.Value, plan.Kind);
        Assert.Equal("secret-value" + System.Environment.NewLine, plan.Text);
        Assert.DoesNotContain("staging", plan.Text);
    }

    [Fact]
    public void CapturedRowName_IsCopiedEvenWhenTheTreeHasCheckedNodes()
    {
        var row = new KeyValuePair<string, string>("API_TOKEN", "secret-value");
        Assert.True(ContextMenuRow.TryCopyParameter(row, "Key", out object parameter));

        ClipboardCopyPlan plan = ClipboardCopy.Plan(parameter, new[] { AppWithHiddenSlot() }, "app-id", "{ }");

        Assert.Equal(ClipboardCopyKind.Value, plan.Kind);
        Assert.Equal("API_TOKEN" + System.Environment.NewLine, plan.Text);
        Assert.DoesNotContain("secret-value", plan.Text);
        Assert.DoesNotContain("staging", plan.Text);
        Assert.DoesNotContain("app-id", plan.Text);
    }

    [Fact]
    public void VariableNamedName_IsNotReplacedByTheResourceName()
    {
        ClipboardCopyPlan plan = ClipboardCopy.Plan("name", new[] { AppWithHiddenSlot() }, "app-id", "{ }");

        Assert.Equal("name" + System.Environment.NewLine, plan.Text);
        Assert.DoesNotContain("app-id", plan.Text);
    }

    [Fact]
    public void ResourceNameButton_CopiesTheSelectedIdDespiteCheckedNodes()
    {
        ClipboardCopyPlan plan = ClipboardCopy.Plan(ClipboardCopy.ResourceName, new[] { AppWithHiddenSlot() }, "app-id", "{ }");

        Assert.Equal(ClipboardCopyKind.Name, plan.Kind);
        Assert.Equal("app-id" + System.Environment.NewLine, plan.Text);
        Assert.DoesNotContain("staging", plan.Text);
    }

    [Fact]
    public void MissingParameter_DoesNotCopyCheckedNodes()
    {
        ClipboardCopyPlan plan = ClipboardCopy.Plan(null, new[] { AppWithHiddenSlot() }, "app", "{ }");

        Assert.Equal(ClipboardCopyKind.None, plan.Kind);
        Assert.Equal(string.Empty, plan.Text);
    }

    [Fact]
    public void TreeCopy_OmitsACheckedSlotWhoseAppIsCollapsed()
    {
        CopyNode app = AppWithHiddenSlot();

        string text = ClipboardCopy.Plan(ClipboardCopy.TreeSelection, new[] { app }, null, null).Text;

        Assert.Equal("[Function] app-name" + System.Environment.NewLine, text);
    }

    [Fact]
    public void TreeCopy_IncludesACheckedSlotThatIsExpandedIntoView()
    {
        CopyNode slot = Slot("staging", selected: true, visible: true);
        CopyNode app = new CopyNode("app-name", ResourceNodeType.Function, selected: true, visible: true, expanded: true, slot);

        string text = ClipboardCopy.Plan(ClipboardCopy.TreeSelection, new[] { app }, null, null).Text;

        Assert.Equal(
            "[Function] app-name" + System.Environment.NewLine + "[DeploymentSlot] staging" + System.Environment.NewLine,
            text);
    }

    [Fact]
    public void TreeCopy_OmitsASlotHiddenByTheFilter()
    {
        CopyNode slot = Slot("staging", selected: true, visible: false);
        CopyNode app = new CopyNode("app-name", ResourceNodeType.Function, selected: true, visible: true, expanded: true, slot);

        string text = ClipboardCopy.Plan(ClipboardCopy.TreeSelection, new[] { app }, null, null).Text;

        Assert.Equal("[Function] app-name" + System.Environment.NewLine, text);
    }

    [Fact]
    public void TreeCopy_OmitsASlotUnderAHiddenAncestor()
    {
        CopyNode slot = Slot("staging", selected: true, visible: true);
        CopyNode app = new CopyNode("app-name", ResourceNodeType.Function, selected: true, visible: false, expanded: true, slot);

        string text = ClipboardCopy.Plan(ClipboardCopy.TreeSelection, new[] { app }, null, null).Text;

        Assert.Equal(string.Empty, text);
    }

    [Fact]
    public void TreeCopy_SkipsPlaceholderRows()
    {
        CopyNode loading = new CopyNode("Loading...", ResourceNodeType.Empty, selected: true, visible: true, expanded: false);
        CopyNode group = new CopyNode("rg", ResourceNodeType.ResourceGroup, selected: true, visible: true, expanded: true, loading);

        string text = ClipboardCopy.Plan(ClipboardCopy.TreeSelection, new[] { group }, null, null).Text;

        Assert.Equal("[ResourceGroup] rg" + System.Environment.NewLine, text);
    }

    private static CopyNode AppWithHiddenSlot()
    {
        CopyNode slot = Slot("staging", selected: true, visible: true);
        return new CopyNode("app-name", ResourceNodeType.Function, selected: true, visible: true, expanded: false, slot);
    }

    private static CopyNode Slot(string id, bool selected, bool visible)
    {
        return new CopyNode(id, ResourceNodeType.DeploymentSlot, selected, visible, expanded: false);
    }

    private sealed class CopyNode : IClipboardTreeNode
    {
        public CopyNode(string id, ResourceNodeType type, bool selected, bool visible, bool expanded, params CopyNode[] children)
        {
            Id = id;
            Type = type;
            IsSelected = selected;
            IsVisible = visible;
            IsExpanded = expanded;
            Children = children;
        }

        public string Id { get; }

        public ResourceNodeType Type { get; }

        public bool IsSelected { get; }

        public bool IsVisible { get; }

        public bool IsExpanded { get; }

        public IEnumerable<IClipboardTreeNode> Children { get; }
    }
}
