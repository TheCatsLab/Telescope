using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Models;
using System.Collections.Generic;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// Which details surfaces the active search is allowed to mark.
/// Tab badges are counted with the same flags, so a highlight and a badge
/// always describe the same payload.
/// </summary>
internal static class SearchScopeHighlights
{
    public static bool Configuration(FilterBy options) => options.HasFlag(FilterBy.ResourceData);

    public static bool TagKeys(FilterBy options) => options.HasFlag(FilterBy.ResourceTagKeys);

    public static bool TagValues(FilterBy options) => options.HasFlag(FilterBy.ResourceTagValues);

    public static bool Tags(FilterBy options) => TagKeys(options) || TagValues(options);

    public static bool EnvironmentKeys(FilterBy options) => options.HasFlag(FilterBy.ResourceEnvironmentVariableKeys);

    public static bool EnvironmentValues(FilterBy options) => options.HasFlag(FilterBy.ResourceEnvironmentVariableValues);

    public static bool EnvironmentVariables(FilterBy options) => EnvironmentKeys(options) || EnvironmentValues(options);
}

/// <summary>
/// The details header, the configuration document, and the per-tab counts for one selected resource.
/// Built from that resource's own snapshot so the header cannot name a different node than the JSON.
/// </summary>
internal readonly record struct DetailsPaneState(
    string HeaderId,
    string ConfigurationJson,
    int ConfigurationCount,
    int TagsCount,
    int EnvironmentVariablesCount,
    bool HighlightConfiguration,
    bool HighlightTags,
    bool HighlightEnvironmentVariables)
{
    public static DetailsPaneState ForSelection(
        string id,
        string configurationJson,
        IReadOnlyDictionary<string, string> tags,
        IReadOnlyDictionary<string, string> environmentVariables,
        NodeFilter filter)
    {
        NodeFilterResult counts = NodeFilterMatcher.MatchesCount(id, configurationJson, tags, environmentVariables, filter);
        FilterBy scopes = filter?.FilterByOptions ?? default;

        return new DetailsPaneState(
            id,
            configurationJson,
            counts.DataCount,
            counts.TagsCount,
            counts.EnvironmentVariablesCount,
            SearchScopeHighlights.Configuration(scopes),
            SearchScopeHighlights.Tags(scopes),
            SearchScopeHighlights.EnvironmentVariables(scopes));
    }
}
