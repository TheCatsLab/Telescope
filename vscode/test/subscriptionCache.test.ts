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
    Uri: { joinPath: (...parts: unknown[]) => ({ fsPath: parts.map(String).join("/") }) },
    MarkdownString: class {},
}));

import type { SubscriptionInfo } from "../src/azure/telescopeService";
import { ResourceNode, ResourceNodeType } from "../src/models/resourceNode";
import { TelescopeTreeProvider } from "../src/tree/telescopeTreeProvider";

const subscriptions: SubscriptionInfo[] = [
    { subscriptionId: "sub-1", displayName: "One", tenantId: "tenant-a" },
    { subscriptionId: "sub-2", displayName: "Two", tenantId: "tenant-b" },
];

describe("subscription list cache", () => {
    it("lists subscriptions once while expanding every tenant, and again after refresh", async () => {
        let calls = 0;
        const service = {
            getSubscriptionsAsync: () => {
                calls++;
                return Promise.resolve(subscriptions);
            },
        };
        const provider = new TelescopeTreeProvider(service as never, {} as never);
        const tenantA = new ResourceNode("tenant-a", ResourceNodeType.Tenant);
        const tenantB = new ResourceNode("tenant-b", ResourceNodeType.Tenant);

        const [childrenA, childrenB] = await Promise.all([
            provider.getChildren(tenantA),
            provider.getChildren(tenantB),
        ]);

        expect(calls).toBe(1);
        expect(childrenA.map((node) => node.id)).toEqual(["sub-1"]);
        expect(childrenB.map((node) => node.id)).toEqual(["sub-2"]);

        provider.refresh();
        // a full refresh builds new tenant nodes; the subscriptions list is fetched once more
        const reloaded = new ResourceNode("tenant-a", ResourceNodeType.Tenant);
        await provider.getChildren(reloaded);
        expect(calls).toBe(2);
    });
});
