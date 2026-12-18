using System;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// Decides whether a highlight paint has to run again.
/// Rebuilding a TextBlock's inlines reports an empty string and then the same
/// text. Those echoes must not keep a refresh queued, or the paint calls itself
/// until the stack overflows.
/// </summary>
internal static class HighlightPaintQueue
{
    /// <summary>
    /// True when <paramref name="incoming"/> is a different source value than the
    /// text already being painted. A match clears the queue.
    /// </summary>
    public static bool IsDifferent(string painted, string incoming)
    {
        return !string.Equals(incoming, painted, StringComparison.Ordinal);
    }
}
