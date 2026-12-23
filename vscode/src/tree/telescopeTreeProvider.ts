import * as vscode from "vscode";

import { TelescopeService, type AppResourceInfo, type SubscriptionInfo, type TenantInfo } from "../azure/telescopeService";
import { isAuthenticated } from "../azure/auth";
import { FilterBy, filterByLabels } from "../filtering/filterBy";
import type { NodeFilter } from "../filtering/nodeFilter";
import { NodeFilterMatcher } from "../filtering/nodeFilterMatcher";
import { ResourceNode, ResourceNodeType } from "../models/resourceNode";

/**
 * The Telescope resource tree: tenants, subscriptions, resource groups
 * and the app resources. Port of the MainWindow tree with the lazy loading
 * contract of the WPF original (expand triggers a load, errors offer a retry).
 */
export class TelescopeTreeProvider implements vscode.TreeDataProvider<ResourceNode> {
    private readonly _onDidChangeTreeData = new vscode.EventEmitter<ResourceNode | ResourceNode[] | undefined | null>();
    public readonly onDidChangeTreeData = this._onDidChangeTreeData.event;

    private roots: ResourceNode[] | undefined;

    /** Bumped by a full refresh so an in-flight root load cannot republish stale tenants */
    private rootsGeneration = 0;

    /**
     * One subscriptions list per loading session. Expanding each tenant used to
     * list every subscription again. Cleared on Refresh (and therefore on sign-in,
     * which refreshes) and when the list request fails.
     */
    private subscriptionsTask: Promise<SubscriptionInfo[]> | undefined;

    // the tree filter driven by the search: non-matching nodes hide,
    // the matching ones wear match-count badges, like the VS tool window
    private activeTreeFilter: NodeFilter | undefined;
    private activeFilterKey: string | undefined;

    // the per-filter verdicts keep the regex from re-running over the big configs on every render
    private verdictCache = new WeakMap<ResourceNode, boolean>();

    // own resource-name hits. Kept apart from filterMatches: an app whose match
    // lives in a slot copies the slot's matches onto itself, and that copy must
    // not be read as "the app matched by name" or every sibling slot would appear.
    private nameMatchedByOwnContent = new WeakMap<ResourceNode, boolean>();

    // the containers this filter has already auto-expanded via reveal
    private expandedByFilter = new WeakSet<ResourceNode>();

    private treeView: vscode.TreeView<ResourceNode> | undefined;

    constructor(
        private readonly service: TelescopeService,
        private readonly extensionUri: vscode.Uri,
    ) {}

    /**
     * Required by treeView.reveal (it walks the ancestor chain to expand it);
     * the search auto-expansion of the matching groups depends on it
     */
    public getParent(element: ResourceNode): vscode.ProviderResult<ResourceNode> {
        return element.parent;
    }

    public getTreeItem(element: ResourceNode): vscode.TreeItem {
        const item = new vscode.TreeItem(element.label, this.collapsibleStateOf(element));

        item.iconPath = this.iconOf(element);
        item.tooltip = this.tooltipOf(element);
        item.contextValue = this.contextValueOf(element);

        if (element.type === ResourceNodeType.Tenant) {
            item.description = element.id;
        } else if (element.type === ResourceNodeType.Subscription) {
            item.description = element.id;
        }

        // the match-count badges of the active tree filter, like the counters on the VS tree nodes
        if (this.activeTreeFilter) {
            if (this.isResourceLeaf(element) && element.filterMatches && element.filterMatches.length > 0) {
                const badges = element.filterMatches.map((match) => `${filterByLabels[match.by]} ×${match.count}`).join("  ·  ");
                item.description = item.description ? `${item.description}  ·  ${badges}` : badges;
            } else if (this.isContainerNode(element) && element.visibleMatchCount) {
                item.description = `${item.description ? `${item.description}  ·  ` : ""}${element.visibleMatchCount} matches`;
            }
        }

        if (this.isResourceLeaf(element)) {
            item.command = {
                command: "telescope.openDetails",
                title: "Open Details",
                arguments: [element],
            };
        }

        if (element.type === ResourceNodeType.SignIn) {
            item.command = {
                command: "telescope.signIn",
                title: "Sign In to Azure",
                arguments: [],
            };
        }

        if (element.type === ResourceNodeType.Error) {
            item.command = {
                command: "telescope.retryLoading",
                title: "Retry Loading",
                arguments: [element.parent],
            };
        }

        return item;
    }

    public async getChildren(element?: ResourceNode): Promise<ResourceNode[]> {
        const generation = element ? element.loadGeneration : this.rootsGeneration;

        try {
            if (!element) {
                const roots = await this.getRoots(generation);
                if (generation !== this.rootsGeneration) {
                    return this.roots ?? [];
                }
                return this.filterNodes(roots);
            }

            if (element.children !== undefined) {
                return this.filterNodes(element.children);
            }

            const children = await this.loadChildren(element);
            // refresh() bumped the generation while Azure was in flight: keep whatever
            // the newer load has published (or leave the node unloaded)
            if (element.loadGeneration !== generation) {
                return this.filterNodes(element.children ?? []);
            }

            element.children = children;
            element.loadFailed = false;
            return this.filterNodes(element.children);
        } catch (error) {
            if (error instanceof Error && error.name === "AbortError") {
                // The node stays "not loaded" so the next expand tries again (caching []
                // made the node look empty until a manual Refresh). The row is not cached
                // either, but a node without children still reads as "nothing in here":
                // say the load was cancelled, with the same retry as a failed load.
                return [this.errorNode(element, "Loading cancelled. Click to retry")];
            }

            if (element && element.loadGeneration !== generation) {
                return this.filterNodes(element.children ?? []);
            }

            if (!element && generation !== this.rootsGeneration) {
                return this.roots ?? [];
            }

            // replace the loading placeholder with a retryable error node
            console.error("Telescope: loading failed", error);

            if (element) {
                element.children = [this.errorNode(element)];
                element.loadFailed = true;
                return element.children;
            }

            return [this.errorNode()];
        }
    }

    /** Reloads the whole tree or a single node's children */
    public refresh(node?: ResourceNode): void {
        if (!node) {
            this.rootsGeneration++;
            this.roots = undefined;
            this.subscriptionsTask = undefined;
        } else {
            node.loadGeneration++;
            node.children = undefined;
            node.loadFailed = false;
        }

        this._onDidChangeTreeData.fire(node);
    }

    /** The view is required for the programmatic expansion of the matching groups */
    public attachTreeView(view: vscode.TreeView<ResourceNode>): void {
        this.treeView = view;
    }

    /** The filter the search has applied to the tree; the details pane uses it for highlighting */
    public get activeFilter(): NodeFilter | undefined {
        return this.activeTreeFilter;
    }

    /**
     * Applies the search filter to the tree: the non-matching nodes hide and the
     * matching ones show match-count badges, like the filtered tree of the VS
     * tool window. An undefined filter shows everything again.
     */
    public applyTreeFilter(filter: NodeFilter | undefined): void {
        const key = filter
            ? `${filter.searchText}|${filter.filterByOptions}|${filter.ignoreCase ? "i" : ""}|${filter.isRegex ? "re" : ""}`
            : undefined;

        if (key === this.activeFilterKey) {
            return; // the same filter is already applied
        }

        this.activeTreeFilter = filter;
        this.activeFilterKey = key;
        this.verdictCache = new WeakMap();
        this.nameMatchedByOwnContent = new WeakMap();
        this.expandedByFilter = new WeakSet();

        if (this.roots && filter) {
            // precompute the verdicts and badges of the whole loaded tree upfront,
            // so the render passes below reuse them instead of re-running the regex
            this.filterNodes(this.roots);
        }

        this._onDidChangeTreeData.fire(undefined);

        if (filter) {
            this.expandFilteredMatches();
        }
    }

    /**
     * Expands the groups that contain matches: collapsibleState alone does not
     * open already-rendered nodes (the tree keeps their state), so the expansion
     * goes through reveal, which also opens the whole ancestor chain.
     */
    public expandFilteredMatches(): void {
        const view = this.treeView;
        if (!view || !this.activeTreeFilter || !this.roots) {
            return;
        }

        const targets: ResourceNode[] = [];

        const walk = (nodes: ResourceNode[]) => {
            for (const node of nodes) {
                if (this.verdictCache.get(node) !== true) {
                    continue;
                }

                if (this.isContainerNode(node)) {
                    // only the deepest containers are revealed - reveal expands the
                    // whole ancestor chain, so tenant/subscription rows are redundant
                    if (node.type === ResourceNodeType.ResourceGroup
                        && (node.visibleMatchCount ?? 0) > 0
                        && !this.expandedByFilter.has(node)) {
                        targets.push(node);
                    }
                    if (node.children) {
                        walk(node.children);
                    }
                } else if (!this.expandedByFilter.has(node) && (
                    node.children?.some((slot) => (slot.filterMatches?.length ?? 0) > 0)
                    || this.nameMatchedByOwnContent.get(node) === true
                )) {
                    // an app expands when its match lives in a loaded slot, and when
                    // the app itself matched by name so its slots (loaded or not) show
                    targets.push(node);
                }
            }
        };

        walk(this.filterNodes(this.roots));

        if (targets.length === 0) {
            return;
        }

        // reveal in reverse document order, so the view ends up at the topmost match
        console.log(`[Telescope] expanding ${targets.length} matching group(s)`);
        void (async () => {
            for (const target of [...targets].reverse()) {
                this.expandedByFilter.add(target);
                try {
                    await view.reveal(target, { expand: true, select: false, focus: false });
                } catch (error) {
                    // the node vanished under a concurrently changed filter - just skip it
                    console.warn(`[Telescope] reveal of "${target.label}" failed`, error);
                }
            }
        })();
    }

    /** Filters the loaded children by the active tree filter */
    private filterNodes(nodes: ResourceNode[]): ResourceNode[] {
        if (!this.activeTreeFilter) {
            return nodes;
        }

        return nodes.filter((node) => this.passesTreeFilter(node));
    }

    private passesTreeFilter(node: ResourceNode): boolean {
        const cached = this.verdictCache.get(node);
        if (cached !== undefined) {
            return cached;
        }

        const verdict = this.computeTreeFilterVerdict(node);
        this.verdictCache.set(node, verdict);
        return verdict;
    }

    private computeTreeFilterVerdict(node: ResourceNode): boolean {
        const revealed = this.revealedByNamedAncestor(node);

        // resources and slots match by their own content
        if (this.isResourceLeaf(node)) {
            const own = NodeFilterMatcher.matchesCount(node.id, node.data, node.tags, node.environmentVariables, this.activeTreeFilter!);
            node.filterMatches = own.matches;
            const nameMatched = own.matches.some((match) => match.by === FilterBy.ResourceName && match.count > 0);
            // recorded before children are visited, and before a slot's matches
            // are copied onto this node below
            this.nameMatchedByOwnContent.set(node, nameMatched);

            // a resource-name hit shows the node and every descendant. The
            // descendant keeps its own (often empty) match list, so the badge
            // and the group match count do not grow by the extra rows.
            if (nameMatched || revealed) {
                return true;
            }

            if (own.success) {
                return true;
            }

            // an app also passes through a matching loaded slot (slots load on expand, like in VS)
            if (node.children === undefined) {
                return false;
            }

            const matchingSlots = node.children.filter((child) => this.passesTreeFilter(child));

            if (matchingSlots.length > 0) {
                node.filterMatches = matchingSlots.flatMap((slot) => slot.filterMatches ?? []);
                return true;
            }

            return false;
        }

        // containers stay visible while their children are not loaded yet;
        // after the load they vanish when nothing inside matches
        if (node.children === undefined) {
            return true;
        }

        const visibleChildren = node.children.filter((child) => this.passesTreeFilter(child));
        node.visibleMatchCount = this.countVisibleMatches(visibleChildren);
        return visibleChildren.length > 0 || revealed;
    }

    /** True when this node sits under a resource that matched on its own name. */
    private revealedByNamedAncestor(node: ResourceNode): boolean {
        for (let current = node.parent; current; current = current.parent) {
            if (this.nameMatchedByOwnContent.get(current) === true) {
                return true;
            }
        }

        return false;
    }

    private countVisibleMatches(visibleChildren: ResourceNode[]): number {
        return visibleChildren.reduce((total, child) => {
            if (this.isResourceLeaf(child)) {
                return total + 1;
            }
            return total + (child.visibleMatchCount ?? 0);
        }, 0);
    }

    private isContainerNode(node: ResourceNode): boolean {
        return node.type === ResourceNodeType.Tenant
            || node.type === ResourceNodeType.Subscription
            || node.type === ResourceNodeType.ResourceGroup;
    }

    /**
     * Loads the ancestors of the node so it can be revealed;
     * the search controller materializes its results through this path
     */
    public async ensureAncestorsLoaded(node: ResourceNode): Promise<void> {
        const ancestors = node.ancestors().slice(0, -1); // everything except the node itself
        for (const ancestor of ancestors) {
            if (ancestor.children === undefined) {
                await this.getChildren(ancestor);
            }
        }
    }

    private async loadChildren(element: ResourceNode): Promise<ResourceNode[]> {
        switch (element.type) {
            case ResourceNodeType.Tenant:
                return this.loadSubscriptions(element);
            case ResourceNodeType.Subscription:
                return this.loadResourceGroups(element);
            case ResourceNodeType.ResourceGroup:
                return this.loadApps(element);
            case ResourceNodeType.Function:
            case ResourceNodeType.WebService:
                // the deployment slots are loaded lazily, on the first expand of the app node
                return this.loadSlots(element);
            default:
                // Logic Apps have no slots; slot leaves have no children
                return [];
        }
    }

    private async getRoots(generation: number): Promise<ResourceNode[]> {
        if (this.roots !== undefined) {
            return this.roots;
        }

        if (!(await isAuthenticated())) {
            return [new ResourceNode("Sign in to Azure...", ResourceNodeType.SignIn)];
        }

        const tenants: TenantInfo[] = await this.service.getTenantsAsync();

        if (generation !== this.rootsGeneration) {
            return this.roots ?? [];
        }

        this.roots = tenants.map((tenant) => {
            return new ResourceNode(tenant.tenantId, ResourceNodeType.Tenant, tenant.displayName ?? tenant.tenantId);
        });

        if (this.roots.length === 0) {
            this.roots = [new ResourceNode("No tenants available for this account", ResourceNodeType.Empty)];
        }

        return this.roots;
    }

    private subscriptionsOnce(): Promise<SubscriptionInfo[]> {
        if (!this.subscriptionsTask) {
            const task = this.service.getSubscriptionsAsync().then(
                (subscriptions) => subscriptions,
                (error: unknown) => {
                    if (this.subscriptionsTask === task) {
                        this.subscriptionsTask = undefined;
                    }
                    throw error;
                },
            );
            this.subscriptionsTask = task;
        }

        return this.subscriptionsTask;
    }

    private async loadSubscriptions(tenant: ResourceNode): Promise<ResourceNode[]> {
        const subscriptions = await this.subscriptionsOnce();

        return subscriptions
            .filter((subscription) => subscription.tenantId === tenant.id)
            .map((subscription) => this.subscriptionNode(subscription, tenant));
    }

    private subscriptionNode(subscription: SubscriptionInfo, tenant: ResourceNode): ResourceNode {
        const node = new ResourceNode(subscription.subscriptionId, ResourceNodeType.Subscription, subscription.displayName);
        node.armId = `/subscriptions/${subscription.subscriptionId}`;
        node.tenantId = tenant.id;
        node.parent = tenant;
        return node;
    }

    private async loadResourceGroups(subscription: ResourceNode): Promise<ResourceNode[]> {
        const subscriptionInfo: SubscriptionInfo = {
            subscriptionId: subscription.id,
            displayName: subscription.label,
            tenantId: subscription.tenantId ?? "",
        };

        const groups = await this.service.getResourceGroupsAsync(subscriptionInfo);

        return groups.map((group) => {
            const node = new ResourceNode(group.name, ResourceNodeType.ResourceGroup);
            node.armId = group.id;
            node.tenantId = subscription.tenantId;
            node.parent = subscription;
            return node;
        });
    }

    private async loadApps(group: ResourceNode): Promise<ResourceNode[]> {
        const subscription = group.parent!;
        const subscriptionInfo: SubscriptionInfo = {
            subscriptionId: subscription.id,
            displayName: subscription.label,
            tenantId: subscription.tenantId ?? "",
        };

        const [logicApps, webApps] = await Promise.all([
            this.service.getLogicAppsAsync(subscriptionInfo, group.id),
            this.service.getWebAppsAsync(subscriptionInfo, group.id),
        ]);

        const nodes = [
            ...logicApps.map((app) => this.appNode(app, ResourceNodeType.LogicApp, group)),
            ...webApps.map((app) => this.appNode(app, app.kind === "function" ? ResourceNodeType.Function : ResourceNodeType.WebService, group)),
        ];

        nodes.sort((left, right) => left.label.localeCompare(right.label));

        if (nodes.length === 0) {
            return [new ResourceNode("No Logic Apps, App Services or Function Apps", ResourceNodeType.Empty, "No Logic Apps, App Services or Function Apps")];
        }

        return nodes;
    }

    private async loadSlots(app: ResourceNode): Promise<ResourceNode[]> {
        const group = app.parent!;
        const subscription = group.parent!;
        const subscriptionInfo: SubscriptionInfo = {
            subscriptionId: subscription.id,
            displayName: subscription.label,
            tenantId: subscription.tenantId ?? "",
        };

        const slots = await this.service.getSlotsAsync(subscriptionInfo, group.id, app.id);

        return slots.map((slot) => {
            const node = new ResourceNode(slot.name, ResourceNodeType.DeploymentSlot);
            node.armId = slot.armId;
            node.data = slot.data;
            node.configurationError = slot.configurationError;
            node.tags = slot.tags;
            node.environmentVariables = slot.environmentVariables;
            node.environmentVariablesError = slot.environmentVariablesError;
            node.tenantId = app.tenantId;
            node.parent = app;
            return node;
        });
    }

    private appNode(app: AppResourceInfo, type: ResourceNodeType, group: ResourceNode): ResourceNode {
        const node = new ResourceNode(app.name, type);
        node.armId = app.armId;
        node.data = app.data;
        node.configurationError = app.configurationError;
        node.tags = app.tags;
        node.environmentVariables = app.environmentVariables;
        node.environmentVariablesError = app.environmentVariablesError;
        node.tenantId = group.tenantId;
        node.parent = group;
        return node;
    }

    /** A row that offers the retry of a children load that did not complete */
    private errorNode(parent?: ResourceNode, label = "Loading failed. Click to retry"): ResourceNode {
        const node = new ResourceNode(label, ResourceNodeType.Error);
        node.parent = parent;
        return node;
    }

    private isResourceLeaf(element: ResourceNode): boolean {
        return element.type === ResourceNodeType.LogicApp
            || element.type === ResourceNodeType.Function
            || element.type === ResourceNodeType.WebService
            || element.type === ResourceNodeType.DeploymentSlot;
    }

    private collapsibleStateOf(element: ResourceNode): vscode.TreeItemCollapsibleState {
        switch (element.type) {
            case ResourceNodeType.Tenant:
            case ResourceNodeType.Subscription:
            case ResourceNodeType.ResourceGroup:
                // under the active filter the groups with matches expand,
                // so the matching resources are visible without extra clicks
                return this.activeTreeFilter && (element.visibleMatchCount ?? 0) > 0
                    ? vscode.TreeItemCollapsibleState.Expanded
                    : vscode.TreeItemCollapsibleState.Collapsed;
            case ResourceNodeType.Function:
            case ResourceNodeType.WebService:
                // expandable for the deployment slots; an app without slots just shows no children.
                // Under the filter an app expands when its match lives in a loaded slot,
                // and when the app itself matched by name so the slots are on screen.
                if (this.activeTreeFilter && (
                    this.nameMatchedByOwnContent.get(element) === true
                    || element.children?.some((slot) => (slot.filterMatches?.length ?? 0) > 0)
                )) {
                    return vscode.TreeItemCollapsibleState.Expanded;
                }
                return vscode.TreeItemCollapsibleState.Collapsed;
            default:
                return vscode.TreeItemCollapsibleState.None;
        }
    }

    private iconOf(element: ResourceNode): vscode.ThemeIcon | vscode.Uri {
        const icon = (name: string) => vscode.Uri.joinPath(this.extensionUri, "resources", "icons", name);

        switch (element.type) {
            case ResourceNodeType.Subscription:
                return icon("User-Subscriptions.svg");
            case ResourceNodeType.ResourceGroup:
                return icon("Resource-Groups.svg");
            case ResourceNodeType.LogicApp:
                return icon("Logic-Apps.svg");
            case ResourceNodeType.Function:
                return icon("Function-Apps.svg");
            case ResourceNodeType.WebService:
                return icon("App-Services.svg");
            case ResourceNodeType.DeploymentSlot:
                // a slot wears the icon of its parent app
                return element.parent?.type === ResourceNodeType.Function
                    ? icon("Function-Apps.svg")
                    : icon("App-Services.svg");
            case ResourceNodeType.SignIn:
                return new vscode.ThemeIcon("sign-in");
            case ResourceNodeType.Error:
                return new vscode.ThemeIcon("alert");
            case ResourceNodeType.Empty:
                return new vscode.ThemeIcon("circle-outline");
            default:
                return new vscode.ThemeIcon("globe");
        }
    }

    private tooltipOf(element: ResourceNode): vscode.MarkdownString | string {
        const lines = [element.armId ?? element.label];
        if (element.configurationError) {
            lines.push(`Configuration: ${element.configurationError}`);
        }
        if (element.environmentVariablesError) {
            lines.push(`App settings: ${element.environmentVariablesError}`);
        }

        return lines.join("\n");
    }

    private contextValueOf(element: ResourceNode): string | undefined {
        if (this.isResourceLeaf(element)) {
            return "telescope.resource";
        }

        if (element.type === ResourceNodeType.ResourceGroup) {
            return "telescope.group";
        }

        return undefined;
    }
}
