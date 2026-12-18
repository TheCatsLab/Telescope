using System.Collections;
using System.Collections.Generic;
using Cats.Telescope.VsExtension.Core.Utils;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

public class ContextMenuRowTests
{
    [Fact]
    public void KeyValuePair_ValueIsTheSecretNotTheKey()
    {
        var row = new KeyValuePair<string, string>("API_TOKEN", "secret-value");

        Assert.True(ContextMenuRow.TryCopyParameter(row, "Value", out object value));
        Assert.True(ContextMenuRow.TryCopyParameter(row, "Key", out object key));

        Assert.Equal("secret-value", value);
        Assert.Equal("API_TOKEN", key);
    }

    [Fact]
    public void DictionaryEntry_ValueIsTheSecret()
    {
        var row = new DictionaryEntry("API_TOKEN", "secret-value");

        Assert.True(ContextMenuRow.TryCopyParameter(row, "Value", out object value));
        Assert.Equal("secret-value", value);
    }

    [Fact]
    public void EmptyValue_IsStillCopied()
    {
        var row = new KeyValuePair<string, string>("EMPTY", "");

        Assert.True(ContextMenuRow.TryCopyParameter(row, "Value", out object value));
        Assert.Equal(string.Empty, value);
    }

    [Fact]
    public void MissingRow_DoesNotInventAParameter()
    {
        Assert.False(ContextMenuRow.TryCopyParameter(null, "Value", out object parameter));
        Assert.Null(parameter);
    }

    [Fact]
    public void RowMember_ReturnsTheNodeItself()
    {
        var row = new KeyValuePair<string, string>("name", "slot");

        Assert.True(ContextMenuRow.TryCopyParameter(row, ContextMenuRow.Row, out object parameter));
        Assert.Equal(row, parameter);
    }

    [Fact]
    public void SeveralSelectedNames_AreJoinedOnePerLine()
    {
        object[] rows =
        {
            new KeyValuePair<string, string>("API_TOKEN", "secret-value"),
            new DictionaryEntry("SLOT", "staging")
        };

        Assert.Equal("API_TOKEN" + System.Environment.NewLine + "SLOT", ContextMenuRow.JoinMembers(rows, "Key"));
    }

    [Fact]
    public void SeveralSelectedValues_AreJoinedOnePerLine()
    {
        object[] rows =
        {
            new KeyValuePair<string, string>("A", "one"),
            new KeyValuePair<string, string>("B", "two")
        };

        Assert.Equal("one" + System.Environment.NewLine + "two", ContextMenuRow.JoinMembers(rows, "Value"));
    }

    [Fact]
    public void NoSelection_JoinsToNothing()
    {
        Assert.Null(ContextMenuRow.JoinMembers(System.Array.Empty<object>(), "Value"));
    }
}
