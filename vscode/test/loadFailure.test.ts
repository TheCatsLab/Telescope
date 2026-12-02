import { describe, expect, it } from "vitest";

import { describeLoadFailure } from "../src/azure/loadFailure";

describe("load failure text", () => {
    it("names a 403, a 429, and an unexpected status", () => {
        expect(describeLoadFailure({ statusCode: 403 })).toBe("Access denied (403)");
        expect(describeLoadFailure({ response: { status: 429 } })).toBe("Azure throttled the request (429)");
        expect(describeLoadFailure({ status: 500 })).toBe("Request failed (500)");
    });

    it("uses a short error message when the failure has no status", () => {
        expect(describeLoadFailure(new Error("socket hang up"))).toBe("socket hang up");
        expect(describeLoadFailure("nope")).toBe("The request failed");
    });
});
