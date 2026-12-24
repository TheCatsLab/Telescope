using Cats.Telescope.VsExtension.Core.Enums;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using RegexMatch = System.Text.RegularExpressions.Match;

namespace Cats.Telescope.VsExtension.Core.Models;

/// <summary>
/// Calculates how many times a <see cref="NodeFilter"/> matches a resource data snapshot.
/// Kept free of any UI or Visual Studio dependencies so the logic can be unit tested.
/// </summary>
internal static class NodeFilterMatcher
{
    /// <summary>
    /// Applies <paramref name="filter"/> to the resource data and calculates how many matches there are
    /// </summary>
    /// <param name="id">resource name</param>
    /// <param name="data">resource data(json) - can be null</param>
    /// <param name="tags">resource tags - can be null</param>
    /// <param name="environmentVariables">resource environment variables(app settings) - can be null</param>
    /// <param name="filter">node filter to apply</param>
    /// <returns></returns>
    public static NodeFilterResult MatchesCount(string id, string data, IReadOnlyDictionary<string, string> tags, IReadOnlyDictionary<string, string> environmentVariables, NodeFilter filter)
    {
        NodeFilterResult result = new();

        if (filter is null)
            return result;

        if (string.IsNullOrEmpty(filter.SearchText))
            return result;

        if (id is null)
            return result;

        // one matcher per filter instance: a pass over the tree reuses it for every node
        Regex matcher = filter.Matcher;

        if (matcher is null)
            return result;

        // filter by name
        if (filter.FilterByOptions.HasFlag(FilterBy.ResourceName))
            result.Add(FilterBy.ResourceName, Count(matcher, id, filter));

        // filter by data
        if (filter.FilterByOptions.HasFlag(FilterBy.ResourceData))
            result.Add(FilterBy.ResourceData, Count(matcher, data ?? string.Empty, filter));

        // filter by tag keys
        if (filter.FilterByOptions.HasFlag(FilterBy.ResourceTagKeys) && tags?.Keys != null)
        {
            // the separator prevents a match spanning over two adjacent keys
            result.Add(FilterBy.ResourceTagKeys, Count(matcher, string.Join("\n", tags.Keys), filter));
        }

        // filter by tag values
        if (filter.FilterByOptions.HasFlag(FilterBy.ResourceTagValues) && tags?.Values != null)
            result.Add(FilterBy.ResourceTagValues, Count(matcher, string.Join("\n", tags.Values), filter));

        // filter by environment variable keys
        if (filter.FilterByOptions.HasFlag(FilterBy.ResourceEnvironmentVariableKeys) && environmentVariables?.Keys != null)
            result.Add(FilterBy.ResourceEnvironmentVariableKeys, Count(matcher, string.Join("\n", environmentVariables.Keys), filter));

        // filter by environment variable values
        if (filter.FilterByOptions.HasFlag(FilterBy.ResourceEnvironmentVariableValues) && environmentVariables?.Values != null)
            result.Add(FilterBy.ResourceEnvironmentVariableValues, Count(matcher, string.Join("\n", environmentVariables.Values), filter));

        return result;
    }

    /// <summary>
    /// Counts the matches of the filter in <paramref name="input"/>
    /// </summary>
    private static int Count(Regex matcher, string input, NodeFilter filter)
    {
        if (filter.IsRegex)
            return CountMatches(matcher, input, filter);

        return CountLiteral(input, filter.SearchText, filter.LiteralComparison);
    }

    /// <summary>
    /// Counts the non-overlapping occurrences of the literal search text. The escaped pattern
    /// of <see cref="CountMatches"/> finds the same hits, but through the regex engine, which
    /// is slow on the large configuration payloads of a data search. There is no backtracking
    /// here, so the pattern timeout does not apply.
    /// </summary>
    private static int CountLiteral(string input, string text, StringComparison comparison)
    {
        int count = 0;
        int index = input.IndexOf(text, comparison);

        while (index >= 0)
        {
            count++;
            index = input.IndexOf(text, index + text.Length, comparison);
        }

        return count;
    }

    /// <summary>
    /// Counts the matches of a regular expression without materializing a <see cref="MatchCollection"/>.
    /// A match timeout yields no matches and is recorded on <paramref name="filter"/>
    /// so the UI can say the pattern is too complex.
    /// </summary>
    private static int CountMatches(Regex regex, string input, NodeFilter filter)
    {
        int count = 0;

        try
        {
            for (RegexMatch match = regex.Match(input); match.Success; match = match.NextMatch())
                count++;
        }
        catch (RegexMatchTimeoutException)
        {
            filter.MarkPatternTimedOut();
            return 0;
        }

        return count;
    }
}
