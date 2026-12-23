using System;
using System.Collections.Generic;
using Cats.Telescope.VsExtension.Core.Utils;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

/// <summary>
/// The mark strip next to a document holds one mark per row. A common search term in a
/// large document has thousands of hits; the strip must stay bounded by its own height.
/// </summary>
public class MatchMarkRowsTests
{
    private const double StripHeight = 297;

    [Fact]
    public void RowTop_LastItem_IsClampedToTheBottomRow()
    {
        double top = MatchMarkRows.RowTop(position: 500, total: 500, usableHeight: StripHeight);

        Assert.Equal(StripHeight, top);
    }

    [Fact]
    public void RowTop_ItemPastTheEnd_StaysOnTheStrip()
    {
        double top = MatchMarkRows.RowTop(position: 900, total: 500, usableHeight: StripHeight);

        Assert.Equal(StripHeight, top);
    }

    [Fact]
    public void RowTop_NeighbouringItems_ShareARow()
    {
        // lines 3 and 4 of a thousand-page document are a fraction of a pixel apart
        double first = MatchMarkRows.RowTop(position: 3, total: 100000, usableHeight: StripHeight);
        double second = MatchMarkRows.RowTop(position: 4, total: 100000, usableHeight: StripHeight);

        Assert.Equal(first, second);
    }

    [Fact]
    public void RowTop_DistantItems_GetDifferentRows()
    {
        double first = MatchMarkRows.RowTop(position: 1, total: 101, usableHeight: StripHeight);
        double middle = MatchMarkRows.RowTop(position: 51, total: 101, usableHeight: StripHeight);
        double last = MatchMarkRows.RowTop(position: 101, total: 101, usableHeight: StripHeight);

        Assert.True(first < middle);
        Assert.True(middle < last);
    }

    [Fact]
    public void RowTop_AnyDistribution_UsesAtMostRowCountRows()
    {
        // every line of a large document hits, and so does every line of a list
        HashSet<double> rows = new();

        for (int line = 1; line <= 50000; line++)
            rows.Add(MatchMarkRows.RowTop(line, 50000, StripHeight));

        Assert.Equal(MatchMarkRows.RowCount(StripHeight), rows.Count);
    }

    [Fact]
    public void RowTop_TopOffsets_AreWholeMarkHeights()
    {
        for (int line = 1; line <= 400; line++)
        {
            double top = MatchMarkRows.RowTop(line, 400, StripHeight);

            Assert.Equal(0, top % MatchMarkRows.MarkHeight);
            Assert.InRange(top, 0, StripHeight);
        }
    }

    [Fact]
    public void RowCount_ShortStrip_HoldsAtLeastOneRow()
    {
        Assert.Equal(1, MatchMarkRows.RowCount(0));
        Assert.Equal(1, MatchMarkRows.RowCount(1));
        Assert.Equal(2, MatchMarkRows.RowCount(MatchMarkRows.MarkHeight));
    }
}
