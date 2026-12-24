using Cats.Telescope.VsExtension.Core.Utils;
using Xunit;

namespace Cats.Telescope.Filtering.Tests;

/// <summary>
/// The Environment Variables tab links a Key Vault reference to the secret in the Azure portal.
/// Both reference syntaxes of the platform have to be recognised, and nothing else may be taken
/// for a reference: a plain value that merely looks like one would get a link to a vault that
/// does not exist, and a mistyped destination would open the wrong secret.
/// </summary>
public class KeyVaultReferenceTests
{
    private const string Version = "0a8f4d9f3c2b1e4d5c6b7a8f9e0d1c2b";

    [Theory]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/payment-api-key)", "kv-prod/payment-api-key", null)]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/payment-api-key/" + Version + ")", "kv-prod/payment-api-key", Version)]
    [InlineData("@Microsoft.KeyVault(VaultName=kv-prod;SecretName=payment-api-key)", "kv-prod/payment-api-key", null)]
    [InlineData("@Microsoft.KeyVault(VaultName=kv-prod;SecretName=payment-api-key;SecretVersion=" + Version + ")", "kv-prod/payment-api-key", Version)]
    [InlineData("@Microsoft.KeyVault(SecretVersion=" + Version + ";SecretName=payment-api-key;VaultName=kv-prod)", "kv-prod/payment-api-key", Version)]
    // a vault behind a private endpoint keeps its name as the first label of the host
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.privatelink.vaultcore.azure.net/secrets/payment-api-key)", "kv-prod/payment-api-key", null)]
    [InlineData("@microsoft.keyvault(secreturi=https://kv-prod.vault.azure.net/secrets/payment-api-key)", "kv-prod/payment-api-key", null)]
    [InlineData("  @Microsoft.KeyVault( SecretUri = https://kv-prod.vault.azure.net/secrets/payment-api-key )  ", "kv-prod/payment-api-key", null)]
    [InlineData("@Microsoft.KeyVault(SecretUri=\"https://kv-prod.vault.azure.net/secrets/payment-api-key\")", "kv-prod/payment-api-key", null)]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/payment-api-key/)", "kv-prod/payment-api-key", null)]
    public void BothSyntaxesNameTheVaultAndTheSecret(string value, string destination, string version)
    {
        KeyVaultReference? parsed = KeyVaultReference.Parse(value);

        Assert.True(parsed.HasValue, $"not a reference: {value}");
        Assert.Equal(destination, parsed.Value.Destination);
        Assert.Equal(version, parsed.Value.Version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://kv-prod.vault.azure.net/secrets/payment-api-key")]
    [InlineData("connection-string-here")]
    // the value has to be the reference, from the first character to the last
    [InlineData("prefix @Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/payment-api-key)")]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/payment-api-key) suffix")]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/payment-api-key")]
    [InlineData("@Microsoft.KeyVault()")]
    // a key or a certificate is not a secret
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/keys/payment-api-key)")]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/certificates/payment-api-key)")]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/)")]
    [InlineData("@Microsoft.KeyVault(SecretUri=kv-prod.vault.azure.net/secrets/payment-api-key)")]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/payment-api-key/extra/path)")]
    [InlineData("@Microsoft.KeyVault(VaultName=kv-prod)")]
    [InlineData("@Microsoft.KeyVault(SecretName=payment-api-key)")]
    [InlineData("@Microsoft.KeyVault(VaultName=kv-prod;SecretName=)")]
    [InlineData("@Microsoft.KeyVault(VaultName=kv-prod;SecretName=payment-api-key;stray)")]
    // the outer reference does not name a secret of the inner vault
    [InlineData("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/@Microsoft.KeyVault(VaultName=kv-prod;SecretName=payment-api-key))")]
    public void AnythingElseIsNotAReference(string value)
    {
        Assert.False(KeyVaultReference.Parse(value).HasValue, $"taken for a reference: {value}");
    }

    private const string Portal = "https://portal.azure.com/#";
    private const string VaultId = "/subscriptions/11111111-2222-3333-4444-555555555555/resourceGroups/rg-payments/providers/Microsoft.KeyVault/vaults/kv-prod";
    private const string VaultUri = "https://kv-prod.vault.azure.net/";

    // the vault is identified twice, by the resource and by the resource of the vault
    private const string EscapedVaultId = "%2Fsubscriptions%2F11111111-2222-3333-4444-555555555555%2FresourceGroups%2Frg-payments%2Fproviders%2FMicrosoft.KeyVault%2Fvaults%2Fkv-prod";

    private const string SecretVersionsPage = "https://portal.azure.com/#view/Microsoft_Azure_KeyVault/ListObjectVersionsRBACBlade/~/overview/objectType/secrets";

    [Fact]
    public void TheLinkIsThePageOfTheSecretVersionsInThePortal()
    {
        KeyVaultReference reference = KeyVaultReference.Parse("@Microsoft.KeyVault(VaultName=kv-prod;SecretName=payment-api-key)").Value;

        // the address the portal itself opens for a secret: both ids escaped, slashes included
        string link = reference.ToPortalUrl(Portal, VaultId, VaultUri);

        Assert.Equal(
            SecretVersionsPage
            + "/objectId/https%3A%2F%2Fkv-prod.vault.azure.net%2Fsecrets%2Fpayment-api-key"
            + "/vaultResourceUri/" + EscapedVaultId
            + "/vaultId/" + EscapedVaultId
            + "/lifecycleState~/null",
            link);
    }

    [Fact]
    public void APinnedVersionDoesNotChangeTheLink()
    {
        // the page lists every version of the secret, the pinned one among them
        KeyVaultReference pinned = KeyVaultReference.Parse("@Microsoft.KeyVault(SecretUri=https://kv-prod.vault.azure.net/secrets/payment-api-key/" + Version + ")").Value;
        KeyVaultReference current = KeyVaultReference.Parse("@Microsoft.KeyVault(VaultName=kv-prod;SecretName=payment-api-key)").Value;

        string link = current.ToPortalUrl(Portal, VaultId, "https://kv-prod.vault.azure.net");

        Assert.Equal(link, pinned.ToPortalUrl(Portal, VaultId, VaultUri));
    }
}
