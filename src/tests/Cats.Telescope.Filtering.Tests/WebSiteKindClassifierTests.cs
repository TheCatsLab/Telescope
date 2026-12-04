using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Utils;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

public class WebSiteKindClassifierTests
{
    [Theory]
    [InlineData("functionapp")]
    [InlineData("functionapp,linux")]
    [InlineData("functionapp,linux,container")]
    [InlineData("app,functionapp")]
    [InlineData("functionapp,workflowapp")]
    [InlineData("FunctionApp,WorkflowApp")]
    [InlineData("FUNCTIONAPP")]
    [InlineData("FunctionApp,Linux")]
    public void Classify_FunctionAppKinds_AreFunctions(string kind)
    {
        Assert.Equal(ResourceNodeType.Function, WebSiteKindClassifier.Classify(kind));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("app")]
    [InlineData("app,linux")]
    [InlineData("app,container,windows")]
    [InlineData("api")]
    public void Classify_NonFunctionKinds_AreWebServices(string kind)
    {
        Assert.Equal(ResourceNodeType.WebService, WebSiteKindClassifier.Classify(kind));
    }
}
