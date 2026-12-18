using Cats.Telescope.VsExtension.Core.Utils;
using System;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

public class LoadFailureTests
{
    [Fact]
    public void Loaded_Ok_HasValueAndNoError()
    {
        Loaded<string> loaded = Loaded<string>.Ok("settings");

        Assert.False(loaded.Failed);
        Assert.Null(loaded.Error);
        Assert.Equal("settings", loaded.Value);
    }

    [Fact]
    public void Loaded_OkNull_IsEmptySuccess_NotAFailure()
    {
        Loaded<string> loaded = Loaded<string>.Ok(null);

        Assert.False(loaded.Failed);
        Assert.Null(loaded.Error);
        Assert.Null(loaded.Value);
    }

    [Fact]
    public void Loaded_Fail_HasErrorAndDefaultValue()
    {
        Loaded<string> loaded = Loaded<string>.Fail("Access denied (403)");

        Assert.True(loaded.Failed);
        Assert.Equal("Access denied (403)", loaded.Error);
        Assert.Null(loaded.Value);
    }

    [Fact]
    public void Describe_NamesCommonStatusCodes_FromRequestFailedExceptionShape()
    {
        Assert.Equal("Access denied (403)", LoadFailure.Describe(new FakeRequestFailedException(403)));
        Assert.Equal("Azure throttled the request (429)", LoadFailure.Describe(new FakeRequestFailedException(429)));
        Assert.Equal("Not authenticated (401)", LoadFailure.Describe(new FakeRequestFailedException(401)));
        Assert.Equal("Request failed (500)", LoadFailure.Describe(new FakeRequestFailedException(500)));
    }

    [Fact]
    public void Describe_UsesShortMessage_WhenStatusIsMissing()
    {
        Assert.Equal("socket hang up", LoadFailure.Describe(new InvalidOperationException("socket hang up")));
        Assert.Equal("The request failed", LoadFailure.Describe(null));
    }

    /// <summary>
    /// Same type name and Status property as Azure.RequestFailedException, so the
    /// reflection-based descriptor can be unit tested without the Azure.Core package.
    /// </summary>
    private sealed class FakeRequestFailedException : Exception
    {
        public FakeRequestFailedException(int status)
            : base("ignored body")
        {
            Status = status;
        }

        public int Status { get; }
    }
}
