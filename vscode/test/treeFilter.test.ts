import { describe, expect, it, vi } from "vitest";
import * as vscode from "vscode";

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

vi.mock("../src/azure/auth", () => ({
    isAuthenticated: () => Promise.resolve(true),
}));

import type { AppResourceInfo, ResourceGroupInfo, SubscriptionInfo, TenantInfo } from "../src/azure/telescopeService";
import { FilterBy, defaultFilterByOptions } from "../src/filtering/filterBy";
import { NodeFilter } from "../src/filtering/nodeFilter";
import type { FilterMatch } from "../src/filtering/nodeFilterResult";
import { ResourceNode, ResourceNodeType } from "../src/models/resourceNode";
import { TelescopeTreeProvider } from "../src/tree/telescopeTreeProvider";

const tenant: TenantInfo = { tenantId: "t1", displayName: "Tenant" };
const subscription: SubscriptionInfo = { subscriptionId: "s1", displayName: "Sub", tenantId: "t1" };
const group: ResourceGroupInfo = { name: "rg", id: "/subscriptions/s1/resourceGroups/rg" };

function app(name: string, environmentVariables: Record<string, string> | null = null): AppResourceInfo & { kind: "function" } {
    return {
        name,
        armId: `/subscriptions/s1/resourceGroups/rg/providers/Microsoft.Web/sites/${name}`,
        data: null,
        tags: null,
        environmentVariables,
        kind: "function",
    };
}

function slot(name: string, environmentVariables: Record<string, string> | null = null): AppResourceInfo {
    return {
        name,
        armId: `/subscriptions/s1/resourceGroups/rg/providers/Microsoft.Web/sites/payments-api/slots/${name}`,
        data: null,
        tags: null,
        environmentVariables,
    };
}

function service() {
    return {
        getTenantsAsync: () => Promise.resolve([tenant]),
        getSubscriptionsAsync: () => Promise.resolve([subscription]),
        getResourceGroupsAsync: () => Promise.resolve([group]),
        getLogicAppsAsync: () => Promise.resolve([]),
        getWebAppsAsync: () => Promise.resolve([
            app("payments-api", { SLOT_HINT: "only-on-app" }),
            app("billing-api"),
        ]),
        getSlotsAsync: (_subscription: SubscriptionInfo, _groupName: string, siteName: string) => {
            if (siteName !== "payments-api") {
                return Promise.resolve([]);
            }

            return Promise.resolve([
                slot("staging", { SLOT_HINT: "staging-secret" }),
                slot("production", { OTHER: "nope" }),
            ]);
        },
    };
}

function provider(): TelescopeTreeProvider {
    return new TelescopeTreeProvider(service() as never, {} as never);
}

function search(text: string, filterByOptions: number): NodeFilter {
    return new NodeFilter({ searchText: text, filterByOptions, ignoreCase: true, isRegex: false });
}

async function loadPaymentsApp(tree: TelescopeTreeProvider): Promise<{ group: ResourceNode; app: ResourceNode; slots: ResourceNode[] }> {
    const tenants = await tree.getChildren();
    const subscriptions = await tree.getChildren(tenants[0]);
    const groups = await tree.getChildren(subscriptions[0]);
    const apps = await tree.getChildren(groups[0]);
    const payments = apps.find((node) => node.id === "payments-api");
    if (!payments) {
        throw new Error("payments-api was not loaded");
    }

    const slots = await tree.getChildren(payments);
    return { group: groups[0], app: payments, slots };
}

function matchTotal(nodes: Array<ResourceNode | undefined>): number {
    return nodes.reduce((total, node) => {
        const own = (node?.filterMatches ?? []).reduce((sum, match) => sum + match.count, 0);
        return total + own;
    }, 0);
}

function countsFor(matches: FilterMatch[] | undefined, by: number): number {
    return (matches ?? []).filter((match) => match.by === by).reduce((total, match) => total + match.count, 0);
}

describe("resource-name search shows descendants", () => {
    it("shows a name match's slots and a nested descendant without extra match counts", async () => {
        const tree = provider();
        const loaded = await loadPaymentsApp(tree);
        const nested = new ResourceNode("nested-worker", ResourceNodeType.DeploymentSlot);
        nested.parent = loaded.slots[0];
        loaded.slots[0].children = [nested];

        tree.applyTreeFilter(search("payments-api", FilterBy.ResourceName));

        const slots = await tree.getChildren(loaded.app);
        const nestedShown = await tree.getChildren(loaded.slots.find((node) => node.id === "staging"));
        const item = tree.getTreeItem(loaded.app);

        expect(slots.map((node) => node.id).sort()).toEqual(["production", "staging"]);
        expect(nestedShown.map((node) => node.id)).toEqual(["nested-worker"]);
        expect(countsFor(loaded.app.filterMatches, FilterBy.ResourceName)).toBe(1);
        expect(loaded.slots.every((node) => (node.filterMatches ?? []).length === 0)).toBe(true);
        expect((nested.filterMatches ?? []).length).toBe(0);
        expect(matchTotal([loaded.app, ...loaded.slots, nested])).toBe(1);
        expect(loaded.group.visibleMatchCount).toBe(1);
        expect(item.collapsibleState).toBe(vscode.TreeItemCollapsibleState.Expanded);
        expect(String(item.description ?? "")).toContain("name ×1");
        expect(tree.getTreeItem(nested).description).toBeUndefined();
    });

    it("shows the parent path when a child matches by name and hides the unmatched sibling", async () => {
        const tree = provider();
        const loaded = await loadPaymentsApp(tree);

        tree.applyTreeFilter(search("staging", FilterBy.ResourceName));

        const apps = await tree.getChildren(loaded.group);
        const slots = await tree.getChildren(loaded.app);

        expect(apps.map((node) => node.id)).toEqual(["payments-api"]);
        expect(slots.map((node) => node.id)).toEqual(["staging"]);
        expect(loaded.group.visibleMatchCount).toBe(1);
        expect(countsFor(loaded.slots.find((node) => node.id === "staging")?.filterMatches, FilterBy.ResourceName)).toBe(1);
        expect(matchTotal(slots)).toBe(1);
    });

    it("does not show unmatched slots when the app matched on another scope", async () => {
        const tree = provider();
        const loaded = await loadPaymentsApp(tree);

        tree.applyTreeFilter(search("only-on-app", FilterBy.ResourceEnvironmentVariableValues));

        const slots = await tree.getChildren(loaded.app);
        const apps = await tree.getChildren(loaded.group);

        expect(apps.map((node) => node.id)).toEqual(["payments-api"]);
        expect(slots).toEqual([]);
        expect(loaded.group.visibleMatchCount).toBe(1);
        expect(countsFor(loaded.app.filterMatches, FilterBy.ResourceEnvironmentVariableValues)).toBe(1);
        expect(countsFor(loaded.app.filterMatches, FilterBy.ResourceName)).toBe(0);
    });

    it("does not treat an env hit as a name hit when the name scope is also enabled", async () => {
        const tree = provider();
        const loaded = await loadPaymentsApp(tree);

        tree.applyTreeFilter(search("only-on-app", defaultFilterByOptions));

        expect(await tree.getChildren(loaded.app)).toEqual([]);
        expect(loaded.group.visibleMatchCount).toBe(1);
    });

    it("shows every slot when the name scope is on and the name matches, even if other scopes are on", async () => {
        const tree = provider();
        const loaded = await loadPaymentsApp(tree);

        tree.applyTreeFilter(search("payments-api", defaultFilterByOptions));

        const slots = await tree.getChildren(loaded.app);

        expect(slots.map((node) => node.id).sort()).toEqual(["production", "staging"]);
        expect(matchTotal([loaded.app, ...slots])).toBe(1);
        expect(loaded.group.visibleMatchCount).toBe(1);
    });

    it("shows only the slot that matched an env value and hides its sibling", async () => {
        const tree = provider();
        const loaded = await loadPaymentsApp(tree);

        tree.applyTreeFilter(search("staging-secret", FilterBy.ResourceEnvironmentVariableValues));

        const apps = await tree.getChildren(loaded.group);
        const slots = await tree.getChildren(loaded.app);

        expect(apps.map((node) => node.id)).toEqual(["payments-api"]);
        expect(slots.map((node) => node.id)).toEqual(["staging"]);
        expect(loaded.group.visibleMatchCount).toBe(1);
        expect(matchTotal(slots)).toBe(1);
    });
});
