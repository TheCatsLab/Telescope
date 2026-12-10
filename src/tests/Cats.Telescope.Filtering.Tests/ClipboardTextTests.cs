using System;
using System.Runtime.InteropServices;
using Cats.Telescope.VsExtension.Core.Utils;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

/// <summary>
/// Copy name and Copy value must replace whatever is already on the clipboard.
/// An empty payload skips the write. A locked clipboard throws ExternalException;
/// giving up after one attempt leaves the previous text in place.
/// </summary>
public class ClipboardTextTests
{
    private const int ClipboardBusy = unchecked((int)0x800401D0);

    [Fact]
    public void NameThenValue_ReplaceThePreviousClipboardText()
    {
        string clipboard = "previous-copy";

        ClipboardWriteResult name = ClipboardText.TryWrite(
            "API_TOKEN" + Environment.NewLine,
            text => clipboard = text,
            ClipboardText.Attempts,
            () => { });

        Assert.True(name.Written);
        Assert.Null(name.Error);
        Assert.Equal("API_TOKEN" + Environment.NewLine, clipboard);
        Assert.DoesNotContain("previous-copy", clipboard);
        Assert.DoesNotContain("secret-value", clipboard);

        ClipboardWriteResult value = ClipboardText.TryWrite(
            "secret-value" + Environment.NewLine,
            text => clipboard = text,
            ClipboardText.Attempts,
            () => { });

        Assert.True(value.Written);
        Assert.Equal("secret-value" + Environment.NewLine, clipboard);
        Assert.DoesNotContain("API_TOKEN", clipboard);
        Assert.DoesNotContain("previous-copy", clipboard);
    }

    [Fact]
    public void EmptyText_IsNotWrittenSoThePreviousCopyRemains()
    {
        string clipboard = "previous-copy";
        int calls = 0;

        ClipboardWriteResult result = ClipboardText.TryWrite(
            string.Empty,
            text =>
            {
                calls++;
                clipboard = text;
            },
            ClipboardText.Attempts,
            () => { });

        Assert.False(result.Written);
        Assert.Null(result.Error);
        Assert.Equal(0, calls);
        Assert.Equal("previous-copy", clipboard);
    }

    [Fact]
    public void BusyClipboard_RetriesUntilTheNameReplacesThePreviousText()
    {
        string clipboard = "previous-copy";
        int calls = 0;

        ClipboardWriteResult result = ClipboardText.TryWrite(
            "API_TOKEN" + Environment.NewLine,
            text =>
            {
                calls++;
                if (calls == 1)
                    throw new ExternalException("OpenClipboard Failed", ClipboardBusy);

                clipboard = text;
            },
            attempts: 3,
            pause: () => { });

        Assert.True(result.Written);
        Assert.Null(result.Error);
        Assert.Equal(2, calls);
        Assert.Equal("API_TOKEN" + Environment.NewLine, clipboard);
    }

    [Fact]
    public void BusyClipboard_DoesNotReportSuccessWhenEveryWriteThrows()
    {
        string clipboard = "previous-copy";
        int calls = 0;

        ClipboardWriteResult result = ClipboardText.TryWrite(
            "secret-value" + Environment.NewLine,
            _ =>
            {
                calls++;
                throw new ExternalException("OpenClipboard Failed", ClipboardBusy);
            },
            attempts: 3,
            pause: () => { });

        Assert.False(result.Written);
        Assert.NotNull(result.Error);
        Assert.Equal(ClipboardBusy, result.Error.ErrorCode);
        Assert.Equal(3, calls);
        Assert.Equal("previous-copy", clipboard);
    }

    [Fact]
    public void UnexpectedWriteError_IsNotSwallowed()
    {
        string clipboard = "previous-copy";

        Assert.Throws<InvalidOperationException>(() =>
            ClipboardText.TryWrite(
                "API_TOKEN" + Environment.NewLine,
                _ => throw new InvalidOperationException("clipboard writer failed"),
                ClipboardText.Attempts,
                () => { }));

        Assert.Equal("previous-copy", clipboard);
    }
}
