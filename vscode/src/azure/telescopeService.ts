import { ResourceManagementClient, type GenericResource } from "@azure/arm-resources";
import { SubscriptionClient } from "@azure/arm-resources-subscriptions";
import { WebSiteManagementClient } from "@azure/arm-appservice";
import { LogicManagementClient } from "@azure/arm-logic";
import { getCredential } from "./auth";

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
    /** App settings, or null when they cannot be retrieved */
    environmentVariables: Record<string, string> | null;
}

export type WebAppKind = "function" | "web";

/** How many per-resource detail requests run in parallel; keeps ARM from throttling with 429s */
const DETAIL_CONCURRENCY = 12;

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

    private loadingCount = 0;
    private readonly loadingListeners = new Set<(isLoading: boolean) => void>();

    private readonly resourceClients = new Map<string, ResourceManagementClient>();
    private readonly websiteClients = new Map<string, WebSiteManagementClient>();
    private readonly logicClients = new Map<string, LogicManagementClient>();

    /** Cancels all the loading operations that are currently in progress */
    public cancelLoading(): void {
        this.loadingSession.abort();
        this.loadingSession = new AbortController();
    }

    /** Reports whether any load is in flight; used to drive the tree busy state */
    public onLoadingChange(listener: (isLoading: boolean) => void): { dispose: () => void } {
        this.loadingListeners.add(listener);
        return { dispose: () => this.loadingListeners.delete(listener) };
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
                        const [data, environmentVariables] = await Promise.all([
                            this.getConfigurationJsonAsync(subscription, resourceGroupName, name, abortSignal),
                            this.getEnvironmentVariablesAsync(subscription, resourceGroupName, name, abortSignal),
                        ]);

                        return {
                            kind,
                            name,
                            armId: resource.id ?? "",
                            data,
                            tags: resource.tags ? { ...resource.tags } : null,
                            environmentVariables,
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
        // the configuration is not critical for the app representation; the JSON tab just stays empty
        const data = await this.safely(async () => {
            const workflow = await this.logicClient(subscription).workflows.get(resourceGroupName, name, { abortSignal });
            return JSON.stringify(stripEnvelope(workflow), null, 4);
        });

        return {
            name,
            armId: resource.id ?? "",
            data,
            tags: resource.tags ? { ...resource.tags } : null,
            environmentVariables: null, // consumption Logic Apps have no app settings, like in the C# original
        };
    }

    /** Returns the site (properties) JSON, or null if it cannot be retrieved */
    private async getConfigurationJsonAsync(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        appName: string,
        abortSignal: AbortSignal,
    ): Promise<string | null> {
        return this.safely(async () => {
            const site = await this.websiteClient(subscription).webApps.get(resourceGroupName, appName, { abortSignal });
            return JSON.stringify(stripEnvelope(site), null, 4);
        });
    }

    /**
     * Returns the environment variables (app settings) of a web/function app,
     * or null if they cannot be retrieved
     */
    private async getEnvironmentVariablesAsync(
        subscription: SubscriptionInfo,
        resourceGroupName: string,
        appName: string,
        abortSignal: AbortSignal,
    ): Promise<Record<string, string> | null> {
        return this.safely(async () => {
            const appSettings = await this.websiteClient(subscription).webApps.listApplicationSettings(resourceGroupName, appName, { abortSignal });
            return appSettings.properties ? { ...appSettings.properties } : null;
        });
    }

    /** Runs the action, converting any failure into null; a user cancellation still propagates */
    private async safely<T>(action: () => Promise<T>): Promise<T | null> {
        try {
            return await action();
        } catch (error) {
            if (error instanceof Error && error.name === "AbortError") {
                throw error;
            }

            // the optional resource parts are skipped in case of any issue, like the C# original does
            return null;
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
