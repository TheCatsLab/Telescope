using Cats.Telescope.VsExtension.Core.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

public class RetryableLoadTests
{
    [Fact]
    public async Task EnsureAsync_Success_IsMemoized_AndLoaderIsReleased()
    {
        int calls = 0;
        RetryableLoad<string> load = new(() =>
        {
            calls++;
            return Task.FromResult("configuration");
        });

        Assert.Equal("configuration", await load.EnsureAsync());
        Assert.Equal("configuration", await load.EnsureAsync());

        Assert.Equal(1, calls);
        Assert.True(load.HasValue);
        Assert.Null(load.Loader);
    }

    [Fact]
    public async Task EnsureAsync_SuccessfulNull_IsMemoized()
    {
        int calls = 0;
        RetryableLoad<string> load = new(() =>
        {
            calls++;
            return Task.FromResult<string>(null);
        });

        Assert.Null(await load.EnsureAsync());
        Assert.Null(await load.EnsureAsync());

        Assert.Equal(1, calls);
        Assert.True(load.HasValue);
    }

    [Fact]
    public async Task EnsureAsync_Failure_RestoresLoader_AndNextCallRetries()
    {
        int calls = 0;
        RetryableLoad<string> load = new(() =>
        {
            calls++;
            if (calls == 1)
                throw new InvalidOperationException("429");

            return Task.FromResult("recovered");
        });

        Assert.Null(await load.EnsureAsync());
        Assert.False(load.HasValue);
        Assert.NotNull(load.Loader);

        Assert.Equal("recovered", await load.EnsureAsync());
        Assert.Equal("recovered", await load.EnsureAsync());
        Assert.Equal(2, calls);
        Assert.True(load.HasValue);
    }

    [Fact]
    public async Task EnsureAsync_Cancellation_IsRetryable()
    {
        int calls = 0;
        using CancellationTokenSource cts = new();
        cts.Cancel();

        RetryableLoad<string> load = new(() =>
        {
            calls++;
            if (calls == 1)
                return Task.FromCanceled<string>(cts.Token);

            return Task.FromResult("after-cancel");
        });

        Assert.Null(await load.EnsureAsync());
        Assert.False(load.HasValue);

        Assert.Equal("after-cancel", await load.EnsureAsync());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task EnsureAsync_Failure_KeepsLoaderInstalledDuringTheAttempt()
    {
        RetryableLoad<string> load = null;
        load = new RetryableLoad<string>(() =>
        {
            load.Loader = () => Task.FromResult("replacement");
            throw new InvalidOperationException("timeout");
        });

        Assert.Null(await load.EnsureAsync());
        Assert.Equal("replacement", await load.EnsureAsync());
    }

    [Fact]
    public async Task EnsureAsync_ConcurrentCallers_ShareOneLoad()
    {
        int calls = 0;
        RetryableLoad<int> load = new(async () =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(40);
            return 7;
        });

        int[] results = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => load.EnsureAsync()));

        Assert.All(results, value => Assert.Equal(7, value));
        Assert.Equal(1, calls);
        Assert.Equal(7, await load.EnsureAsync());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task EnsureAsync_PublishRunsOnce_AndNotOnFailure()
    {
        int publishes = 0;
        int calls = 0;
        RetryableLoad<string> load = new(() =>
        {
            calls++;
            if (calls == 1)
                throw new InvalidOperationException("fail");

            return Task.FromResult("value");
        });

        Assert.Null(await load.EnsureAsync(_ =>
        {
            publishes++;
            return Task.CompletedTask;
        }));
        Assert.Equal(0, publishes);

        Assert.Equal("value", await load.EnsureAsync(value =>
        {
            Assert.Equal("value", value);
            publishes++;
            return Task.CompletedTask;
        }));
        Assert.Equal("value", await load.EnsureAsync(_ =>
        {
            publishes++;
            return Task.CompletedTask;
        }));

        Assert.Equal(1, publishes);
    }

    [Fact]
    public async Task EnsureAsync_NoLoader_CompletesWithDefault()
    {
        RetryableLoad<Dictionary<string, string>> load = new();

        Assert.Null(await load.EnsureAsync());
        Assert.True(load.HasValue);
        Assert.Null(await load.EnsureAsync());
    }

    [Fact]
    public async Task EnsureAsync_Success_IgnoresALoaderInstalledAfterwards()
    {
        RetryableLoad<string> load = new(() => Task.FromResult("first"));

        Assert.Equal("first", await load.EnsureAsync());

        load.Loader = () => Task.FromResult("second");

        Assert.Equal("first", await load.EnsureAsync());
    }

    [Fact]
    public async Task EnsureAsync_Failure_InvokesOnFailure_AndStillRetries()
    {
        int calls = 0;
        List<string> failures = new();
        RetryableLoad<string> load = new(() =>
        {
            calls++;
            if (calls == 1)
                throw new InvalidOperationException("Access denied (403)");

            return Task.FromResult("recovered");
        });

        Assert.Null(await load.EnsureAsync(
            publish: null,
            onFailure: ex =>
            {
                failures.Add(ex.Message);
                return Task.CompletedTask;
            }));

        Assert.Equal(new[] { "Access denied (403)" }, failures);
        Assert.False(load.HasValue);

        Assert.Equal("recovered", await load.EnsureAsync());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task EnsureAsync_Cancellation_DoesNotInvokeOnFailure()
    {
        int failures = 0;
        using CancellationTokenSource cts = new();
        cts.Cancel();

        RetryableLoad<string> load = new(() => Task.FromCanceled<string>(cts.Token));

        Assert.Null(await load.EnsureAsync(
            publish: null,
            onFailure: _ =>
            {
                failures++;
                return Task.CompletedTask;
            }));

        Assert.Equal(0, failures);
        Assert.False(load.HasValue);
    }
}
