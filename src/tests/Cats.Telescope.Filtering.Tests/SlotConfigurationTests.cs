using Cats.Telescope.VsExtension.Core.Utils;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

public class SlotConfigurationTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\n  \"FUNCTIONS_WORKER_RUNTIME\": \"node\"\n}")]
    public async Task SlotConfigFails_WhileSettingsLoaded_ShowsErrorNotSettingsJson(string settingsJson)
    {
        Loaded<string> configuration = await SlotConfiguration.CaptureAsync<string>(() =>
            Task.FromException<string>(new StatusException(403)));

        SlotConfigurationPane pane = SlotConfiguration.Present(configuration, settingsJson);

        Assert.True(configuration.Failed);
        Assert.Equal("Access denied (403)", configuration.Error);
        Assert.Equal("Access denied (403)", pane.Error);
        Assert.Null(pane.Data);
        Assert.True(pane.ShowsErrorWithRetry);
        Assert.NotEqual(settingsJson, pane.Data);
    }

    [Fact]
    public async Task CaptureAsync_Cancellation_IsNotReportedAsAFailure()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SlotConfiguration.CaptureAsync<string>(() => Task.FromCanceled<string>(cts.Token)));
    }

    /// <summary>
    /// Same Status property as Azure.RequestFailedException, so the descriptor
    /// can be covered without the Azure.Core package.
    /// </summary>
    private sealed class StatusException : Exception
    {
        public StatusException(int status)
            : base("ignored body")
        {
            Status = status;
        }

        public int Status { get; }
    }
}
