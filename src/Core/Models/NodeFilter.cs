using Cats.Telescope.VsExtension.Core;
using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Extensions;
using System;
using System.Text.RegularExpressions;
using System.Threading;

namespace Cats.Telescope.VsExtension.Core.Models;

/// <summary>
/// Presents the resource nodes tree filtering options
/// </summary>
internal class NodeFilter
{
    private string _effectiveSearchText;
    private Regex _matcher;
    private int _patternTimedOut;

    /// <summary>
    /// Text to filter the nodes by
    /// </summary>
    public string SearchText { get; set; }

    /// <summary>
    /// Indicates the node props to consider for filtering
    /// </summary>
    public FilterBy FilterByOptions { get; set; }

    public StringComparison StringComparison { get; set; }

    /// <summary>
    /// Indicates if the search text is a regular expression;
    /// by default it is treated as literal text
    /// </summary>
    public bool IsRegex { get; set; }

    /// <summary>
    /// Set when a match of <see cref="Matcher"/> exceeds <see cref="TelescopeConstants.Filter.MatchTimeout"/>.
    /// The pass still finishes with no matches for the input that timed out; the UI turns this
    /// into <see cref="TelescopeConstants.Filter.PatternTooComplexHint"/>.
    /// </summary>
    public bool PatternTimedOut => Volatile.Read(ref _patternTimedOut) != 0;

    /// <summary>
    /// Records that the current pattern exceeded its match timeout. Safe to call from the matching pass.
    /// </summary>
    internal void MarkPatternTimedOut() => Volatile.Write(ref _patternTimedOut, 1);

    /// <summary>
    /// Returns the search text as a regex-safe pattern:
    /// a literal search escapes the text as is,
    /// an explicit regex is used as is when valid or escaped when broken
    /// </summary>
    public string EffectiveSearchText
    {
        get
        {
            if (_effectiveSearchText is null)
            {
                if (string.IsNullOrEmpty(SearchText))
                    return SearchText;

                if (!IsRegex)
                {
                    // the literal search - no metacharacter is interpreted
                    _effectiveSearchText = Regex.Escape(SearchText);
                }
                else
                {
                    try
                    {
                        // just validate the text is a correct regex pattern - nothing is matched here
                        Regex.Match(string.Empty, SearchText, RegexOptions.None, TelescopeConstants.Filter.MatchTimeout);

                        _effectiveSearchText = SearchText;
                    }
                    catch (ArgumentException)
                    {
                        // the pattern is broken, so search for it as a literal
                        _effectiveSearchText = Regex.Escape(SearchText);
                    }
                }
            }

            return _effectiveSearchText;
        }
    }

    /// <summary>
    /// Matcher for <see cref="EffectiveSearchText"/>; a filter instance lives for one
    /// pass over the tree, so the pattern is compiled once instead of once per node
    /// </summary>
    public Regex Matcher
    {
        get
        {
            if (_matcher is null && !string.IsNullOrEmpty(EffectiveSearchText))
            {
                _matcher = new Regex(
                    EffectiveSearchText,
                    StringComparison.IsIgnoreCaseComparison() ? RegexOptions.IgnoreCase : RegexOptions.None,
                    TelescopeConstants.Filter.MatchTimeout);
            }

            return _matcher;
        }
    }

    /// <summary>
    /// The comparison of a literal search. An ignored case folds ordinally, so a hit
    /// does not depend on the current culture.
    /// </summary>
    public StringComparison LiteralComparison => StringComparison.IsIgnoreCaseComparison()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
}
