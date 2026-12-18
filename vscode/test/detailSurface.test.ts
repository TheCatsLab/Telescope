import { describe, expect, it } from "vitest";

import { detailSurface } from "../src/details/detailSurface";
import { FilterBy } from "../src/filtering/filterBy";
import { NodeFilter } from "../src/filtering/nodeFilter";
import { NodeFilterMatcher } from "../src/filtering/nodeFilterMatcher";

const query = "azurewebsite";
const serviceTicket = "serviceticket-scheduled-to-readyforautodispatch-test-eu";
const unitFileLoad = "unitfileload-qualtydistrbn-test-eu-st-la";

/** Workflow properties whose hosts are logic.azure.com, never azurewebsites.net. */
const logicAppDefinition = JSON.stringify({
    name: serviceTicket,
    provisioningState: "Succeeded",
    state: "Enabled",
    accessEndpoint: "https://prod-44.westeurope.logic.azure.com/workflows/4f6d878397d5900d3de3b629001d",
    definition: {
        $schema: "https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#",
        contentVersion: "1.0.0.0",
        actions: {
            Notify: {
                type: "Http",
                inputs: { uri: "https://prod-44.westeurope.logic.azure.com/workflows/notify" },
            },
        },
    },
});

const siteProperties = JSON.stringify({
    name: unitFileLoad,
    state: "Running",
    hostNames: [`${unitFileLoad}.eastus-01.azurewebsites.net`],
    enabledHostNames: [
        `${unitFileLoad}.eastus-01.azurewebsites.net`,
        `${unitFileLoad}.scm.eastus-01.azurewebsites.net`,
    ],
});

const siteEnvironment = {
    WEBSITE_HOSTNAME: "unitfileload.eastus-01.azurewebsites.net",
    SCM_HOSTNAME: "unitfileload.scm.eastus-01.azurewebsites.net",
    FUNCTIONS_WORKER_RUNTIME: "dotnet",
};

function filter(scopes: number): NodeFilter {
    return new NodeFilter({
        searchText: query,
        filterByOptions: scopes,
        ignoreCase: true,
        isRegex: false,
    });
}

describe("detail surface counts and selection", () => {
    it("counts zero matches in a logic app definition that does not contain the query", () => {
        expect(logicAppDefinition).toContain("logic.azure.com");
        expect(logicAppDefinition).toContain("schema.management.azure.com");
        expect(logicAppDefinition).not.toContain(query);

        const result = NodeFilterMatcher.matchesCount(serviceTicket, logicAppDefinition, null, null, filter(FilterBy.ResourceData));
        const data = result.matches.find((match) => match.by === FilterBy.ResourceData);

        expect(data).toBeUndefined();
    });

    it.each([1, 4, 12])("counts each inserted occurrence once (%i)", (occurrences) => {
        const markers = Object.fromEntries(
            Array.from({ length: occurrences }, (_, index) => [`marker${index}`, query]),
        );
        const json = logicAppDefinition.replace(
            '"contentVersion":"1.0.0.0"',
            `"contentVersion":"1.0.0.0","markers":${JSON.stringify(markers)}`,
        );

        const result = NodeFilterMatcher.matchesCount(serviceTicket, json, null, null, filter(FilterBy.ResourceData));
        const data = result.matches.find((match) => match.by === FilterBy.ResourceData);

        expect(data?.count).toBe(occurrences);
        expect(data?.count).not.toBe(json.length);
        expect(data?.count).not.toBe(occurrences * query.length);
    });

    it("counts each azurewebsites.net host once and leaves app settings out of a data search", () => {
        const surface = detailSurface(
            { label: unitFileLoad, data: siteProperties, environmentVariables: siteEnvironment },
            filter(FilterBy.ResourceData),
        );

        expect(surface.configurationCount).toBe(3);
        expect(surface.configurationCount).not.toBe(3 * query.length);
        expect(surface.highlightConfiguration).toBe(true);
        expect(surface.environmentCount).toBe(0);
        expect(surface.highlightEnvironmentValues).toBe(false);
        expect(surface.header).toBe(unitFileLoad);
        expect(surface.configurationJson).toBe(siteProperties);
    });

    it("keeps configuration highlights off when only environment variables are in scope", () => {
        const surface = detailSurface(
            { label: unitFileLoad, data: siteProperties, environmentVariables: siteEnvironment },
            filter(FilterBy.ResourceEnvironmentVariableKeys | FilterBy.ResourceEnvironmentVariableValues),
        );

        expect(surface.configurationJson).toContain("azurewebsites.net");
        expect(surface.configurationCount).toBe(0);
        expect(surface.highlightConfiguration).toBe(false);
        expect(surface.environmentCount).toBe(2);
        expect(surface.highlightEnvironmentValues).toBe(true);
        expect(surface.tagsCount).toBe(0);
    });

    it("replaces the header, the configuration document, and the counts together", () => {
        const previous = detailSurface(
            { label: serviceTicket, data: logicAppDefinition },
            filter(FilterBy.ResourceData),
        );
        const selected = detailSurface(
            { label: unitFileLoad, data: siteProperties, environmentVariables: siteEnvironment },
            filter(FilterBy.ResourceEnvironmentVariableKeys | FilterBy.ResourceEnvironmentVariableValues),
        );

        expect(previous.header).toBe(serviceTicket);
        expect(previous.configurationJson).toContain(serviceTicket);
        expect(previous.configurationCount).toBe(0);

        expect(selected.header).toBe(unitFileLoad);
        expect(selected.header).not.toBe(previous.header);
        expect(selected.configurationJson).toBe(siteProperties);
        expect(selected.configurationJson).not.toContain(serviceTicket);
        expect(selected.configurationCount).toBe(0);
        expect(selected.highlightConfiguration).toBe(false);
        expect(selected.environmentCount).toBe(2);
        expect(selected.highlightEnvironmentValues).toBe(true);
    });
});
