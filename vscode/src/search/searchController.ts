import * as vscode from "vscode";

import type { TelescopeService } from "../azure/telescopeService";
import { DetailsPanel } from "../details/detailsPanel";
import { FilterBy, type FilterByValue, defaultFilterByOptions, filterByLabels, hasFlag } from "../filtering/filterBy";
import { NodeFilter } from "../filtering/nodeFilter";
import { NodeFilterMatcher } from "../filtering/nodeFilterMatcher";
import { PATTERN_TOO_COMPLEX } from "../filtering/safeRegex";
import { ResourceNode, ResourceNodeType } from "../models/resourceNode";
import type { TelescopeTreeProvider } from "../tree/telescopeTreeProvider";

interface SearchItem extends vscode.QuickPickItem {
    node?: ResourceNode;
    /** A recent query this item repeats: accepting it fills the input instead of opening details */
    historyQuery?: string;
    /** A disabled filter scope this item enables to widen an empty search */
    widenScope?: FilterByValue;
}

interface SearchState {
    useRegex: boolean;
    matchCase: boolean;
    scopes: number;
}

/** How many items are listed for an empty query; typing filters the whole index */
const MAX_UNFILTERED_ITEMS = 200;

/** How many subscriptions load in parallel while building the search index */
const SUBSCRIPTION_CONCURRENCY = 3;

/** How many resource groups load in parallel within a subscription */
const GROUP_CONCURRENCY = 3;

function isAbortError(error: unknown): boolean {
    return error instanceof Error && error.name === "AbortError";
}

function cancelledBuildError(): Error {
    const error = new Error("Loading cancelled");
    error.name = "AbortError";
    return error;
}

/**
 * Runs the actions over the items with a bounded worker pool;
 * surfaces the first error after all workers settle.
 */
async function mapLimit<T>(items: readonly T[], limit: number, action: (item: T) => Promise<void>): Promise<void> {
    let next = 0;
    let failure: unknown;

    const workers = Array.from({ length: Math.min(limit, items.length) }, async () => {
        while (next < items.length) {
            const item = items[next++];
            try {
                await action(item);
            } catch (error) {
                failure ??= error;
            }
        }
    });

    await Promise.all(workers);

    if (failure) {
        throw failure;
    }
}

/**
 * The Telescope search: a QuickPick that live-filters the loaded resource
 * index with the ported NodeFilter engine, mirroring the search box of the
 * Visual Studio tool window (literal by default, `.*` regex toggle, scopes).
 *
 * The pick opens immediately and streams results in while the index loads
 * in the background (subscriptions and resource groups load in parallel);
 * hiding the pick cancels the loading session.
 */
export class SearchController {
    private index: ResourceNode[] | undefined;
    private indexLoaded = false;
    private indexPromise: Promise<ResourceNode[]> | undefined;

    // the QuickPicks waiting for the batches of the build in flight; a build serves all of
    // them, so a second search opened during a build streams in as well
    private readonly indexBatchListeners = new Set<(batch: ResourceNode[]) => void>();

    // bumped by invalidate(): an index build in flight must not write its result into
    // the cache after the cache was forgotten, or Refresh would leave a stale index
    private indexEpoch = 0;

    private static readonly HISTORY_KEY = "telescope.searchHistory";
    private static readonly HISTORY_LIMIT = 8;

    /** The last accepted query: reopening the pick prefills it and the tree keeps its filter */
    private lastQuery: string | undefined;

    private treeFilterTimer: ReturnType<typeof setTimeout> | undefined;

    /**
     * Holds the tree still while the query changes: the full refresh re-evaluates
     * every loaded node and re-renders the whole view, so it runs once the query
     * settles (or immediately on accept/hide) instead of on every keystroke
     */
    private scheduleTreeFilter(filter: NodeFilter | undefined, immediate = false): void {
        if (this.treeFilterTimer) {
            clearTimeout(this.treeFilterTimer);
            this.treeFilterTimer = undefined;
        }

        if (!filter || immediate) {
            this.provider.applyTreeFilter(filter);
            this.reportPatternTimeout(filter);
            return;
        }

        this.treeFilterTimer = setTimeout(() => {
            this.treeFilterTimer = undefined;
            // a build in flight keeps mutating the tree; its completion applies the filter
            if (!this.indexPromise) {
                this.provider.applyTreeFilter(filter);
                this.reportPatternTimeout(filter);
            }
        }, 400);
    }

    constructor(
        private readonly service: TelescopeService,
        private readonly provider: TelescopeTreeProvider,
        private readonly treeView: vscode.TreeView<ResourceNode>,
        private readonly extensionUri: vscode.Uri,
        private readonly globalState: vscode.Memento,
    ) {}

    /** Forgets the loaded resources; the next search reloads them */
    public invalidate(): void {
        this.indexEpoch++;
        this.index = undefined;
        this.indexLoaded = false;
        // a build already in flight keeps serving its own caller but is not reused
        // and, thanks to the epoch check in buildIndex, does not fill the cache
        this.indexPromise = undefined;
        // stop the loads of the abandoned build; the next build uses a fresh session
        this.service.cancelLoading();
    }

    public async showSearch(): Promise<void> {
        if (!(this.index ?? []).length && !this.indexLoaded) {
            // no index yet - it will be streamed in below
            this.index = [];
        }

        const config = vscode.workspace.getConfiguration("telescope.filter");
        const state: SearchState = {
            useRegex: config.get<boolean>("useRegex", false),
            matchCase: config.get<boolean>("matchCase", false),
            scopes: defaultFilterByOptions
                | (config.get<boolean>("searchConfigurationJson", false) ? FilterBy.ResourceData : 0),
        };

        const quickPick = vscode.window.createQuickPick<SearchItem>();
        quickPick.placeholder = "Loading resources…";
        // the extension filters the items itself; every result carries alwaysShow,
        // so the built-in fuzzy matching on labels cannot hide results whose
        // match lives in tags or environment values rather than in the name
        quickPick.matchOnDescription = false;
        quickPick.matchOnDetail = false;
        quickPick.value = this.lastQuery ?? "";
        quickPick.buttons = [
            scopesButton,
            regexButton,
            caseButton,
        ];
        this.applyTitle(quickPick, state);

        const currentIndex = (): ResourceNode[] => this.index ?? [];

        let disposed = false;
        let debounce: ReturnType<typeof setTimeout> | undefined;
        const refilter = () => {
            if (disposed) {
                return;
            }
            if (debounce) {
                clearTimeout(debounce);
            }
            debounce = setTimeout(() => {
                debounce = undefined;
                if (!disposed) {
                    this.applyFilter(quickPick, currentIndex(), state);
                }
            }, 100);
        };

        const updateCount = () => {
            quickPick.placeholder = `Search across ${currentIndex().length} loaded resources…`;
        };

        // every batch of the index build streams into this pick while it is open
        const onBatch = (): void => {
            if (disposed) {
                return;
            }

            updateCount();
            refilter();
        };

        let accepted = false;

        quickPick.onDidChangeValue(refilter);
        quickPick.onDidTriggerButton((button) => {
            if (button === regexButton) {
                state.useRegex = !state.useRegex;
                this.saveFilterSetting("useRegex", state.useRegex);
            } else if (button === caseButton) {
                state.matchCase = !state.matchCase;
                this.saveFilterSetting("matchCase", state.matchCase);
            } else if (button === scopesButton) {
                void this.pickScopes(state.scopes).then((scopes) => {
                    if (disposed || scopes === undefined) {
                        return;
                    }
                    state.scopes = scopes;
                    const includeConfig = hasFlag(scopes, FilterBy.ResourceData);
                    this.saveFilterSetting("searchConfigurationJson", includeConfig);
                    this.applyTitle(quickPick, state);
                    refilter();
                });
                return;
            }

            this.applyTitle(quickPick, state);
            refilter();
        });
        quickPick.onDidAccept(() => {
            const chosen = quickPick.selectedItems[0] ?? quickPick.activeItems[0];
            console.log(`[Telescope] search accept: "${quickPick.value}" | items shown: ${quickPick.items.length} | chosen: ${chosen ? `"${chosen.label}"` : "none"}`);

            // a recent query fills the input instead of opening anything
            if (chosen?.historyQuery !== undefined) {
                quickPick.value = chosen.historyQuery;
                refilter();
                return;
            }

            // a widen suggestion enables its scope with one click, like the VS empty state
            if (chosen?.widenScope !== undefined) {
                state.scopes |= chosen.widenScope;
                if (chosen.widenScope === FilterBy.ResourceData) {
                    this.saveFilterSetting("searchConfigurationJson", true);
                }
                this.applyTitle(quickPick, state);
                refilter();
                return;
            }

            // placeholder rows ("Still loading…", "No matching resources") must not close the pick
            if (!chosen?.node) {
                return;
            }

            const filter = this.currentFilter(quickPick.value, state);
            accepted = true;
            this.recordHistory(quickPick.value);
            this.lastQuery = quickPick.value;
            // the tree keeps the accepted filter without waiting for the debounce
            this.scheduleTreeFilter(filter, true);
            quickPick.hide();

            void this.revealAndOpen(chosen.node, filter);
        });
        quickPick.onDidHide(() => {
            // a keystroke in the last 100ms must not filter a disposed pick
            disposed = true;
            if (debounce) {
                clearTimeout(debounce);
                debounce = undefined;
            }

            quickPick.dispose();

            this.indexBatchListeners.delete(onBatch);

            if (this.treeFilterTimer) {
                clearTimeout(this.treeFilterTimer);
                this.treeFilterTimer = undefined;
            }

            // Esc (no accepted result) clears the query and the tree filter,
            // like Esc in the VS search box; the loading session cancels as well
            if (!accepted) {
                this.lastQuery = undefined;
                this.provider.applyTreeFilter(undefined);
                this.treeView.message = undefined;

                if (this.indexPromise) {
                    this.service.cancelLoading();
                }
            }
        });

        this.applyFilter(quickPick, currentIndex(), state);
        quickPick.busy = true;
        quickPick.show();

        void this.ensureIndex(onBatch)
            .then(() => {
                if (disposed) {
                    return;
                }
                quickPick.busy = false;
                updateCount();
                refilter();
                // the tree was not re-filtered during the build; apply the query
                // once now, then expand the groups whose matches just arrived
                if (quickPick.value) {
                    this.scheduleTreeFilter(this.currentFilter(quickPick.value, state), true);
                }
                this.provider.expandFilteredMatches();
            })
            .catch((error) => {
                console.error("[Telescope] index build failed", error);
                if (disposed) {
                    return;
                }
                quickPick.busy = false;

                quickPick.placeholder = error instanceof Error && error.name === "AbortError"
                    ? `Loading cancelled - ${currentIndex().length} resources are searchable`
                    : `Loading failed (${error instanceof Error ? error.message : String(error)}) - searching what was loaded`;
            });
    }

    private async ensureIndex(onBatch?: (batch: ResourceNode[]) => void): Promise<ResourceNode[]> {
        if (this.indexLoaded && this.index) {
            return this.index;
        }

        if (onBatch) {
            this.indexBatchListeners.add(onBatch);
        }

        if (this.indexPromise) {
            // the build in flight streams its batches to this caller as well
            return this.indexPromise;
        }

        const build = this.buildIndex();
        this.indexPromise = build;
        // a finished build clears only its own memo, never a newer one
        build.finally(() => {
            if (this.indexPromise === build) {
                this.indexPromise = undefined;
                this.indexBatchListeners.clear();
            }
        }).catch(() => undefined);

        return build;
    }

    /** Streams a batch of the build in flight to every QuickPick waiting for it */
    private notifyIndexBatch(batch: ResourceNode[]): void {
        for (const listener of this.indexBatchListeners) {
            listener(batch);
        }
    }

    /**
     * Loads the whole resource tree through the tree provider, so the index
     * nodes are the real tree nodes: search results can be revealed directly.
     * Subscriptions and resource groups load in parallel pools; every loaded
     * group is streamed to the waiting QuickPicks via the index batch listeners.
     */
    private async buildIndex(): Promise<ResourceNode[]> {
        const epoch = this.indexEpoch;
        const cancellation = this.service.loadingCancellation;
        let superseded = false;

        // the cache was invalidated, or the user cancelled. A cancelled build must
        // not mark its partial list complete; an invalidated one must not publish it.
        const stillCurrent = (): boolean => {
            if (epoch !== this.indexEpoch) {
                superseded = true;
                return false;
            }
            if (cancellation !== this.service.loadingCancellation) {
                throw cancelledBuildError();
            }
            return true;
        };

        // the live counter of the tree status line, like the "N apps loaded…" of the VS tool window
        try {
            const roots = await this.provider.getChildren();
            if (!stillCurrent()) {
                return this.index ?? [];
            }

            if (roots.some((node) => node.type === ResourceNodeType.SignIn)) {
                throw new Error("Telescope: sign in to Azure first (Telescope: Sign In to Azure).");
            }

            // Start from an empty list. A retry after cancel used to append onto the
            // partial index, and groups whose children were already cached were pushed again.
            const leaves: ResourceNode[] = [];
            const seen = new Set<string>();
            this.index = leaves;
            this.indexLoaded = false;

            const addApps = (apps: readonly ResourceNode[]) => {
                const fresh = apps.filter((app) => {
                    const key = app.armId || app.id;
                    if (seen.has(key)) {
                        return false;
                    }
                    seen.add(key);
                    return true;
                });
                if (fresh.length === 0) {
                    return;
                }

                leaves.push(...fresh);
                this.notifyIndexBatch(fresh);
                this.treeView.message = `${leaves.length} resources loaded…`;
            };

            for (const tenant of roots) {
                if (!stillCurrent()) {
                    return leaves;
                }

                const subscriptions = (await this.provider.getChildren(tenant))
                    .filter((node) => node.type === ResourceNodeType.Subscription);

                // one failed subscription or group must not kill the whole index build
                await mapLimit(subscriptions, SUBSCRIPTION_CONCURRENCY, async (subscription) => {
                    if (!stillCurrent()) {
                        return;
                    }

                    let groups: ResourceNode[];

                    try {
                        groups = (await this.provider.getChildren(subscription))
                            .filter((node) => node.type === ResourceNodeType.ResourceGroup);
                    } catch (error) {
                        if (isAbortError(error)) {
                            throw error;
                        }
                        console.warn(`[Telescope] skipping subscription "${subscription.label}"`, error);
                        return;
                    }

                    await mapLimit(groups, GROUP_CONCURRENCY, async (group) => {
                        if (!stillCurrent()) {
                            return;
                        }

                        try {
                            const apps = (await this.provider.getChildren(group))
                                .filter((node) => this.isResourceLeaf(node));
                            addApps(apps);
                        } catch (error) {
                            if (isAbortError(error)) {
                                throw error;
                            }
                            console.warn(`[Telescope] skipping group "${group.label}"`, error);
                        }
                    });
                });
            }

            if (!stillCurrent() || superseded) {
                // the cache was invalidated while building: a newer epoch owns it now,
                // so this build returns what it has without marking the cache loaded
                return leaves;
            }

            this.indexLoaded = true;
            return leaves;
        } finally {
            this.treeView.message = undefined;
        }
    }

    private isResourceLeaf(node: ResourceNode): boolean {
        return node.type === ResourceNodeType.LogicApp
            || node.type === ResourceNodeType.Function
            || node.type === ResourceNodeType.WebService;
    }

    /**
     * Builds the one-click suggestions for the empty search result: every disabled
     * filter scope the user can enable to widen the search, port of the VS empty state
     */
    private buildWidenSuggestions(scopes: number): SearchItem[] {
        const candidates: Array<{ label: string; flag: FilterByValue }> = [
            { label: "Configuration JSON", flag: FilterBy.ResourceData },
            { label: "Tag keys", flag: FilterBy.ResourceTagKeys },
            { label: "Tag values", flag: FilterBy.ResourceTagValues },
            { label: "Environment variable keys", flag: FilterBy.ResourceEnvironmentVariableKeys },
            { label: "Environment variable values", flag: FilterBy.ResourceEnvironmentVariableValues },
            { label: "Resource name", flag: FilterBy.ResourceName },
        ];

        const suggestions = candidates
            .filter((candidate) => !hasFlag(scopes, candidate.flag))
            .map((candidate) => ({
                label: `No matching resources. Enable "${candidate.label}" to widen the search`,
                widenScope: candidate.flag,
                alwaysShow: true,
            }));

        return suggestions.length > 0
            ? suggestions
            : [{ label: "No matching resources", alwaysShow: true }];
    }

    private loadHistory(): string[] {
        return this.globalState.get<string[]>(SearchController.HISTORY_KEY) ?? [];
    }

    private recordHistory(query: string): void {
        const trimmed = query.trim();
        if (!trimmed) {
            return;
        }

        const next = [trimmed, ...this.loadHistory().filter((item) => item !== trimmed)]
            .slice(0, SearchController.HISTORY_LIMIT);

        void this.globalState.update(SearchController.HISTORY_KEY, next);
    }

    private currentFilter(value: string, state: SearchState): NodeFilter | undefined {
        if (!value) {
            return undefined;
        }

        return new NodeFilter({
            searchText: value,
            filterByOptions: state.scopes,
            ignoreCase: !state.matchCase,
            isRegex: state.useRegex,
        });
    }

    private applyFilter(quickPick: vscode.QuickPick<SearchItem>, index: ResourceNode[], state: SearchState): void {
        const filter = this.currentFilter(quickPick.value, state);

        // the "too complex" notice of an earlier query must not outlive that query:
        // no other path rewrites the placeholder while the index is complete
        if (quickPick.placeholder === PATTERN_TOO_COMPLEX) {
            quickPick.placeholder = `Search across ${index.length} loaded resources…`;
        }

        if (this.treeView.message === PATTERN_TOO_COMPLEX) {
            this.treeView.message = undefined;
        }

        if (!filter) {
            if (index.length === 0) {
                quickPick.items = [{ label: "Loading resource index…", alwaysShow: true }];
                return;
            }

            // the recent queries lead the empty pick, like the search history of the VS tool window
            const history = this.loadHistory().map((query) => ({
                label: query,
                description: "recent",
                iconPath: new vscode.ThemeIcon("history"),
                historyQuery: query,
            }));

            const items = [...history, ...index.slice(0, Math.max(0, MAX_UNFILTERED_ITEMS - history.length)).map((node) => this.toItem(node))];
            if (index.length > MAX_UNFILTERED_ITEMS) {
                items.push({
                    label: `…and ${index.length - MAX_UNFILTERED_ITEMS} more. Type to filter.`,
                    alwaysShow: true,
                });
            }
            quickPick.items = items;
            return;
        }

        const items: SearchItem[] = [];

        for (const node of index) {
            const result = NodeFilterMatcher.matchesCount(node.id, node.data, node.tags, node.environmentVariables, filter);

            if (!result.success) {
                continue;
            }

            const item = this.toItem(node);
            item.detail = result.matches.map((match) => `${filterByLabels[match.by]} ×${match.count}`).join("   ·   ");
            items.push(item);
        }

        if (filter.patternTimedOut) {
            // the C# tool window says the pattern is too complex and yields no further matches
            quickPick.placeholder = PATTERN_TOO_COMPLEX;
            this.treeView.message = PATTERN_TOO_COMPLEX;
            quickPick.items = items.length > 0 ? items : [{ label: PATTERN_TOO_COMPLEX, alwaysShow: true }];
            this.scheduleTreeFilter(filter);
            return;
        }

        quickPick.items = items.length > 0
            ? items
            : this.indexPromise
                ? [{ label: `Still loading the index - ${index.length} resources so far, no matches yet…`, alwaysShow: true }]
                : this.buildWidenSuggestions(state.scopes);

        // the live status is cheap, but the tree refresh is not: it re-evaluates
        // every loaded node and re-renders the whole view - so the header counter
        // updates now, and the tree itself is held still until the query settles
        if (filter && this.indexLoaded) {
            const matchCount = items.reduce((total, item) => total + (item.node ? 1 : 0), 0);
            this.treeView.message = `${matchCount} of ${index.length} resources match "${quickPick.value}"`;
        } else if (!filter) {
            this.treeView.message = undefined;
        }

        this.scheduleTreeFilter(filter);
    }

    /**
     * Persists a search toggle. The settings service can reject (a restricted
     * remote window, for example); the failure is logged and shown rather than
     * left as an unhandled rejection.
     */
    private saveFilterSetting(key: "useRegex" | "matchCase" | "searchConfigurationJson", value: boolean): void {
        void vscode.workspace.getConfiguration("telescope.filter")
            .update(key, value, vscode.ConfigurationTarget.Global)
            .then(undefined, (error: unknown) => {
                const detail = error instanceof Error ? error.message : String(error);
                console.error(`[Telescope] failed to save telescope.filter.${key}`, error);
                void vscode.window.showWarningMessage(`Telescope: could not save the search setting (${key}). ${detail}`);
            });
    }

    /** Surfaces a regex that exceeded its match budget, the same hint as the C# tool window. */
    private reportPatternTimeout(filter: NodeFilter | undefined): void {
        if (filter?.patternTimedOut) {
            this.treeView.message = PATTERN_TOO_COMPLEX;
        }
    }

    private toItem(node: ResourceNode): SearchItem {
        const subscription = node.parent?.parent?.label;
        const resourceGroup = node.parent?.label;

        return {
            node,
            label: node.label,
            description: [subscription, resourceGroup].filter(Boolean).join("  ›  "),
            iconPath: this.iconOf(node),
            alwaysShow: true,
        };
    }

    private iconOf(node: ResourceNode): vscode.Uri {
        const icon = (name: string) => vscode.Uri.joinPath(this.extensionUri, "resources", "icons", name);

        switch (node.type) {
            case ResourceNodeType.LogicApp:
                return icon("Logic-Apps.svg");
            case ResourceNodeType.Function:
                return icon("Function-Apps.svg");
            default:
                return icon("App-Services.svg");
        }
    }

    private applyTitle(quickPick: vscode.QuickPick<SearchItem>, state: SearchState): void {
        const mode = state.useRegex ? "Regex" : "Literal";
        const caseMode = state.matchCase ? "match case" : "ignore case";
        const scopes = hasFlag(state.scopes, FilterBy.ResourceData)
            ? "name, tags, env vars, configuration JSON"
            : "name, tags, env vars";

        quickPick.title = `${mode} · ${caseMode} · searching: ${scopes}`;
    }

    private async pickScopes(current: number): Promise<number | undefined> {
        const entries: Array<{ label: string; flag: number; picked: boolean }> = [
            { label: "Resource name", flag: FilterBy.ResourceName, picked: hasFlag(current, FilterBy.ResourceName) },
            { label: "Configuration JSON (slower)", flag: FilterBy.ResourceData, picked: hasFlag(current, FilterBy.ResourceData) },
            { label: "Tag keys", flag: FilterBy.ResourceTagKeys, picked: hasFlag(current, FilterBy.ResourceTagKeys) },
            { label: "Tag values", flag: FilterBy.ResourceTagValues, picked: hasFlag(current, FilterBy.ResourceTagValues) },
            { label: "Environment variable keys", flag: FilterBy.ResourceEnvironmentVariableKeys, picked: hasFlag(current, FilterBy.ResourceEnvironmentVariableKeys) },
            { label: "Environment variable values", flag: FilterBy.ResourceEnvironmentVariableValues, picked: hasFlag(current, FilterBy.ResourceEnvironmentVariableValues) },
        ];

        const picked = await vscode.window.showQuickPick(entries, {
            canPickMany: true,
            title: "Telescope: search scopes",
            placeHolder: "Choose which resource parts to search in",
        });

        if (!picked) {
            return undefined; // dismissed - keep the current scopes
        }

        return picked.reduce((scopes, entry) => scopes | entry.flag, 0);
    }

    private async revealAndOpen(node: ResourceNode, filter: NodeFilter | undefined): Promise<void> {
        try {
            await this.provider.ensureAncestorsLoaded(node);
        } catch (error) {
            console.error("[Telescope] loading the ancestors failed", error);
        }

        try {
            await this.treeView.reveal(node, { select: true, focus: true, expand: true });
        } catch {
            // the node might not be revealable (e.g. a filtered tree) - the details still open
        }

        DetailsPanel.open(node, filter, this.extensionUri);
        console.log(`[Telescope] opened the details of "${node.label}"`);
    }
}

const scopesButton: vscode.QuickInputButton = {
    iconPath: new vscode.ThemeIcon("filter"),
    tooltip: "Choose which resource parts to search in",
};

const regexButton: vscode.QuickInputButton = {
    iconPath: new vscode.ThemeIcon("regex"),
    tooltip: "Treat the search text as a regular expression (invalid patterns fall back to literal)",
};

const caseButton: vscode.QuickInputButton = {
    iconPath: new vscode.ThemeIcon("case-sensitive"),
    tooltip: "Match case",
};
