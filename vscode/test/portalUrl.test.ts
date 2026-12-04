import { describe, expect, it } from "vitest";

import { isAllowedPortalUrl } from "../src/details/portalUrl";

const portal = "https://portal.azure.com/#@tenant/resource/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/app";

describe("details open URL allowlist", () => {
    it("allows the node's own https portal.azure.com link", () => {
        expect(isAllowedPortalUrl(portal, portal)).toBe(true);
    });

    it("rejects a different URL, a look-alike host, a non-https scheme, and embedded credentials", () => {
        expect(isAllowedPortalUrl("https://evil.example/phish", portal)).toBe(false);
        expect(isAllowedPortalUrl("javascript:alert(1)", portal)).toBe(false);
        expect(isAllowedPortalUrl("https://portal.azure.com.evil.com/resource", portal)).toBe(false);
        expect(isAllowedPortalUrl("http://portal.azure.com/#@tenant/resource/x", "http://portal.azure.com/#@tenant/resource/x")).toBe(false);
        expect(isAllowedPortalUrl(
            "https://user:pass@portal.azure.com/#@tenant/resource/x",
            "https://user:pass@portal.azure.com/#@tenant/resource/x",
        )).toBe(false);
        expect(isAllowedPortalUrl(
            "https://portal.azure.com/#@other/resource/subscriptions/other",
            portal,
        )).toBe(false);
        expect(isAllowedPortalUrl("", portal)).toBe(false);
        expect(isAllowedPortalUrl(portal, null)).toBe(false);
    });
});
