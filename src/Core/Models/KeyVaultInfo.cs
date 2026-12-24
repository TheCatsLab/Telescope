namespace Cats.Telescope.VsExtension.Core.Models;

/// <summary>
/// A Key Vault vault as the management plane lists it: enough to point at a secret of the
/// vault in the Azure portal
/// </summary>
internal readonly struct KeyVaultInfo
{
    public KeyVaultInfo(string armId, string vaultUri)
    {
        ArmId = armId;
        VaultUri = vaultUri;
    }

    /// <summary>
    /// ARM resource id of the vault
    /// </summary>
    public string ArmId { get; }

    /// <summary>
    /// Data plane address of the vault (https://name.vault.azure.net/) - the portal identifies
    /// a secret of the vault by it
    /// </summary>
    public string VaultUri { get; }
}
