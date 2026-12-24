using System;
using System.Globalization;
using System.Windows;
using Cats.Telescope.VsExtension.Core.Converters;
using Xunit;

namespace Cats.Telescope.ClipboardUiTests;

/// <summary>
/// The row of an environment variable links a Key Vault reference to its secret. The converter
/// decides whether the link is shown and what it says, so both a missed reference (no way to
/// open the secret) and a false one (a link to a vault that does not exist) would be bugs.
/// </summary>
public class KeyVaultReferenceConverterTests
{
    private const string Version = "0a8f4d9f3c2b1e4d5c6b7a8f9e0d1c2b";
    private const string ByUri = "@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/payment-api-key/" + Version + ")";
    private const string ByName = "@Microsoft.KeyVault(VaultName=kv-prod;SecretName=payment-api-key)";

    private readonly KeyVaultReferenceConverter _converter = new();

    [Fact]
    public void AReferenceShowsTheLinkAndNamesVaultAndSecret()
    {
        Assert.Equal(Visibility.Visible, Convert(ByName, null));
        Assert.Equal("Key Vault: kv-prod/payment-api-key", Convert(ByName, "Text"));
        Assert.Equal("Open the secret in the Azure portal", Convert(ByName, "ToolTip"));
    }

    [Fact]
    public void TheTooltipNamesThePinnedVersion()
    {
        Assert.Equal("Open the secret in the Azure portal" + Environment.NewLine + "Pinned version: " + Version, Convert(ByUri, "ToolTip"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://kv-prod.vault.azure.net/secrets/payment-api-key")]
    // a key is not a secret
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/keys/payment-api-key)")]
    public void AnythingElseHidesTheLink(string value)
    {
        Assert.Equal(Visibility.Collapsed, Convert(value, null));
        Assert.Null(Convert(value, "Text"));
        Assert.Null(Convert(value, "ToolTip"));
    }

    [Fact]
    public void AValueThatIsNotAStringHidesTheLink()
    {
        Assert.Equal(Visibility.Collapsed, _converter.Convert(42, typeof(Visibility), null, CultureInfo.InvariantCulture));
    }

    private object Convert(string value, string mode)
    {
        return _converter.Convert(value, typeof(object), mode, CultureInfo.InvariantCulture);
    }
}
