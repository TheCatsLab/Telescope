using Cats.Telescope.VsExtension.Core.Enums;
using System;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// What the search box asks for at one moment
/// </summary>
internal readonly struct SearchState
{
    public SearchState(string text, FilterBy options, StringComparison comparison, bool useRegex)
    {
        Text = text ?? string.Empty;
        Options = options;
        Comparison = comparison;
        UseRegex = useRegex;
    }

    /// <summary>
    /// The query text; an empty one shows every node
    /// </summary>
    public string Text { get; }

    public FilterBy Options { get; }

    public StringComparison Comparison { get; }

    public bool UseRegex { get; }
}

/// <summary>
/// Tells whether the tree has caught up with the search box yet
/// </summary>
internal static class SearchSync
{
    /// <summary>
    /// True when both states ask for the same search
    /// </summary>
    public static bool SameInput(in SearchState left, in SearchState right)
    {
        if (!string.Equals(left.Text, right.Text, StringComparison.Ordinal))
            return false;

        // an empty query shows every node whatever the scopes are
        return left.Text.Length == 0
               || (left.Options == right.Options && left.Comparison == right.Comparison && left.UseRegex == right.UseRegex);
    }

    /// <summary>
    /// True while the box asks for something else than the tree is showing, from the first
    /// keystroke (the debounce pause included) until the pass for it has been applied
    /// </summary>
    /// <param name="failed">the input of the last pass that failed, if there was one</param>
    /// <param name="running">a pass is running right now</param>
    public static bool IsPending(in SearchState current, in SearchState applied, SearchState? failed, bool running)
    {
        if (SameInput(current, applied))
        {
            // nothing new to look for, but the applied search is being run again for the
            // nodes that finished loading: the tree is being filtered
            return running;
        }

        // the pass for this very input failed: nothing is going to happen for it any more,
        // and a progress strip must not keep promising a search that is over
        return !(failed is SearchState state && SameInput(current, state));
    }
}
