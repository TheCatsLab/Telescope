import { describe, expect, it, vi } from "vitest";

vi.mock("vscode", () => ({
    EventEmitter: class {
        public readonly event = () => ({ dispose() { /* unused */ } });
        public fire(): void { /* unused */ }
    },
    TreeItem: class {
        public constructor(public label: string) {}
    },
    TreeItemCollapsibleState: { None: 0, Collapsed: 1, Expanded: 2 },
    ThemeIcon: class {
        public constructor(public id: string) {}
    },
    Uri: {
        joinPath: (...parts: unknown[]) => ({ fsPath: parts.map(String).join("/") }),
        parse: (value: string) => ({ toString: () => value }),
    },
    MarkdownString: class {},
    window: {
        createWebviewPanel: () => { throw new Error("not used"); },
        showInformationMessage: () => undefined,
        showWarningMessage: () => undefined,
    },
    workspace: { getConfiguration: () => ({ get: () => undefined, update: () => Promise.resolve() }) },
    ConfigurationTarget: { Global: 1 },
    ViewColumn: { Beside: 1 },
    env: { clipboard: { writeText: async () => undefined }, openExternal: () => undefined },
}));

import { TelescopeService } from "../src/azure/telescopeService";
import { ResourceNode, ResourceNodeType } from "../src/models/resourceNode";
import { SearchController } from "../src/search/searchController";

function app(name: string, armId: string): ResourceNode {
    const node = new ResourceNode(name, ResourceNodeType.LogicApp);
    node.armId = armId;
    return node;
}

describe("search index cancellation", () => {
    it("does not keep a cancelled build as a complete index or duplicate resources on retry", async () => {
        const service = new TelescopeService();
        const app1 = app("app-1", "/apps/rg1");
        const app2 = app("app-2", "/apps/rg2");
        const group1 = new ResourceNode("rg1", ResourceNodeType.ResourceGroup);
        const group2 = new ResourceNode("rg2", ResourceNodeType.ResourceGroup);
        const subscription = new ResourceNode("sub", ResourceNodeType.Subscription);
        const tenant = new ResourceNode("tenant", ResourceNodeType.Tenant);

        let cancelSecondGroup = true;
        const provider = {
            getChildren: async (element?: ResourceNode): Promise<ResourceNode[]> => {
                if (!element) {
                    return [tenant];
                }
                if (element === tenant) {
                    return [subscription];
                }
                if (element === subscription) {
                    return [group1, group2];
                }
                if (element === group1) {
                    return [app1];
                }
                if (element === group2) {
                    if (cancelSecondGroup) {
                        // the tree provider swallows AbortError, so the build has to notice the session itself
                        service.cancelLoading();
                        return [];
                    }
                    return [app2];
                }
                return [];
            },
        };

        const treeView = { message: undefined as string | undefined };
        const controller = new SearchController(
            service,
            provider as never,
            treeView as never,
            {} as never,
            { get: () => [], update: async () => undefined } as never,
        );
        const internal = controller as unknown as {
            index: ResourceNode[] | undefined;
            indexLoaded: boolean;
            buildIndex: () => Promise<ResourceNode[]>;
        };

        await expect(internal.buildIndex()).rejects.toThrow(/cancelled/i);
        expect(internal.indexLoaded).toBe(false);
        expect(internal.index?.map((node) => node.armId)).toEqual(["/apps/rg1"]);

        cancelSecondGroup = false;
        const rebuilt = await internal.buildIndex();

        expect(internal.indexLoaded).toBe(true);
        expect(rebuilt.map((node) => node.armId)).toEqual(["/apps/rg1", "/apps/rg2"]);
        expect(new Set(rebuilt.map((node) => node.armId)).size).toBe(rebuilt.length);
    });

    it("streams the batches of the build in flight to a second search as well", async () => {
        const service = new TelescopeService();
        const app1 = app("app-1", "/apps/rg1");
        const tenant = new ResourceNode("tenant", ResourceNodeType.Tenant);
        const subscription = new ResourceNode("sub", ResourceNodeType.Subscription);
        const group = new ResourceNode("rg1", ResourceNodeType.ResourceGroup);

        let releaseGroup: (children: ResourceNode[]) => void = () => undefined;
        let groupRequested = false;
        const provider = {
            getChildren: async (element?: ResourceNode): Promise<ResourceNode[]> => {
                if (!element) {
                    return [tenant];
                }
                if (element === tenant) {
                    return [subscription];
                }
                if (element === subscription) {
                    return [group];
                }
                groupRequested = true;

                return new Promise<ResourceNode[]>((resolve) => {
                    releaseGroup = resolve;
                });
            },
        };

        const controller = new SearchController(
            service,
            provider as never,
            { message: undefined } as never,
            {} as never,
            { get: () => [], update: async () => undefined } as never,
        );
        const internal = controller as unknown as {
            ensureIndex: (onBatch: (batch: ResourceNode[]) => void) => Promise<ResourceNode[]>;
        };

        const first: Array<Array<string>> = [];
        const second: Array<Array<string>> = [];

        const firstSearch = internal.ensureIndex((batch) => first.push(batch.map((node) => node.armId ?? node.id)));
        await vi.waitFor(() => expect(groupRequested).toBe(true));

        // the second search opens while the first build is still waiting for Azure
        const secondSearch = internal.ensureIndex((batch) => second.push(batch.map((node) => node.armId ?? node.id)));
        releaseGroup([app1]);

        await expect(firstSearch).resolves.toHaveLength(1);
        await expect(secondSearch).resolves.toHaveLength(1);

        // the batch streamed into both picks, not only into the one that started the build
        expect(first).toEqual([["/apps/rg1"]]);
        expect(second).toEqual([["/apps/rg1"]]);
    });
});
