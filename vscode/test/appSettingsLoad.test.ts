import { beforeEach, describe, expect, it, vi } from "vitest";

const azure = vi.hoisted(() => ({
    get: vi.fn(),
    listSlots: vi.fn(),
    listApplicationSettings: vi.fn(),
    listApplicationSettingsSlot: vi.fn(),
    getConfigurationSlot: vi.fn(),
}));

vi.mock("@azure/arm-appservice", () => ({
    WebSiteManagementClient: class {
        webApps = {
            get: azure.get,
            listSlots: azure.listSlots,
            listApplicationSettings: azure.listApplicationSettings,
            listApplicationSettingsSlot: azure.listApplicationSettingsSlot,
            getConfigurationSlot: azure.getConfigurationSlot,
        };
    },
}));

vi.mock("../src/azure/auth", () => ({
    getCredential: () => ({}),
}));

import { TelescopeService, type SubscriptionInfo } from "../src/azure/telescopeService";

const subscription: SubscriptionInfo = {
    subscriptionId: "sub",
    displayName: "Sub",
    tenantId: "tenant",
};

function denied(): Error {
    return Object.assign(new Error("The client does not have authorization"), { statusCode: 403 });
}

function aborted(): Error {
    const error = new Error("The operation was aborted");
    error.name = "AbortError";
    return error;
}

describe("app settings and slot configuration loads", () => {
    const service = new TelescopeService();

    beforeEach(() => {
        azure.get.mockReset();
        azure.listSlots.mockReset();
        azure.listApplicationSettings.mockReset();
        azure.listApplicationSettingsSlot.mockReset();
        azure.getConfigurationSlot.mockReset();
        azure.get.mockResolvedValue({ name: "app", properties: { state: "Running" } });
    });

    it("surfaces a 403 on app settings instead of an empty bag", async () => {
        azure.listApplicationSettings.mockRejectedValue(denied());

        const loaded = await service.reloadWebAppDetails(subscription, "rg", "app");

        expect(loaded.environmentVariables).toBeNull();
        expect(loaded.environmentVariablesError).toBe("Access denied (403)");
        expect(loaded.data).toContain("Running");
        expect(loaded.configurationError).toBeUndefined();
    });

    it("keeps a missing settings bag distinct from a failure", async () => {
        azure.listApplicationSettings.mockResolvedValue({ properties: undefined });

        const loaded = await service.reloadWebAppDetails(subscription, "rg", "app");

        expect(loaded.environmentVariables).toBeNull();
        expect(loaded.environmentVariablesError).toBeUndefined();
    });

    it("keeps an empty settings dictionary distinct from a failure", async () => {
        azure.listApplicationSettings.mockResolvedValue({ properties: {} });

        const loaded = await service.reloadWebAppDetails(subscription, "rg", "app");

        expect(loaded.environmentVariables).toEqual({});
        expect(loaded.environmentVariablesError).toBeUndefined();
    });

    it("lets cancellation of an app-settings load propagate", async () => {
        azure.listApplicationSettings.mockRejectedValue(aborted());

        await expect(service.reloadWebAppDetails(subscription, "rg", "app")).rejects.toMatchObject({ name: "AbortError" });
    });

    it("surfaces a 403 on slot configuration and still keeps the loaded settings", async () => {
        azure.listApplicationSettingsSlot.mockResolvedValue({ properties: { WEBSITE_NODE_DEFAULT_VERSION: "18" } });
        azure.getConfigurationSlot.mockRejectedValue(denied());

        const loaded = await service.reloadWebAppDetails(subscription, "rg", "app", "staging");

        expect(loaded.configurationError).toBe("Access denied (403)");
        expect(loaded.environmentVariables).toEqual({ WEBSITE_NODE_DEFAULT_VERSION: "18" });
        expect(loaded.environmentVariablesError).toBeUndefined();
    });

    it("lets cancellation of a slot-configuration load propagate", async () => {
        azure.listApplicationSettingsSlot.mockResolvedValue({ properties: {} });
        azure.getConfigurationSlot.mockRejectedValue(aborted());

        await expect(service.reloadWebAppDetails(subscription, "rg", "app", "staging")).rejects.toMatchObject({
            name: "AbortError",
        });
    });

    it("loads the details of the slots in parallel and keeps the list order", async () => {
        const started: string[] = [];
        const releases: Array<() => void> = [];

        azure.listSlots.mockReturnValue({
            async *[Symbol.asyncIterator]() {
                yield { name: "app/staging", id: "/slots/staging", tags: { env: "staging" } };
                yield { name: "app/production", id: "/slots/production", tags: undefined };
            },
        } as never);
        azure.listApplicationSettingsSlot.mockImplementation((_resourceGroup: string, _site: string, slotName: string) => {
            started.push(slotName);

            return new Promise((resolve) => {
                releases.push(() => resolve({ properties: { SLOT: slotName } }));
            });
        });
        azure.getConfigurationSlot.mockResolvedValue({ name: "config", properties: { linuxFxVersion: "DOTNET" } });

        const loading = service.getSlotsAsync(subscription, "rg", "app");

        // both slot loads are in flight before any of them answered: the second one did
        // not wait for the settings of the first
        await vi.waitFor(() => expect(started).toEqual(["staging", "production"]));
        for (const release of releases) {
            release();
        }

        const slots = await loading;

        expect(slots.map((slot) => slot.name)).toEqual(["staging", "production"]);
        expect(slots[0].armId).toBe("/slots/staging");
        expect(slots[0].tags).toEqual({ env: "staging" });
        expect(slots[0].environmentVariables).toEqual({ SLOT: "staging" });
        expect(slots[1].tags).toBeNull();
        expect(slots[1].configurationError).toBeUndefined();
    });
});
