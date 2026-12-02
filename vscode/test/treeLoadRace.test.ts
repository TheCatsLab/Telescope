import { describe, expect, it, vi } from "vitest";

vi.mock("vscode", () => ({
    EventEmitter: class {
        public readonly event = () => ({ dispose() { /* unused */ } });
        public fire(): void { /* the test does not render a tree */ }
    },
    TreeItem: class {
        public constructor(public label: string, public collapsibleState?: number) {}
    },
    TreeItemCollapsibleState: { None: 0, Collapsed: 1, Expanded: 2 },
    ThemeIcon: class {
        public constructor(public id: string) {}
    },
    Uri: { joinPath: (...parts: unknown[]) => ({ fsPath: parts.map(String).join("/") }) },
    MarkdownString: class {
        public constructor(public value?: string) {}
    },
}));

import type { SubscriptionInfo } from "../src/azure/telescopeService";
import { ResourceNode, ResourceNodeType } from "../src/models/resourceNode";
import { TelescopeTreeProvider } from "../src/tree/telescopeTreeProvider";

function abortError(): Error {
    const error = new Error("cancelled");
    error.name = "AbortError";
    return error;
}

function subscription(id: string, tenantId: string): SubscriptionInfo {
    return { subscriptionId: id, displayName: id, tenantId };
}

describe("tree load cancellation and refresh", () => {
    it("does not cache an empty child list when a load is cancelled", async () => {
        let rejectLoad: (error: Error) => void = () => undefined;
        const service = {
            getSubscriptionsAsync: () => new Promise<SubscriptionInfo[]>((_resolve, reject) => {
                rejectLoad = reject;
            }),
        };
        const provider = new TelescopeTreeProvider(service as never, {} as never);
        const tenant = new ResourceNode("tenant-a", ResourceNodeType.Tenant);

        const loading = provider.getChildren(tenant);
        rejectLoad(abortError());
        await expect(loading).resolves.toEqual([]);
        expect(tenant.children).toBeUndefined();

        service.getSubscriptionsAsync = () => Promise.resolve([subscription("sub-a", "tenant-a")]);
        const loaded = await provider.getChildren(tenant);

        expect(loaded.map((node) => node.id)).toEqual(["sub-a"]);
        expect(tenant.children?.map((node) => node.id)).toEqual(["sub-a"]);
    });

    it("still caches a genuinely empty child list", async () => {
        const service = {
            getSubscriptionsAsync: () => Promise.resolve([subscription("sub-b", "other-tenant")]),
        };
        const provider = new TelescopeTreeProvider(service as never, {} as never);
        const tenant = new ResourceNode("tenant-a", ResourceNodeType.Tenant);

        await expect(provider.getChildren(tenant)).resolves.toEqual([]);
        expect(tenant.children).toEqual([]);
    });

    it("does not let an in-flight load overwrite a refresh", async () => {
        let resolveStale: (value: SubscriptionInfo[]) => void = () => undefined;
        const service = {
            getSubscriptionsAsync: () => new Promise<SubscriptionInfo[]>((resolve) => {
                resolveStale = resolve;
            }),
        };
        const provider = new TelescopeTreeProvider(service as never, {} as never);
        const tenant = new ResourceNode("tenant-a", ResourceNodeType.Tenant);

        const stale = provider.getChildren(tenant);
        provider.refresh(tenant);

        let resolveFresh: (value: SubscriptionInfo[]) => void = () => undefined;
        service.getSubscriptionsAsync = () => new Promise<SubscriptionInfo[]>((resolve) => {
            resolveFresh = resolve;
        });
        const fresh = provider.getChildren(tenant);

        resolveFresh([subscription("fresh", "tenant-a")]);
        await expect(fresh).resolves.toEqual([expect.objectContaining({ id: "fresh" })]);
        expect(tenant.children?.map((node) => node.id)).toEqual(["fresh"]);

        resolveStale([subscription("stale", "tenant-a")]);
        await stale;
        expect(tenant.children?.map((node) => node.id)).toEqual(["fresh"]);
    });
});
