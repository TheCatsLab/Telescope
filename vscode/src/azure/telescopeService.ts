import { ResourceManagementClient, type GenericResource } from "@azure/arm-resources";
import { SubscriptionClient } from "@azure/arm-resources-subscriptions";
import { WebSiteManagementClient } from "@azure/arm-appservice";
import { LogicManagementClient } from "@azure/arm-logic";
import { getCredential } from "./auth";
import { describeLoadFailure, type Loaded } from "./loadFailure";

/**
 * Port of src/Core/Services/TelescopeService.cs.
 * Queries tenants, subscriptions, resource groups and the app resources
 * (Logic Apps, App Services, Function Apps) with their configuration.
 *
 * The generic list-by-resource-group API returns only the resource envelope
 * (id, name, type, tags) - the properties/configuration arrive with a
 * follow-up GET per resource, exactly like the C# original does with
 * GenericResource.GetAsync().
 */
export interface TenantInfo {
    tenantId: string;
    displayName?: string;
}

export interface SubscriptionInfo {
    subscriptionId: string;
    displayName: string;
    tenantId: string;
}

export interface ResourceGroupInfo {
    name: string;
    id: string;
}

export interface AppResourceInfo {
    /** Resource name */
    name: string;
    /** Full ARM id */
    armId: string;
    /** Resource configuration (properties) serialized as an indented JSON, or null */
    data: string | null;
    tags: Record<string, string> | null;
    /** App settings, or null when they cannot be retrieved or the bag is empty */
    environmentVariables: Record<string, string> | null;
    /** Set when the configuration request failed. Absent when there is no configuration. */
    configurationError?: string;
    /** Set when app settings failed to load. Absent when the app has no settings. */
    environmentVariablesError?: string;
}

export type WebAppKind = "function" | "web";

/** How many per-resource detail requests run in parallel; keeps ARM from throttling with 429s */
const DETAIL_CONCURRENCY = 12;

/** Bounds the app-settings cache entry count, like the LRU cap of the C# original */
const APP_SETTINGS_CACHE_CAPACITY = 1000;

/** Strips the ARM envelope fields, leaving the resource properties bag */
function stripEnvelope(resource: unknown): Record<string, unknown> {
    const envelope = ["id", "name", "type", "kind", "location", "tags", "identity", "extendedLocation", "systemData"];
    const record = { ...(resource as Record<string, unknown>) };
    for (const key of envelope) {
        delete record[key];
    }
    return record;
}

/** Result of combining signals: dispose removes the listeners the combination installed (fixes #33) */
export interface CombinedSignal {
    signal: AbortSignal;
    dispose: () => void;
}

/**
 * Runs the task thunks with a bounded worker pool; surfaces the first error
 * after all workers settle.
 */
async function runLimited<T>(tasks: Array<() => Promise<T>>): Promise<T[]> {
    const results = new Array<T>(tasks.length);
    let next = 0;
    let failure: unknown;

    const workers = Array.from({ length: Math.min(DETAIL_CONCURRENCY, tasks.length) }, async () => {
        while (next < tasks.length) {
            const index = next++;
            try {
                results[index] = await tasks[index]();
            } catch (error) {
                failure ??= error;
            }
        }
    });

    await Promise.all(workers);

    if (failure) {
        throw failure;
    }

    return results;
}

export class TelescopeService {
    // cancels all the loading operations of the current loading session
    private loadingSession = new AbortController();

    // bumped by cancelLoading so a search index build can tell that its session
    // was cancelled even though getChildren swallows AbortError and returns []
    private cancellationEpoch = 0;

    private loadingCount = 0;
    private readonly loadingListeners = new Set<(isLoading: boolean) => void>();

    private readonly resourceClients = new Map<string, ResourceManagementClient>();
    private readonly websiteClients = new Map<string, WebSiteManagementClient>();
    private readonly logicClients = new Map<string, LogicManagementClient>();

    // the app settings fetched for the search scope are cached keyed by "<subscription>/<group>/<app>[#slot]" -
    // Refresh recreates the nodes and would otherwise re-request every app's settings on the next search;
    // the capacity bounds the entry count and the user-selected retention bounds their lifetime
    // (caching is off by default - the settings often contain secrets), and failed fetches
    // (null) are not cached, so they are retried; port of the ContentCacheRetention feature
    private readonly appSettingsCache = new Map<string, { value: Record<string, string>; expiresAt: number }>();
    private appSettingsRetentionHours = 0;

    /** Cancels all the loading operations that are currently in progress */
    public cancelLoading(): void {
        this.cancellationEpoch++;
        this.loadingSession.abort();
        this.loadingSession = new AbortController();
    }

    /**
     * The current loading session. A search index build captures this and
     * refuses to mark a partial index complete when the value changes.
     */
    public get loadingCancellation(): number {
        return this.cancellationEpoch;
    }

    /** Reports whether any load is in flight; used to drive the tree busy state */
    public onLoadingChange(listener: (isLoading: boolean) => void): { dispose: () => void } {
        this.loadingListeners.add(listener);
        return { dispose: () => this.loadingListeners.delete(listener) };
    }

    /**
     * Applies the content cache retention setting: "do not store" (0) empties the
     * cache and stops caching, a time span re-bounds the lifetime of the cached
     * app settings (they often contain secrets) right away
     */
    public applyAppSettingsRetention(hours: number): void {
        this.appSettingsRetentionHours = hours > 0 ? hours : 0;

        if (this.appSettingsRetentionHours === 0) {
            // the secrets the user has just asked to stop storing must not outlive the change
            this.appSettingsCache.clear();
            return;
        }

        this.removeExpiredAppSettings(Date.now());
    }

    private cachedAppSettings(key: string): Record<string, string> | undefined {
        const entry = this.appSettingsCache.get(key);
        if (!entry) {
            return undefined;
        }

        if (entry.expiresAt <= Date.now()) {
            this.appSettingsCache.delete(key);
            return undefined;
        }

        // refresh the recency position (the Map iterates oldest-first)
        this.appSettingsCache.delete(key);
        this.appSettingsCache.set(key, entry);
        return entry.value;
    }

    private storeAppSettings(key: string, value: Record<string, string>): void {
        if (this.appSettingsRetentionHours === 0) {
            return;
        }

        this.appSettingsCache.set(key, { value, expiresAt: Date.now() + this.appSettingsRetentionHours * 3_600_000 });

        while (this.appSettingsCache.size > APP_SETTINGS_CACHE_CAPACITY) {
            const oldest = this.appSettingsCache.keys().next().value;
            if (oldest === undefined) {
                break;
            }
            this.appSettingsCache.delete(oldest);
        }
    }

    private removeExpiredAppSettings(now: number): void {
        for (const [key, entry] of this.appSettingsCache) {
            if (entry.expiresAt <= now) {
                this.appSettingsCache.delete(key);
            }
        }
    }

    private async trackLoad<T>(action: () => Promise<T>): Promise<T> {
        this.loadingCount++;
        if (this.loadingCount === 1) {
            this.notifyLoading();
        }

        try {
            return await action();
        } finally {
            this.loadingCount--;
            if (this.loadingCount === 0) {
                this.notifyLoading();
            }
        }
    }

    private notifyLoading(): void {
        const isLoading = this.loadingCount > 0;
        for (const listener of this.loadingListeners) {
            listener(isLoading);
        }
    }

    public async getTenantsAsync(signal?: AbortSignal): Promise<TenantInfo[]> {
        const client = new SubscriptionClient(getCredential());
        const { signal: abortSignal, dispose } = this.combined(signal);

        try {
            return await this.trackLoad(async () => {
                const tenants: TenantInfo[] = [];
                for await (const tenant of client.tenants.list({ abortSignal })) {
                    if (tenant.tenantId) {
                        tenants.push({ tenantId: tenant.tenantId, displayName: tenant.displayName });
                    }
                }
                return tenants;
            });
        } finally {
            dispose();
        }
    }

    public async getSubscriptionsAsync(signal?: AbortSignal): Promise<SubscriptionInfo[]> {
        const client = new SubscriptionClient(getCredential());
        const { signal: abortSignal, dispose } = this.combined(signal);

        try {
            return await this.trackLoad(async () => {
                const subscriptions: SubscriptionInfo[] = [];
                for await (const subscription of client.subscriptions.list({ abortSignal })) {
                    if (subscription.subscriptionId) {
                        subscriptions.push({
                            subscriptionId: subscription.subscriptionId,
                            displayName: subscription.displayName ?? subscription.subscriptionId,
                            tenantId: subscription.tenantId ?? "",
                        });
                    }
                }
                return subscriptions;
            });
        } finally {
            dispose();
        }
    }

    public async getResourceGroupsAsync(subscription: SubscriptionInfo, signal?: AbortSignal): Promise<ResourceGroupInfo[]> {
        const client = this.resourceClient(subscription);
        const { signal: abortSignal, dispose } = this.combined(signal);

        try {
            return await this.trackLoad(async () => {
                const groups: ResourceGroupInfo[] = [];
                for await (const group of client.resourceGroups.list({ abortSignal })) {
                    if (group.name) {
                        groups.push({ name: group.name, id: group.id ?? "" });
                    }
                }
                return groups;
            });
        } finally {
            dispose();
        }
    }

    public async getLogicAppsAsync(subscription: SubscriptionInfo, resourceGroupName: string, signal?: AbortSignal): Promise<AppResourceInfo[]> {
        const client = this.resourceClient(subscription);
        const { signal: abortSignal, dispose } = this.combined(signal);

        try {
            return await this.trackLoad(async () => {
                // the list returns only the envelope; the properties (definition included) come per-resource
                const tasks: Array<() => Promise<AppResourceInfo>> = [];

                for await (const resource of this.listByType(client, resourceGroupName, "Microsoft.Logic/workflows", abortSignal)) {
                    const name = resource.name ?? "unknown";
                    tasks.push(() => this.getLogicAppAsync(subscription, resourceGroupName, resource, name, abortSignal));
                }

                return runLimited(tasks);
            });
        } finally {
            dispose();
        }
    }

    public async getWebAppsAsync(subscription: SubscriptionInfo, resourceGroupName: string, signal?: AbortSignal): Promise<Array<AppResourceInfo & { kind: WebAppKind }>> {
        const client = this.resourceClient(subscription);
        const { signal: abortSignal, dispose } = this.combined(signal);

        try {
            return await this.trackLoad(async () => {
                const tasks: Array<() => Promise<AppResourceInfo & { kind: WebAppKind }>> = [];

                for await (const resource of this.listByType(client, resourceGroupName, "Microsoft.Web/sites", abortSignal)) {
                    const name = resource.name ?? "unknown";
                    // the kind can contain several comma-separated values, e.g. "functionapp,linux"
                    const kind: WebAppKind = (resource.kind ?? "app").includes("functionapp") ? "function" : "web";

                    tasks.push(async () => {
                        const details = await this.loadWebAppDetails(subscription, resourceGroupName, name, abortSignal);

                        return {
                            kind,
                            name,
                            armId: resource.id ?? "",
                            tags: resource.tags ? { ...resource.tags } : null,
                            ...details,
                        } satisfies AppResourceInfo & { kind: WebAppKind };
                    });
                }

                return runLimited(tasks);
            });
        } finally {
            dispose();
        }
    }

    private async getLogicAppAsync(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        resource: GenericResource,
        name: string,
        abortSignal: AbortSignal,
    ): Promise<AppResourceInfo> {
        // a failure stays visible on the node; only a missing workflow is an empty tab
        const configuration = await this.capture(async () => {
            const workflow = await this.logicClient(subscription).workflows.get(resourceGroupName, name, { abortSignal });
            return JSON.stringify(stripEnvelope(workflow), null, 4);
        });

        return {
            name,
            armId: resource.id ?? "",
            data: configuration.value,
            configurationError: configuration.error,
            tags: resource.tags ? { ...resource.tags } : null,
            environmentVariables: null, // consumption Logic Apps have no app settings, like in the C# original
        };
    }

    /** Returns the site (properties) JSON, or an error when the request failed */
    private async getConfigurationJsonAsync(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        appName: string,
        abortSignal: AbortSignal,
    ): Promise<Loaded<string>> {
        return this.capture(async () => {
            const site = await this.websiteClient(subscription).webApps.get(resourceGroupName, appName, { abortSignal });
            return JSON.stringify(stripEnvelope(site), null, 4);
        });
    }

    /**
     * Reloads configuration and app settings for a web/function app or one slot.
     * A previous failure is not cached, so this is the details-pane Retry.
     */
    public async reloadWebAppDetails(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        appName: string,
        slotName?: string,
    ): Promise<Pick<AppResourceInfo, "data" | "configurationError" | "environmentVariables" | "environmentVariablesError">> {
        const { signal: abortSignal, dispose } = this.combined();
        try {
            return await this.trackLoad(() => slotName
                ? this.loadSlotDetails(subscription, resourceGroupName, appName, slotName, abortSignal)
                : this.loadWebAppDetails(subscription, resourceGroupName, appName, abortSignal));
        } finally {
            dispose();
        }
    }

    /** Reloads a Logic App workflow document. */
    public async reloadLogicAppConfiguration(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        appName: string,
    ): Promise<Pick<AppResourceInfo, "data" | "configurationError">> {
        const { signal: abortSignal, dispose } = this.combined();
        try {
            return await this.trackLoad(async () => {
                const configuration = await this.capture(async () => {
                    const workflow = await this.logicClient(subscription).workflows.get(resourceGroupName, appName, { abortSignal });
                    return JSON.stringify(stripEnvelope(workflow), null, 4);
                });
                return { data: configuration.value, configurationError: configuration.error };
            });
        } finally {
            dispose();
        }
    }

    private async loadWebAppDetails(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        appName: string,
        abortSignal: AbortSignal,
    ): Promise<Pick<AppResourceInfo, "data" | "configurationError" | "environmentVariables" | "environmentVariablesError">> {
        const [configuration, settings] = await Promise.all([
            this.getConfigurationJsonAsync(subscription, resourceGroupName, appName, abortSignal),
            this.getEnvironmentVariablesAsync(subscription, resourceGroupName, appName, abortSignal, `${subscription.subscriptionId}/${resourceGroupName}/${appName}`),
        ]);

        return {
            data: configuration.value,
            configurationError: configuration.error,
            environmentVariables: settings.value,
            environmentVariablesError: settings.error,
        };
    }

    /**
     * Returns the deployment slots of a web/function app with their configuration,
     * tags and app settings; port of GetSlotsAsync of the C# original.
     * The slots of an app are loaded lazily, when the app node is expanded.
     */
    public async getSlotsAsync(subscription: SubscriptionInfo, resourceGroupName: string, siteName: string, signal?: AbortSignal): Promise<AppResourceInfo[]> {
        const client = this.websiteClient(subscription);
        const { signal: abortSignal, dispose } = this.combined(signal);

        try {
            return await this.trackLoad(async () => {
                // the list gives the envelopes only; the details of the slots load through
                // the bounded pool, like the apps of a group, instead of two serial
                // requests per slot
                const envelopes: Array<{ name: string; armId: string; tags: Record<string, string> | null }> = [];

                for await (const slot of client.webApps.listSlots(resourceGroupName, siteName, { abortSignal })) {
                    // the slot resource name is composite ("sitename/slotname"), the display name is its last segment
                    envelopes.push({
                        name: slot.name?.split("/").pop() ?? slot.name ?? "unknown",
                        armId: slot.id ?? "",
                        tags: slot.tags ? { ...slot.tags } : null,
                    });
                }

                return await runLimited(envelopes.map((envelope) => async (): Promise<AppResourceInfo> => ({
                    name: envelope.name,
                    armId: envelope.armId,
                    tags: envelope.tags,
                    ...await this.loadSlotDetails(subscription, resourceGroupName, siteName, envelope.name, abortSignal, client),
                })));
            });
        } finally {
            dispose();
        }
    }

    private async loadSlotDetails(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        siteName: string,
        slotName: string,
        abortSignal: AbortSignal,
        client: WebSiteManagementClient = this.websiteClient(subscription),
    ): Promise<Pick<AppResourceInfo, "data" | "configurationError" | "environmentVariables" | "environmentVariablesError">> {
        const settings = await this.getSlotApplicationSettingsAsync(subscription, resourceGroupName, siteName, slotName, abortSignal);

        // the Configuration JSON falls back to the environment variables
        // when the slot configuration cannot be retrieved, and the error stays visible
        const configuration = await this.capture(async () => {
            const config = await client.webApps.getConfigurationSlot(resourceGroupName, siteName, slotName, { abortSignal });
            return JSON.stringify(stripEnvelope(config), null, 4);
        });

        return {
            data: configuration.value ?? (settings.value ? JSON.stringify(settings.value, null, 4) : null),
            configurationError: configuration.error,
            environmentVariables: settings.value,
            environmentVariablesError: settings.error,
        };
    }

    /** Returns the app settings of a deployment slot. A failure is not cached, so the next pass retries. */
    private async getSlotApplicationSettingsAsync(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        siteName: string,
        slotName: string,
        abortSignal: AbortSignal,
    ): Promise<Loaded<Record<string, string> | null>> {
        const cacheKey = `${subscription.subscriptionId}/${resourceGroupName}/${siteName}#${slotName}`;
        const cached = this.cachedAppSettings(cacheKey);
        if (cached) {
            return { value: cached };
        }

        const settings = await this.capture(async () => {
            const appSettings = await this.websiteClient(subscription).webApps.listApplicationSettingsSlot(resourceGroupName, siteName, slotName, { abortSignal });
            return appSettings.properties ? { ...appSettings.properties } : null;
        });

        if (settings.value) {
            this.storeAppSettings(cacheKey, settings.value);
        }

        return settings;
    }

    /**
     * Returns the environment variables (app settings) of a web/function app.
     * A failure is reported and not cached; a successful empty bag is `value: null` with no error.
     */
    private async getEnvironmentVariablesAsync(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        appName: string,
        abortSignal: AbortSignal,
        cacheKey?: string,
    ): Promise<Loaded<Record<string, string> | null>> {
        if (cacheKey) {
            const cached = this.cachedAppSettings(cacheKey);
            if (cached) {
                return { value: cached };
            }
        }

        const settings = await this.capture(async () => {
            const appSettings = await this.websiteClient(subscription).webApps.listApplicationSettings(resourceGroupName, appName, { abortSignal });
            return appSettings.properties ? { ...appSettings.properties } : null;
        });

        if (settings.value && cacheKey) {
            this.storeAppSettings(cacheKey, settings.value);
        }

        return settings;
    }

    /**
     * Runs the action. Cancellation still propagates. Any other failure becomes
     * a loaded error, so a 403 is not stored as an empty settings bag.
     */
    private async capture<T>(action: () => Promise<T>): Promise<Loaded<T>> {
        try {
            return { value: await action() };
        } catch (error) {
            if (error instanceof Error && error.name === "AbortError") {
                throw error;
            }

            return { value: null, error: describeLoadFailure(error) };
        }
    }

    private listByType(client: ResourceManagementClient, resourceGroupName: string, resourceType: string, abortSignal: AbortSignal) {
        return client.resources.listByResourceGroup(resourceGroupName, {
            filter: `resourceType eq '${resourceType}'`,
            abortSignal,
        });
    }

    private resourceClient(subscription: SubscriptionInfo): ResourceManagementClient {
        let client = this.resourceClients.get(subscription.subscriptionId);
        if (!client) {
            client = new ResourceManagementClient(getCredential(subscription.tenantId || undefined), subscription.subscriptionId);
            this.resourceClients.set(subscription.subscriptionId, client);
        }
        return client;
    }

    private websiteClient(subscription: SubscriptionInfo): WebSiteManagementClient {
        let client = this.websiteClients.get(subscription.subscriptionId);
        if (!client) {
            client = new WebSiteManagementClient(getCredential(subscription.tenantId || undefined), subscription.subscriptionId);
            this.websiteClients.set(subscription.subscriptionId, client);
        }
        return client;
    }

    private logicClient(subscription: SubscriptionInfo): LogicManagementClient {
        let client = this.logicClients.get(subscription.subscriptionId);
        if (!client) {
            client = new LogicManagementClient(getCredential(subscription.tenantId || undefined), subscription.subscriptionId);
            this.logicClients.set(subscription.subscriptionId, client);
        }
        return client;
    }

    /**
     * Combines the session-wide signal with a per-call one, like CombineTokens
     * of the C# original. The combination installs abort listeners on the
     * source signals - dispose removes them, so the long-lived session signal
     * does not accumulate listeners across calls (fixes #33).
     */
    private combined(signal?: AbortSignal): CombinedSignal {
        const live = [this.loadingSession.signal, signal].filter((source): source is AbortSignal => !!source);

        if (live.length === 1 || live[0] === live[1]) {
            return { signal: live[0], dispose: () => undefined };
        }

        const controller = new AbortController();
        const abort = () => controller.abort();

        for (const source of live) {
            if (source.aborted) {
                controller.abort();
                break;
            }
            source.addEventListener("abort", abort, { once: true });
        }

        return {
            signal: controller.signal,
            dispose: () => {
                for (const source of live) {
                    source.removeEventListener("abort", abort);
                }
            },
        };
    }
}
