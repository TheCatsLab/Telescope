/**
 * The only URL the details webview may ask the extension to open.
 * Compared with the node's already-computed portal link, and checked as a
 * real https URL on portal.azure.com, so a compromised script cannot pass
 * javascript: or a look-alike host to openExternal.
 */
export function isAllowedPortalUrl(candidate: string, expected: string | null | undefined): boolean {
    if (!candidate || !expected || candidate !== expected) {
        return false;
    }

    let url: URL;
    try {
        url = new URL(candidate);
    } catch {
        return false;
    }

    return url.protocol === "https:"
        && url.hostname === "portal.azure.com"
        && url.username === ""
        && url.password === "";
}
