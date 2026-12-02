import { afterAll, describe, expect, it, vi } from "vitest";

const vscodeState = vi.hoisted(() => ({
    html: "",
    posted: [] as unknown[],
    messageHandler: undefined as undefined | ((message: { type: string; text?: string }) => void),
    openExternal: vi.fn(),
}));

vi.mock("vscode", () => ({
    window: {
        createWebviewPanel: () => ({
            webview: {
                set html(value: string) { vscodeState.html = value; },
                get html() { return vscodeState.html; },
                onDidReceiveMessage(handler: (message: { type: string; text?: string }) => void) {
                    vscodeState.messageHandler = handler;
                    return { dispose() { /* unused */ } };
                },
                postMessage(message: unknown) {
                    vscodeState.posted.push(message);
                    return Promise.resolve(true);
                },
            },
            onDidDispose: () => ({ dispose() { /* unused */ } }),
            reveal() { /* unused */ },
            title: "",
        }),
        showInformationMessage: () => undefined,
    },
    Uri: {
        joinPath: (...parts: unknown[]) => ({ fsPath: parts.map(String).join("/") }),
        parse: (value: string) => ({ toString: () => value }),
    },
    ViewColumn: { Beside: 1 },
    env: {
        openExternal: vscodeState.openExternal,
        clipboard: { writeText: async () => undefined },
    },
}));

import { DetailsPanel } from "../src/details/detailsPanel";
import { disposeRegexWorker } from "../src/filtering/safeRegex";
import { FilterBy } from "../src/filtering/filterBy";
import { NodeFilter } from "../src/filtering/nodeFilter";
import { ResourceNode, ResourceNodeType } from "../src/models/resourceNode";

afterAll(() => {
    disposeRegexWorker();
});

const secret = "sk-live-UNIQUE-SECRET-VALUE";

function resource(armId: string): ResourceNode {
    const node = new ResourceNode("app", ResourceNodeType.WebService);
    node.armId = armId;
    node.tenantId = "tenant";
    node.environmentVariables = { API_TOKEN: secret, EMPTY: "" };
    return node;
}

describe("details webview secrets and open", () => {
    it("does not put app-setting values in the initial HTML, and sends them only after Show values", () => {
        vscodeState.posted = [];
        const random = vi.spyOn(Math, "random");
        const node = resource("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/app-1");
        const filter = new NodeFilter({
            searchText: "UNIQUE-SECRET",
            filterByOptions: FilterBy.ResourceEnvironmentVariableValues,
            ignoreCase: true,
            isRegex: false,
        });

        DetailsPanel.open(node, filter, {} as never);

        expect(random).not.toHaveBeenCalled();
        expect(vscodeState.html).toContain('nonce="');
        expect(vscodeState.html).toMatch(/nonce="[0-9a-f]{32}"/);
        expect(vscodeState.html).toContain("API_TOKEN");
        expect(vscodeState.html).toContain('"valueMatches":1');
        expect(vscodeState.html).not.toContain(secret);
        random.mockRestore();

        vscodeState.messageHandler?.({ type: "reveal-env" });
        expect(vscodeState.posted).toEqual([{ type: "env-values", values: [secret, ""] }]);
    });

    it("ignores an open message that is not the node's portal URL", () => {
        vscodeState.openExternal.mockClear();
        const node = resource("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/app-2");
        DetailsPanel.open(node, undefined, {} as never);

        const portal = node.linkToResource ?? "";
        expect(vscodeState.html).toContain(portal);

        vscodeState.messageHandler?.({ type: "open", text: "https://evil.example/phish" });
        vscodeState.messageHandler?.({ type: "open", text: "javascript:alert(1)" });
        vscodeState.messageHandler?.({ type: "open", text: "https://portal.azure.com/#@tenant/resource/subscriptions/other" });
        expect(vscodeState.openExternal).not.toHaveBeenCalled();

        vscodeState.messageHandler?.({ type: "open", text: portal });
        expect(vscodeState.openExternal).toHaveBeenCalledTimes(1);
    });

    it("shows a settings failure instead of an empty tab, and retry can load the keys", async () => {
        const node = resource("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/app-3");
        node.environmentVariables = null;
        node.environmentVariablesError = "Access denied (403)";
        node.data = null;
        node.configurationError = "Access denied (403)";

        DetailsPanel.open(node, undefined, {} as never);

        expect(vscodeState.html).toContain('"envError":"Access denied (403)"');
        expect(vscodeState.html).toContain('"configError":"Access denied (403)"');
        expect(vscodeState.html).toContain('"envVars":null');
        expect(vscodeState.html).not.toContain(secret);

        let retried = 0;
        DetailsPanel.setReloader(async (target) => {
            retried++;
            target.environmentVariablesError = undefined;
            target.configurationError = undefined;
            target.environmentVariables = { API_TOKEN: secret };
            target.data = "{}";
        });

        vscodeState.messageHandler?.({ type: "retry-details" });
        await vi.waitFor(() => expect(retried).toBe(1));

        expect(vscodeState.html).toContain("API_TOKEN");
        expect(vscodeState.html).toContain('"envError":null');
        expect(vscodeState.html).not.toContain(secret);
    });

    it("keeps a genuinely empty settings bag distinct from a failure", () => {
        const node = resource("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/app-4");
        node.environmentVariables = null;
        node.environmentVariablesError = undefined;

        DetailsPanel.open(node, undefined, {} as never);

        expect(vscodeState.html).toContain('"envVars":null');
        expect(vscodeState.html).toContain('"envError":null');
    });
});
