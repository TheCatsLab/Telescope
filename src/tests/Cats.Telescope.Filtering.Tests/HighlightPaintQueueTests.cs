using Cats.Telescope.VsExtension.Core.Utils;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

/// <summary>
/// The queue flag is the last answer from <see cref="HighlightPaintQueue.IsDifferent"/>.
/// A paint that clears inlines and writes them back must end with the flag clear.
/// A name that actually changed while the paint was running must stay queued.
/// </summary>
public class HighlightPaintQueueTests
{
    [Fact]
    public void RebuildingInlinesEndsWithTheQueueClear()
    {
        const string painted = "app-name";

        bool queued = HighlightPaintQueue.IsDifferent(painted, "");
        Assert.True(queued);

        queued = HighlightPaintQueue.IsDifferent(painted, painted);
        Assert.False(queued);
    }

    [Fact]
    public void ANewNameThatArrivesDuringThePaintStaysQueued()
    {
        const string painted = "app-name";

        bool queued = HighlightPaintQueue.IsDifferent(painted, "");
        queued = HighlightPaintQueue.IsDifferent(painted, "other-app");

        Assert.True(queued);
        Assert.True(HighlightPaintQueue.IsDifferent(painted, null));
        Assert.False(HighlightPaintQueue.IsDifferent(null, null));
    }
}
