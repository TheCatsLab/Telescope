import { afterAll, describe, expect, it, vi } from "vitest";

const vscodeState = vi.hoisted(() => ({
    html: "",
    title: "",
    created: 0,
    posted: [] as unknown[],
    htmlWrites: 0,
    reveals: [] as unknown[][],
    messageHandler: undefined as undefined | ((message: { type: string; text?: string }) => void),
    openExternal: vi.fn(),
}));

vi.mock("vscode", () => ({
    window: {
        createWebviewPanel: (_viewType: string, title: string) => {
            vscodeState.created += 1;
            vscodeState.title = title;
            return {
                webview: {
                    set html(value: string) { vscodeState.html = value; vscodeState.htmlWrites += 1; },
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
                reveal(...args: unknown[]) { vscodeState.reveals.push(args); },
                get title() { return vscodeState.title; },
                set title(value: string) { vscodeState.title = value; },
            };
        },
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

    it("rebinds the open panel to the selected resource and keeps each tab's count on that resource", () => {
        const serviceTicket = "serviceticket-scheduled-to-readyforautodispatch-test-eu";
        const unitFileLoad = "unitfileload-qualtydistrbn-test-eu-st-la";
        const siteHost = `${unitFileLoad}.eastus-01.azurewebsites.net`;
        const hiddenSetting = "unitfileload.eastus-01.azurewebsites.net";

        const stuck = new ResourceNode(serviceTicket, ResourceNodeType.LogicApp);
        stuck.armId = "/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Logic/workflows/serviceticket";
        stuck.data = JSON.stringify({
            name: serviceTicket,
            accessEndpoint: "https://prod-44.westeurope.logic.azure.com/workflows/notify",
        });

        const selected = new ResourceNode(unitFileLoad, ResourceNodeType.WebService);
        selected.armId = "/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/unitfileload";
        selected.data = JSON.stringify({
            name: unitFileLoad,
            hostNames: [siteHost],
            enabledHostNames: [siteHost, `${unitFileLoad}.scm.eastus-01.azurewebsites.net`],
        });
        selected.environmentVariables = {
            WEBSITE_HOSTNAME: hiddenSetting,
            SCM_HOSTNAME: "unitfileload.scm.eastus-01.azurewebsites.net",
            FUNCTIONS_WORKER_RUNTIME: "dotnet",
        };

        const environmentOnly = new NodeFilter({
            searchText: "azurewebsite",
            filterByOptions: FilterBy.ResourceEnvironmentVariableKeys | FilterBy.ResourceEnvironmentVariableValues,
            ignoreCase: true,
            isRegex: false,
        });

        const before = vscodeState.created;
        DetailsPanel.open(stuck, environmentOnly, {} as never);
        expect(vscodeState.created).toBe(before + 1);
        expect(vscodeState.title).toContain(serviceTicket);

        DetailsPanel.showSelection(selected, environmentOnly, {} as never);

        expect(vscodeState.created).toBe(before + 1);
        expect(vscodeState.title).toBe(`${unitFileLoad} — Telescope`);
        expect(vscodeState.html).toContain(`"name":"${unitFileLoad}"`);
        expect(vscodeState.html).not.toContain(serviceTicket);
        expect(vscodeState.html).toContain(siteHost);
        expect(vscodeState.html).not.toContain(hiddenSetting);
        expect(vscodeState.html).toContain('"configurationCount":0');
        expect(vscodeState.html).toContain('"highlightConfiguration":false');
        expect(vscodeState.html).toContain('"environmentCount":2');
        expect(vscodeState.html).toContain('"highlightEnvironmentValues":true');
        expect(vscodeState.html).toContain("DATA.filter.highlightConfiguration ? regex : null");
        expect(vscodeState.html).toContain("DATA.filter.configurationCount");
        expect(vscodeState.html).toContain("DATA.filter.environmentCount");
    });

    it("does not re-render or take the focus when the selection lands on the resource already shown", () => {
        const shown = resource("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/selection-shown");

        DetailsPanel.open(shown, undefined, {} as never);
        vscodeState.htmlWrites = 0;
        vscodeState.reveals.length = 0;

        DetailsPanel.showSelection(shown, undefined, {} as never);
        DetailsPanel.showSelection(shown, undefined, {} as never);

        expect(vscodeState.htmlWrites).toBe(0);
        expect(vscodeState.reveals).toEqual([]);
    });

    it("leaves the keyboard focus in the tree when the selection moves the panel to another resource", () => {
        const first = resource("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/selection-first");
        const second = resource("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/selection-second");

        DetailsPanel.open(first, undefined, {} as never);
        vscodeState.reveals.length = 0;

        DetailsPanel.showSelection(second, undefined, {} as never);

        expect(vscodeState.html).toContain("sites/selection-second");
        // reveal(viewColumn, preserveFocus): the second argument keeps the focus where it is
        expect(vscodeState.reveals).toHaveLength(1);
        expect(vscodeState.reveals[0][1]).toBe(true);
    });

    it("keeps a failed retry on the resource it was clicked for", async () => {
        const first = resource("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/retry-first");
        const second = resource("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/retry-second");

        DetailsPanel.open(first, undefined, {} as never);

        let rejectReload: (error: Error) => void = () => undefined;
        DetailsPanel.setReloader(() => new Promise<void>((_resolve, reject) => {
            rejectReload = reject;
        }));

        vscodeState.messageHandler?.({ type: "retry-details" });

        // the tree selection moves the open panel to another resource while the reload is in flight
        DetailsPanel.showSelection(second, undefined, {} as never);
        vscodeState.htmlWrites = 0;

        rejectReload(Object.assign(new Error("denied"), { statusCode: 403 }));
        await vi.waitFor(() => expect(first.configurationError).toBe("Access denied (403)"));

        expect(second.configurationError).toBeUndefined();
        expect(vscodeState.htmlWrites).toBe(0);
        expect(vscodeState.html).toContain("sites/retry-second");

        DetailsPanel.setReloader(async () => undefined);
    });
});
