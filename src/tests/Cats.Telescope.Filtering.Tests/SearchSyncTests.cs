using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Utils;
using System;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

/// <summary>
/// The search box shows its progress strip while <see cref="SearchSync.IsPending"/> is
/// true. That strip is the only sign of when a search happens, so it has to cover the whole
/// time between a keystroke and the tree catching up with it, and stop when nothing will.
/// </summary>
public class SearchSyncTests
{
    private const FilterBy Name = FilterBy.ResourceName;
    private const FilterBy NameAndTags = FilterBy.ResourceName | FilterBy.ResourceTagKeys;
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
    private const StringComparison MatchCase = StringComparison.Ordinal;

    private static readonly SearchState Applied = new("api", Name, IgnoreCase, useRegex: false);

    [Fact]
    public void ATypedCharacterIsPendingUntilTheTreeCatchesUp()
    {
        Assert.False(SearchSync.IsPending(Applied, Applied, null, running: false));

        // the debounce pause and the pass belong to the new text, not to the one on screen
        Assert.True(SearchSync.IsPending(new SearchState("apis", Name, IgnoreCase, false), Applied, null, running: false));

        // clearing the box still has to unfilter the tree
        Assert.True(SearchSync.IsPending(new SearchState(null, Name, IgnoreCase, false), Applied, null, running: false));
    }

    [Fact]
    public void AnEmptyQueryIgnoresTheScopes()
    {
        // the box is empty at startup and while the scope chips are toggled without a query:
        // every node is shown whatever the scopes are, so there is nothing to wait for
        var empty = new SearchState("", NameAndTags, MatchCase, useRegex: true);
        var appliedEmpty = new SearchState(null, Name, IgnoreCase, useRegex: false);

        Assert.True(SearchSync.SameInput(empty, appliedEmpty));
        Assert.False(SearchSync.IsPending(empty, appliedEmpty, null, running: false));
    }

    [Fact]
    public void AChangedOptionIsPendingForAQuery()
    {
        Assert.True(SearchSync.IsPending(new SearchState("api", NameAndTags, IgnoreCase, false), Applied, null, running: false));
        Assert.True(SearchSync.IsPending(new SearchState("api", Name, MatchCase, false), Applied, null, running: false));
        Assert.True(SearchSync.IsPending(new SearchState("api", Name, IgnoreCase, true), Applied, null, running: false));
    }

    [Fact]
    public void RerunningTheAppliedSearchIsPending()
    {
        // nodes finished loading and the tree is being filtered for them
        Assert.True(SearchSync.IsPending(Applied, Applied, null, running: true));
    }

    [Fact]
    public void AFailedPassEndsTheProgress()
    {
        var appliedOther = new SearchState("other", Name, IgnoreCase, false);
        var failed = new SearchState("api", Name, IgnoreCase, false);

        // nothing is going to happen for this input any more
        Assert.False(SearchSync.IsPending(failed, appliedOther, failed, running: false));

        // typing on starts a new search, whatever became of the earlier one
        Assert.True(SearchSync.IsPending(new SearchState("apis", Name, IgnoreCase, false), appliedOther, failed, running: false));
    }
}
