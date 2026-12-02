import { FilterBy, type FilterByValue, hasFlag } from "./filterBy";
import { NodeFilter } from "./nodeFilter";
import { NodeFilterResult } from "./nodeFilterResult";
import { countRegexMatches } from "./safeRegex";

/**
 * Calculates how many times a NodeFilter matches a resource data snapshot.
 * Kept free of any UI or VS Code dependencies so the logic can be unit tested.
 * Port of src/Core/Models/NodeFilterMatcher.cs.
 */
export const NodeFilterMatcher = {
    /**
     * Applies {@link filter} to the resource data and calculates how many matches there are
     *
     * @param id resource name
     * @param data resource data (json) - can be null
     * @param tags resource tags - can be null
     * @param environmentVariables resource environment variables (app settings) - can be null
     * @param filter node filter to apply
     */
    matchesCount(
        id: string | null | undefined,
        data: string | null | undefined,
        tags: Readonly<Record<string, string>> | null | undefined,
        environmentVariables: Readonly<Record<string, string>> | null | undefined,
        filter: NodeFilter | null | undefined,
    ): NodeFilterResult {
        const result = new NodeFilterResult();

        if (!filter) {
            return result;
        }

        if (filter.searchText === null || filter.searchText === undefined || filter.searchText === "") {
            return result;
        }

        if (id === null || id === undefined) {
            return result;
        }

        const pattern = filter.effectiveSearchText ?? "";

        // every selected field is counted by one pass. A regex pattern is compiled
        // once for that pass (inside the worker), not once per field.
        const fields: Array<{ by: FilterByValue; text: string }> = [];

        if (hasFlag(filter.filterByOptions, FilterBy.ResourceName)) {
            fields.push({ by: FilterBy.ResourceName, text: id });
        }

        if (hasFlag(filter.filterByOptions, FilterBy.ResourceData)) {
            fields.push({ by: FilterBy.ResourceData, text: data ?? "" });
        }

        // the newline separator prevents a match spanning two adjacent entries
        if (hasFlag(filter.filterByOptions, FilterBy.ResourceTagKeys) && tags) {
            fields.push({ by: FilterBy.ResourceTagKeys, text: Object.keys(tags).join("\n") });
        }

        if (hasFlag(filter.filterByOptions, FilterBy.ResourceTagValues) && tags) {
            fields.push({ by: FilterBy.ResourceTagValues, text: Object.values(tags).join("\n") });
        }

        if (hasFlag(filter.filterByOptions, FilterBy.ResourceEnvironmentVariableKeys) && environmentVariables) {
            fields.push({ by: FilterBy.ResourceEnvironmentVariableKeys, text: Object.keys(environmentVariables).join("\n") });
        }

        if (hasFlag(filter.filterByOptions, FilterBy.ResourceEnvironmentVariableValues) && environmentVariables) {
            fields.push({ by: FilterBy.ResourceEnvironmentVariableValues, text: Object.values(environmentVariables).join("\n") });
        }

        const counts = filter.isRegex
            ? this.countRegexFields(filter, pattern, fields)
            : fields.map((field) => countLiteralOccurrences(field.text, filter.searchText ?? "", filter.ignoreCase));

        fields.forEach((field, index) => {
            const findings = counts[index] ?? 0;
            if (findings > 0) {
                result.matches.push({ by: field.by, count: findings });
            }
        });

        return result;
    },

    /**
     * Counts every selected field with one worker call. A timeout yields no matches
     * and is remembered on the filter, so the rest of the pass does not block again.
     * The regex never runs on the extension host.
     */
    countRegexFields(filter: NodeFilter, pattern: string, fields: ReadonlyArray<{ text: string }>): number[] {
        if (fields.length === 0 || filter.patternTimedOut) {
            return fields.map(() => 0);
        }

        const flags = filter.ignoreCase ? "gi" : "g";
        const counted = countRegexMatches(pattern, flags, fields.map((field) => field.text));

        if (counted === "timeout") {
            filter.markPatternTimedOut();
            return fields.map(() => 0);
        }

        return counted;
    },
};

/**
 * Counts non-overlapping occurrences of the raw text. A literal search uses this
 * instead of a regex, so the big configuration strings are not scanned by the
 * regexp engine on every keystroke. Same result as the escaped pattern.
 */
export function countLiteralOccurrences(text: string, needle: string, ignoreCase: boolean): number {
    if (!text || !needle) {
        return 0;
    }

    const haystack = ignoreCase ? text.toLowerCase() : text;
    const probe = ignoreCase ? needle.toLowerCase() : needle;

    let count = 0;
    let position = haystack.indexOf(probe);
    while (position !== -1) {
        count++;
        position = haystack.indexOf(probe, position + probe.length);
    }
    return count;
}
