using System;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// Places the hit marks on the vertical strip next to a document or a list:
/// one mark per row, however many hits share the row
/// </summary>
internal static class MatchMarkRows
{
    /// <summary>
    /// The height of one mark, which is also the pitch of the rows, so two marks never overlap
    /// </summary>
    public const double MarkHeight = 3;

    /// <summary>
    /// The top offset of the row holding the mark of the item at <paramref name="position"/>
    /// out of <paramref name="total"/>, on a strip <paramref name="usableHeight"/> high.
    /// An item past the end is clamped to the bottom row
    /// </summary>
    public static double RowTop(double position, int total, double usableHeight)
    {
        double top = Math.Min(position / Math.Max(1, total) * usableHeight, usableHeight);

        return (int)(top / MarkHeight) * MarkHeight;
    }

    /// <summary>
    /// How many distinct rows a strip <paramref name="usableHeight"/> high holds; once they
    /// all have a mark, the remaining hits change nothing on the strip
    /// </summary>
    public static int RowCount(double usableHeight)
    {
        return (int)(usableHeight / MarkHeight) + 1;
    }
}
