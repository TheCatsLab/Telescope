import * as vscode from "vscode";

import { signIn } from "./azure/auth";
import { disposeRegexWorker } from "./filtering/safeRegex";
import { TelescopeService, type SubscriptionInfo } from "./azure/telescopeService";
import { DetailsPanel } from "./details/detailsPanel";
import { ResourceNode, ResourceNodeType } from "./models/resourceNode";
import { SearchController } from "./search/searchController";
import { TelescopeTreeProvider } from "./tree/telescopeTreeProvider";

export function activate(context: vscode.ExtensionContext): void {
    console.log("[Telescope] extension is active");

    const service = new TelescopeService();
    const provider = new TelescopeTreeProvider(service, context.extensionUri);
    const treeView = vscode.window.createTreeView("telescopeResources", {
        treeDataProvider: provider,
        canSelectMany: true,
        showCollapseAll: true,
    });
    provider.attachTreeView(treeView);
    const search = new SearchController(service, provider, treeView, context.extensionUri, context.globalState);
    DetailsPanel.setReloader((node) => reloadResourceDetails(service, node));

    // an open details panel follows the tree selection; selecting a row does not open one
    context.subscriptions.push(treeView.onDidChangeSelection((event) => {
        const node = event.selection.find(isActableNode);
        if (node) {
            DetailsPanel.showSelection(node, provider.activeFilter, context.extensionUri);
        }
    }));

    // the app-settings cache retention; "do not store" (0, the default) keeps the secrets out of the memory
    const applyAppSettingsRetention = () => {
        service.applyAppSettingsRetention(
            vscode.workspace.getConfiguration("telescope.cache").get<number>("appSettingsRetention", 0) ?? 0,
        );
    };
    applyAppSettingsRetention();
    const retentionSubscription = vscode.workspace.onDidChangeConfiguration((event) => {
        if (event.affectsConfiguration("telescope.cache.appSettingsRetention")) {
            applyAppSettingsRetention();
        }
    });

    // the cancel button of the view title is only visible while something is loading
    const loadingSubscription = service.onLoadingChange((isLoading) => {
        void vscode.commands.executeCommand("setContext", "telescope.isLoading", isLoading);
    });

    /** The resource nodes the tree commands act on: the context-menu node or the selection */
    const targetNodes = (node?: ResourceNode): ResourceNode[] => {
        const selection = treeView.selection.filter(isActableNode);
        if (node && isActableNode(node)) {
            return selection.includes(node) ? selection : [node];
        }
        return selection;
    };

    const singleTarget = (node?: ResourceNode): ResourceNode | undefined => {
        return targetNodes(node)[0];
    };

    const register = (command: string, handler: (...args: never[]) => unknown) => {
        context.subscriptions.push(vscode.commands.registerCommand(command, handler));
    };

    register("telescope.signIn", () => void signIn());

    register("telescope.refresh", () => {
        search.invalidate();
        provider.refresh();
    });

    register("telescope.cancelLoading", () => service.cancelLoading());

    register("telescope.search", () => void search.showSearch());

    register("telescope.openDetails", (node?: ResourceNode) => {
        const target = singleTarget(node);
        if (target) {
            DetailsPanel.open(target, provider.activeFilter, context.extensionUri);
        }
    });

    register("telescope.copyName", (node?: ResourceNode) => {
        const nodes = targetNodes(node);
        if (nodes.length > 0) {
            void copyToClipboard(nodes.map((item) => item.label).join("\n"));
        }
    });

    register("telescope.copyArmId", (node?: ResourceNode) => {
        const nodes = targetNodes(node);
        if (nodes.length > 0) {
            void copyToClipboard(nodes.map((item) => item.armId ?? item.label).join("\n"));
        }
    });

    register("telescope.copyConfiguration", (node?: ResourceNode) => {
        const target = singleTarget(node);
        if (!target) {
            return;
        }

        if (target.data) {
            void copyToClipboard(target.data);
        } else {
            vscode.window.showWarningMessage(`Telescope: ${target.label} has no configuration JSON to copy.`);
        }
    });

    register("telescope.openInPortal", (node?: ResourceNode) => {
        const nodes = targetNodes(node);
        const links = nodes.map((item) => item.linkToResource).filter((link): link is string => !!link);

        if (links.length === 0) {
            vscode.window.showWarningMessage("Telescope: no Azure portal link for this node.");
            return;
        }

        for (const link of links) {
            void vscode.env.openExternal(vscode.Uri.parse(link));
        }
    });

    register("telescope.retryLoading", (node?: ResourceNode) => {
        provider.refresh(node);
    });

    context.subscriptions.push(treeView, loadingSubscription, retentionSubscription);
}

export function deactivate(): void {
    // kill a regex worker that may still be inside a timed-out match
    disposeRegexWorker();
}

async function reloadResourceDetails(service: TelescopeService, node: ResourceNode): Promise<void> {
    const target = locateReloadTarget(node);
    if (!target) {
        return;
    }

    if (node.type === ResourceNodeType.LogicApp) {
        const loaded = await service.reloadLogicAppConfiguration(target.subscription, target.resourceGroupName, target.siteName);
        node.data = loaded.data;
        node.configurationError = loaded.configurationError;
        return;
    }

    const loaded = await service.reloadWebAppDetails(target.subscription, target.resourceGroupName, target.siteName, target.slotName);
    node.data = loaded.data;
    node.configurationError = loaded.configurationError;
    node.environmentVariables = loaded.environmentVariables;
    node.environmentVariablesError = loaded.environmentVariablesError;
}

function locateReloadTarget(node: ResourceNode): {
    subscription: SubscriptionInfo;
    resourceGroupName: string;
    siteName: string;
    slotName?: string;
} | undefined {
    const describe = (
        subscription: ResourceNode | undefined,
        group: ResourceNode | undefined,
        siteName: string,
        slotName?: string,
    ) => {
        if (!subscription || !group || !siteName) {
            return undefined;
        }

        return {
            subscription: {
                subscriptionId: subscription.id,
                displayName: subscription.label,
                tenantId: subscription.tenantId ?? "",
            },
            resourceGroupName: group.id,
            siteName,
            slotName,
        };
    };

    if (node.type === ResourceNodeType.DeploymentSlot) {
        const app = node.parent;
        return describe(app?.parent?.parent, app?.parent, app?.id ?? "", node.id);
    }

    if (node.type === ResourceNodeType.Function
        || node.type === ResourceNodeType.WebService
        || node.type === ResourceNodeType.LogicApp) {
        return describe(node.parent?.parent, node.parent, node.id);
    }

    return undefined;
}

function isActableNode(node: ResourceNode): boolean {
    return node.type !== ResourceNodeType.Empty
        && node.type !== ResourceNodeType.Error
        && node.type !== ResourceNodeType.SignIn;
}

async function copyToClipboard(text: string): Promise<void> {
    await vscode.env.clipboard.writeText(text);
    vscode.window.showInformationMessage("Telescope: copied to the clipboard.");
}
