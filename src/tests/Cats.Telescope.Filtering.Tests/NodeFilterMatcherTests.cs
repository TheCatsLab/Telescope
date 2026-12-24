using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

public class NodeFilterMatcherTests
{
    private const string ResourceId = "invoice-processor-prod";

    private static NodeFilter MakeFilter(string searchText, FilterBy filterBy, StringComparison comparison = StringComparison.OrdinalIgnoreCase, bool isRegex = false)
        => new() { SearchText = searchText, FilterByOptions = filterBy, StringComparison = comparison, IsRegex = isRegex };

    #region Guards

    [Fact]
    public void MatchesCount_NullFilter_ReturnsEmptyResult()
    {
        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, "{}", null, null, null);

        Assert.False(result.Success);
    }

    [Fact]
    public void MatchesCount_EmptySearchText_ReturnsEmptyResult()
    {
        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, "{}", null, null, MakeFilter(string.Empty, FilterBy.ResourceName));

        Assert.False(result.Success);
    }

    [Fact]
    public void MatchesCount_NullId_ReturnsEmptyResult()
    {
        NodeFilterResult result = NodeFilterMatcher.MatchesCount(null, "{}", null, null, MakeFilter("invoice", FilterBy.ResourceName));

        Assert.False(result.Success);
    }

    [Fact]
    public void MatchesCount_AllNullSources_DoesNotThrow()
    {
        NodeFilter filter = MakeFilter("invoice", FilterBy.ResourceName | FilterBy.ResourceData | FilterBy.ResourceTagKeys | FilterBy.ResourceTagValues | FilterBy.ResourceEnvironmentVariableKeys | FilterBy.ResourceEnvironmentVariableValues);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, null, null, filter);

        // only the resource name has been searched - everything else is just skipped without exceptions
        Assert.True(result.Success);
        Assert.Single(result.Matches);
        Assert.Equal(FilterBy.ResourceName, result.Matches[0].By);
    }

    #endregion

    #region Invalid regex patterns are treated as literal text

    [Theory]
    [InlineData("(")]        // unbalanced group
    [InlineData("*")]        // quantifier without a preceding token
    [InlineData("[a-")]      // unterminated character class
    [InlineData("a{2,1}")]   // invalid quantifier range
    public void MatchesCount_InvalidRegexPattern_DoesNotThrow_AndMatchesAsLiteral(string searchText)
    {
        string data = $"prefix {searchText} suffix";
        NodeFilter filter = MakeFilter(searchText, FilterBy.ResourceData);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, data, null, null, filter);

        Assert.True(result.Success);
        Assert.Equal(1, result.Matches.Find(m => m.By == FilterBy.ResourceData).Count);
    }

    [Fact]
    public void MatchesCount_InvalidRegexPattern_DoesNotMatchWhenLiteralIsAbsent()
    {
        NodeFilter filter = MakeFilter("(", FilterBy.ResourceData | FilterBy.ResourceName);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, "no such symbol here", null, null, filter);

        Assert.False(result.Success);
    }

    #endregion

    #region Match timeout

    [Fact(Timeout = 15000)]
    public async Task MatchesCount_CatastrophicPattern_TimesOutWithNoMatches()
    {
        // ^(a+)+$ against a string of a's that cannot match forces catastrophic
        // backtracking. The match timeout must cut it off and yield no matches
        // instead of hanging the filter pass (and, in the extension, the UI thread).
        // the name alternative matches immediately; the data alternative cannot and backtracks
        await Task.Yield();
        string data = new string('a', 28) + "!";
        NodeFilter filter = MakeFilter(@"invoice|(a+)+$", FilterBy.ResourceName | FilterBy.ResourceData, isRegex: true);

        Stopwatch stopwatch = Stopwatch.StartNew();
        NodeFilterResult result = NodeFilterMatcher.MatchesCount("invoice", data, null, null, filter);
        stopwatch.Stop();

        Assert.True(filter.PatternTimedOut);
        Assert.True(result.Success);
        Assert.Equal(1, result.Matches.Find(m => m.By == FilterBy.ResourceName).Count);
        Assert.DoesNotContain(result.Matches, m => m.By == FilterBy.ResourceData);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"match ran for {stopwatch.Elapsed}");
    }

    [Fact]
    public void MatchesCount_OrdinaryPattern_DoesNotReportTimeout()
    {
        NodeFilter filter = MakeFilter("invoice", FilterBy.ResourceName | FilterBy.ResourceData, isRegex: true);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, "invoice-123", null, null, filter);

        Assert.False(filter.PatternTimedOut);
        Assert.True(result.Success);
    }

    #endregion

    #region Valid regex patterns keep working

    [Fact]
    public void MatchesCount_ValidRegexPattern_IsAppliedWhenRegexModeIsExplicit()
    {
        NodeFilter filter = MakeFilter(@"\d{3}", FilterBy.ResourceData, isRegex: true);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, "abc123def456", null, null, filter);

        Assert.True(result.Success);
        Assert.Equal(2, result.Matches.Find(m => m.By == FilterBy.ResourceData).Count);
    }

    [Fact]
    public void MatchesCount_AlternationRegex_IsStillApplied()
    {
        NodeFilter filter = MakeFilter("invoice|billing", FilterBy.ResourceName, isRegex: true);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, null, null, filter);

        Assert.True(result.Success);
        Assert.Equal(1, result.Matches.Find(m => m.By == FilterBy.ResourceName).Count);
    }

    #endregion

    #region Literal mode is the default

    [Fact]
    public void MatchesCount_DefaultMode_TreatsRegexMetacharactersAsLiteralText()
    {
        // the dot must match a literal dot, not any character
        NodeFilter filter = MakeFilter("a.c", FilterBy.ResourceName);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount("abc", null, null, null, filter);

        Assert.False(result.Success);
    }

    [Fact]
    public void MatchesCount_DefaultMode_LiteralMetacharactersMatchThemselves()
    {
        NodeFilter filter = MakeFilter("a.c", FilterBy.ResourceName);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount("a.c", null, null, null, filter);

        Assert.True(result.Success);
    }

    #endregion

    #region Literal search counts

    [Theory]
    [InlineData("abababab", "abab", 2)] // the second hit starts where the first one ends
    [InlineData("aaa", "aa", 1)]         // an overlapping hit is not counted twice
    [InlineData("production-production", "production", 2)]
    [InlineData("nothing in here", "prod", 0)]
    public void MatchesCount_LiteralSearch_CountsNonOverlappingHits(string data, string searchText, int expected)
    {
        NodeFilter filter = MakeFilter(searchText, FilterBy.ResourceData);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, data, null, null, filter);

        Assert.Equal(expected, result.DataCount);
        Assert.False(filter.PatternTimedOut);
    }

    [Fact]
    public void MatchesCount_LiteralSearch_IgnoresCaseOutsideTheCurrentCulture()
    {
        // a literal search folds the case ordinally: under the Turkish culture the regex
        // engine read "I" as the dotless "ı", and the same search found different hits
        // depending on where Visual Studio ran
        CultureInfo original = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");

            NodeFilter filter = MakeFilter("i", FilterBy.ResourceData);

            NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, "I", null, null, filter);

            Assert.Equal(1, result.DataCount);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    #endregion

    #region Null resource data does not break the filtering

    [Fact]
    public void MatchesCount_NullData_WithResourceDataFlag_DoesNotThrow()
    {
        NodeFilter filter = MakeFilter("anything", FilterBy.ResourceData);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, null, null, filter);

        Assert.False(result.Success);
    }

    #endregion

    #region No false positives across dictionary entry boundaries

    [Fact]
    public void MatchesCount_TagKeys_QuerySpanningTwoKeys_DoesNotMatch()
    {
        // "dev" + "prod" concatenated by mistake would contain "devprod"
        Dictionary<string, string> tags = new() { { "dev", "1" }, { "prod", "2" } };
        NodeFilter filter = MakeFilter("devprod", FilterBy.ResourceTagKeys);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, tags, null, filter);

        Assert.False(result.Success);
    }

    [Fact]
    public void MatchesCount_TagValues_QuerySpanningTwoValues_DoesNotMatch()
    {
        Dictionary<string, string> tags = new() { { "a", "dev" }, { "b", "prod" } };
        NodeFilter filter = MakeFilter("devprod", FilterBy.ResourceTagValues);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, tags, null, filter);

        Assert.False(result.Success);
    }

    [Fact]
    public void MatchesCount_EnvironmentVariableKeys_QuerySpanningTwoKeys_DoesNotMatch()
    {
        Dictionary<string, string> envVars = new() { { "env_dev", "1" }, { "env_prod", "2" } };
        NodeFilter filter = MakeFilter("env_devenv_prod", FilterBy.ResourceEnvironmentVariableKeys);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, null, envVars, filter);

        Assert.False(result.Success);
    }

    [Fact]
    public void MatchesCount_EnvironmentVariableValues_QuerySpanningTwoValues_DoesNotMatch()
    {
        Dictionary<string, string> envVars = new() { { "a", "AAA" }, { "b", "BBB" } };
        NodeFilter filter = MakeFilter("AAABBB", FilterBy.ResourceEnvironmentVariableValues);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, null, envVars, filter);

        Assert.False(result.Success);
    }

    [Fact]
    public void MatchesCount_EnvironmentVariableKeys_CommonPrefix_MatchesAllKeys()
    {
        Dictionary<string, string> envVars = new() { { "env_dev", "1" }, { "env_prod", "2" } };
        NodeFilter filter = MakeFilter("env_", FilterBy.ResourceEnvironmentVariableKeys);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, null, envVars, filter);

        Assert.True(result.Success);
        Assert.Equal(2, result.Matches.Find(m => m.By == FilterBy.ResourceEnvironmentVariableKeys).Count);
    }

    #endregion

    #region Case sensitivity

    [Fact]
    public void MatchesCount_IgnoreCase_Comparison_MatchesDifferentCase()
    {
        NodeFilter filter = MakeFilter("INVOICE", FilterBy.ResourceName, StringComparison.OrdinalIgnoreCase);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, null, null, filter);

        Assert.True(result.Success);
    }

    [Fact]
    public void MatchesCount_CaseSensitive_Comparison_DoesNotMatchDifferentCase()
    {
        NodeFilter filter = MakeFilter("INVOICE", FilterBy.ResourceName, StringComparison.Ordinal);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, null, null, null, filter);

        Assert.False(result.Success);
    }

    #endregion

    #region Filter flags independence

    [Fact]
    public void MatchesCount_OnlySelectedFlagsProduceMatches()
    {
        Dictionary<string, string> tags = new() { { "team", "cats" } };
        NodeFilter filter = MakeFilter("team", FilterBy.ResourceTagKeys);

        // the data contains the text as well, but the flag is not set
        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ResourceId, "team is mentioned here", tags, null, filter);

        Assert.True(result.Success);
        Assert.Single(result.Matches);
        Assert.Equal(FilterBy.ResourceTagKeys, result.Matches[0].By);
    }

    #endregion
}
