using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Models;
using Cats.Telescope.VsExtension.Core.Utils;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

/// <summary>
/// The reported search was the literal <c>azurewebsite</c>. That text is a prefix of
/// <c>azurewebsites.net</c>, so each hostname is one occurrence. A Logic App definition
/// that only mentions <c>logic.azure.com</c> does not contain it.
/// </summary>
public class DetailsPaneStateTests
{
    private const string Query = "azurewebsite";

    private const string ServiceTicketId = "serviceticket-scheduled-to-readyforautodispatch-test-eu";

    private const string UnitFileLoadId = "unitfileload-qualtydistrbn-test-eu-st-la";

    /// <summary>
    /// A small workflow definition shaped like the properties document the details pane shows.
    /// The hosts are logic.azure.com and schema.management.azure.com, never azurewebsites.net.
    /// </summary>
    private const string LogicAppDefinition = """
        {
          "name": "serviceticket-scheduled-to-readyforautodispatch-test-eu",
          "provisioningState": "Succeeded",
          "state": "Enabled",
          "version": "08584145714983842367",
          "accessEndpoint": "https://prod-44.westeurope.logic.azure.com/workflows/4f6d878397d5900d3de3b629001d",
          "definition": {
            "$schema": "https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#",
            "contentVersion": "1.0.0.0",
            "parameters": {
              "$connections": { "defaultValue": {}, "type": "Object" }
            },
            "triggers": {
              "Recurrence": { "type": "Recurrence", "recurrence": { "frequency": "Hour", "interval": 1 } }
            },
            "actions": {
              "Notify": {
                "type": "Http",
                "inputs": { "uri": "https://prod-44.westeurope.logic.azure.com/workflows/notify" }
              }
            }
          }
        }
        """;

    /// <summary>
    /// Site properties, the document the Configuration JSON tab shows for an App Service.
    /// Three host names, each containing the query once as a substring of azurewebsites.net.
    /// </summary>
    private const string SiteProperties = """
        {
          "name": "unitfileload-qualtydistrbn-test-eu-st-la",
          "state": "Running",
          "hostNames": [
            "unitfileload-qualtydistrbn-test-eu-st-la.eastus-01.azurewebsites.net"
          ],
          "enabledHostNames": [
            "unitfileload-qualtydistrbn-test-eu-st-la.eastus-01.azurewebsites.net",
            "unitfileload-qualtydistrbn-test-eu-st-la.scm.eastus-01.azurewebsites.net"
          ]
        }
        """;

    private static readonly Dictionary<string, string> SiteEnvironment = new()
    {
        ["WEBSITE_HOSTNAME"] = "unitfileload.eastus-01.azurewebsites.net",
        ["SCM_HOSTNAME"] = "unitfileload.scm.eastus-01.azurewebsites.net",
        ["FUNCTIONS_WORKER_RUNTIME"] = "dotnet",
    };

    private static NodeFilter Filter(string searchText, FilterBy scopes)
        => new()
        {
            SearchText = searchText,
            FilterByOptions = scopes,
            StringComparison = System.StringComparison.OrdinalIgnoreCase,
            IsRegex = false,
        };

    [Fact]
    public void LogicAppDefinition_WithoutTheQuery_CountsZeroDataMatches()
    {
        Assert.Contains("logic.azure.com", LogicAppDefinition);
        Assert.Contains("schema.management.azure.com", LogicAppDefinition);
        Assert.DoesNotContain(Query, LogicAppDefinition);

        NodeFilter filter = Filter(Query, FilterBy.ResourceData);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ServiceTicketId, LogicAppDefinition, null, null, filter);

        Assert.Equal(0, result.DataCount);
        Assert.False(result.Success);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(12)]
    public void LogicAppDefinition_CountsEachInsertedOccurrenceOnce(int occurrences)
    {
        string json = LogicAppWithOccurrences(occurrences);
        NodeFilter filter = Filter(Query, FilterBy.ResourceData);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(ServiceTicketId, json, null, null, filter);

        Assert.Equal(occurrences, result.DataCount);
        Assert.NotEqual(json.Length, result.DataCount);
        Assert.NotEqual(occurrences * Query.Length, result.DataCount);
    }

    [Fact]
    public void SiteHostNames_CountOncePerHost_NotOncePerCharacter()
    {
        NodeFilter filter = Filter(Query, FilterBy.ResourceData);

        NodeFilterResult result = NodeFilterMatcher.MatchesCount(UnitFileLoadId, SiteProperties, null, SiteEnvironment, filter);

        // three azurewebsites.net hosts, and the app settings are outside this scope
        Assert.Equal(3, result.DataCount);
        Assert.Equal(0, result.EnvironmentVariablesCount);
        Assert.NotEqual(3 * Query.Length, result.DataCount);
    }

    [Fact]
    public void EnvironmentScope_DoesNotCountOrHighlightConfigurationJson()
    {
        NodeFilter filter = Filter(
            Query,
            FilterBy.ResourceEnvironmentVariableKeys | FilterBy.ResourceEnvironmentVariableValues);

        DetailsPaneState pane = DetailsPaneState.ForSelection(
            UnitFileLoadId,
            SiteProperties,
            null,
            SiteEnvironment,
            filter);

        Assert.Equal(UnitFileLoadId, pane.HeaderId);
        Assert.Equal(SiteProperties, pane.ConfigurationJson);
        Assert.Contains("azurewebsites.net", pane.ConfigurationJson);
        Assert.Equal(0, pane.ConfigurationCount);
        Assert.False(pane.HighlightConfiguration);
        Assert.Equal(2, pane.EnvironmentVariablesCount);
        Assert.True(pane.HighlightEnvironmentVariables);
        Assert.Equal(0, pane.TagsCount);
        Assert.False(pane.HighlightTags);
    }

    [Fact]
    public void DataScope_DoesNotCountOrHighlightEnvironmentVariables()
    {
        NodeFilter filter = Filter(Query, FilterBy.ResourceData);

        DetailsPaneState pane = DetailsPaneState.ForSelection(
            UnitFileLoadId,
            SiteProperties,
            null,
            SiteEnvironment,
            filter);

        Assert.Equal(3, pane.ConfigurationCount);
        Assert.True(pane.HighlightConfiguration);
        Assert.Equal(0, pane.EnvironmentVariablesCount);
        Assert.False(pane.HighlightEnvironmentVariables);
    }

    [Fact]
    public void SelectingAnotherNode_ReplacesHeaderJsonAndCountsTogether()
    {
        NodeFilter dataFilter = Filter(Query, FilterBy.ResourceData);
        NodeFilter environmentFilter = Filter(
            Query,
            FilterBy.ResourceEnvironmentVariableKeys | FilterBy.ResourceEnvironmentVariableValues);

        DetailsPaneState previous = DetailsPaneState.ForSelection(
            ServiceTicketId,
            LogicAppDefinition,
            null,
            null,
            dataFilter);

        DetailsPaneState selected = DetailsPaneState.ForSelection(
            UnitFileLoadId,
            SiteProperties,
            null,
            SiteEnvironment,
            environmentFilter);

        Assert.Equal(ServiceTicketId, previous.HeaderId);
        Assert.Contains(ServiceTicketId, previous.ConfigurationJson);
        Assert.Equal(0, previous.ConfigurationCount);

        Assert.Equal(UnitFileLoadId, selected.HeaderId);
        Assert.NotEqual(previous.HeaderId, selected.HeaderId);
        Assert.Equal(SiteProperties, selected.ConfigurationJson);
        Assert.DoesNotContain(ServiceTicketId, selected.ConfigurationJson);
        Assert.Contains(UnitFileLoadId, selected.ConfigurationJson);
        Assert.Equal(0, selected.ConfigurationCount);
        Assert.False(selected.HighlightConfiguration);
        Assert.Equal(2, selected.EnvironmentVariablesCount);
        Assert.True(selected.HighlightEnvironmentVariables);
    }

    private static string LogicAppWithOccurrences(int count)
    {
        string markers = string.Join(
            ", ",
            Enumerable.Range(0, count).Select(index => $"\"marker{index}\": \"{Query}\""));

        return LogicAppDefinition.Replace(
            "\"contentVersion\": \"1.0.0.0\"",
            "\"contentVersion\": \"1.0.0.0\", " + markers,
            System.StringComparison.Ordinal);
    }
}
