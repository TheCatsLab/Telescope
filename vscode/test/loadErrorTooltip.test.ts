import { describe, expect, it, vi } from "vitest";

vi.mock("vscode", () => ({
    EventEmitter: class {
        public readonly event = () => ({ dispose() { /* unused */ } });
        public fire(): void { /* unused */ }
    },
    TreeItem: class {
        public constructor(public label: string, public collapsibleState?: number) {}
    },
    TreeItemCollapsibleState: { None: 0, Collapsed: 1, Expanded: 2 },
    ThemeIcon: class {
        public constructor(public id: string) {}
    },
    Uri: { joinPath: (...parts: unknown[]) => ({ fsPath: parts.map(String).join("/") }) },
    MarkdownString: class {},
}));

import { ResourceNode, ResourceNodeType } from "../src/models/resourceNode";
import { TelescopeTreeProvider } from "../src/tree/telescopeTreeProvider";

describe("tree load errors", () => {
    it("puts a settings failure on the tree tooltip", () => {
        const provider = new TelescopeTreeProvider({} as never, {} as never);
        const node = new ResourceNode("app", ResourceNodeType.WebService);
        node.armId = "/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Web/sites/app";
        node.environmentVariablesError = "Access denied (403)";
        node.configurationError = "Request failed (500)";

        const item = provider.getTreeItem(node);
        const tooltip = String(item.tooltip);

        expect(tooltip).toContain(node.armId);
        expect(tooltip).toContain("App settings: Access denied (403)");
        expect(tooltip).toContain("Configuration: Request failed (500)");
    });
});
