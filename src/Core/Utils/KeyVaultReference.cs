using System;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// A Key Vault reference stored as the value of an environment variable or an app setting:
/// <c>@Microsoft.KeyVault(SecretUri=https://vault.vault.azure.net/secrets/name[/version])</c>
/// or <c>@Microsoft.KeyVault(VaultName=vault;SecretName=name[;SecretVersion=version])</c>.
/// The reference names a secret, it does not carry the value of the secret
/// </summary>
internal readonly struct KeyVaultReference
{
    private const string Prefix = "@Microsoft.KeyVault(";

    // the page the portal opens for a secret: the list of its versions. The RBAC variant is
    // the one the portal shows for a vault authorized through Azure roles
    private const string SecretVersionsPage = "view/Microsoft_Azure_KeyVault/ListObjectVersionsRBACBlade/~/overview/objectType/secrets";

    private KeyVaultReference(string vaultName, string secretName, string version)
    {
        VaultName = vaultName;
        SecretName = secretName;
        Version = version;
    }

    /// <summary>
    /// Name of the vault: the first label of its DNS name is the name of its ARM resource as well
    /// </summary>
    public string VaultName { get; }

    /// <summary>
    /// Name of the secret
    /// </summary>
    public string SecretName { get; }

    /// <summary>
    /// Version the reference is pinned to, or null when it follows the current version
    /// </summary>
    public string Version { get; }

    /// <summary>
    /// Vault and secret: where the reference points to
    /// </summary>
    public string Destination => $"{VaultName}/{SecretName}";

    /// <summary>
    /// Parses a stored value; returns null when the value is not a Key Vault reference
    /// </summary>
    public static KeyVaultReference? Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string text = value.Trim();

        if (!text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || !text.EndsWith(")", StringComparison.Ordinal))
            return null;

        string body = text.Substring(Prefix.Length, text.Length - Prefix.Length - 1);

        // a reference nested into another one does not name a secret of the outer vault
        if (body.IndexOf(Prefix, StringComparison.OrdinalIgnoreCase) >= 0)
            return null;

        string vault = null, secret = null, version = null, secretUri = null;

        foreach (string part in body.Split(';'))
        {
            string[] pair = part.Split(new[] { '=' }, 2);

            if (pair.Length != 2)
                return null;

            string name = pair[0].Trim();
            string argument = Unquote(pair[1].Trim());

            if (name.Equals("SecretUri", StringComparison.OrdinalIgnoreCase))
                secretUri = argument;
            else if (name.Equals("VaultName", StringComparison.OrdinalIgnoreCase))
                vault = argument;
            else if (name.Equals("SecretName", StringComparison.OrdinalIgnoreCase))
                secret = argument;
            else if (name.Equals("SecretVersion", StringComparison.OrdinalIgnoreCase))
                version = argument;
        }

        if (secretUri != null)
        {
            // the vault is named by its DNS name and the secret by the path: /secrets/name[/version]
            if (!Uri.TryCreate(secretUri, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0)
                return null;

            string[] segments = uri.AbsolutePath.Split('/');

            if (segments.Length < 3 || segments.Length > 4 || !segments[1].Equals("secrets", StringComparison.OrdinalIgnoreCase) || segments[2].Length == 0)
                return null;

            vault = uri.Host.Split('.')[0];
            secret = segments[2];
            version = segments.Length == 4 ? segments[3] : null;
        }

        if (string.IsNullOrEmpty(vault) || string.IsNullOrEmpty(secret))
            return null;

        return new KeyVaultReference(vault, secret, string.IsNullOrEmpty(version) ? null : version);
    }

    /// <summary>
    /// Link to the secret in the Azure portal: the page of its versions, at the address the
    /// portal itself opens for a secret. The secret is identified by the data plane address
    /// <paramref name="vaultUri"/> of the vault, a version pinned by the reference is not part
    /// of the address
    /// </summary>
    /// <param name="portalDomain">root of the portal links, ending with "#"</param>
    /// <param name="vaultArmId">ARM resource id of the vault</param>
    public string ToPortalUrl(string portalDomain, string vaultArmId, string vaultUri)
    {
        string vaultId = Uri.EscapeDataString(vaultArmId);
        string secretId = Uri.EscapeDataString($"{vaultUri.TrimEnd('/')}/secrets/{SecretName}");

        return $"{portalDomain}{SecretVersionsPage}/objectId/{secretId}/vaultResourceUri/{vaultId}/vaultId/{vaultId}/lifecycleState~/null";
    }

    public override string ToString() => Destination;

    // the stored value may quote its arguments
    private static string Unquote(string argument)
    {
        return argument.Length > 1 && argument[0] == '"' && argument[argument.Length - 1] == '"'
            ? argument.Substring(1, argument.Length - 2)
            : argument;
    }
}
