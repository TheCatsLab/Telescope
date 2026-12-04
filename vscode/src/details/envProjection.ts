import { FilterBy, hasFlag } from "../filtering/filterBy";
import { countLiteralOccurrences } from "../filtering/nodeFilterMatcher";
import type { NodeFilter } from "../filtering/nodeFilter";
import { countRegexMatches } from "../filtering/safeRegex";

/** An environment variable as the details page is allowed to see before "Show values". */
export interface EnvVarRow {
    key: string;
    /** How many times the active filter matches the hidden value. The value itself stays in the extension. */
    valueMatches: number;
}

/**
 * Splits app settings into the rows the webview may render while values are
 * hidden, and the values the extension sends only after Show values / Copy.
 */
export function projectEnvironmentVariables(
    environmentVariables: Readonly<Record<string, string>> | null | undefined,
    filter: NodeFilter | null | undefined,
): { rows: EnvVarRow[] | null; values: string[] | null } {
    if (!environmentVariables) {
        return { rows: null, values: null };
    }

    const keys = Object.keys(environmentVariables);
    const values = keys.map((key) => environmentVariables[key] ?? "");

    const counts = valueMatchCounts(values, filter);
    return {
        rows: keys.map((key, index) => ({ key, valueMatches: counts[index] ?? 0 })),
        values,
    };
}

function valueMatchCounts(values: string[], filter: NodeFilter | null | undefined): number[] {
    if (values.length === 0
        || !filter
        || !filter.searchText
        || filter.patternTimedOut
        || !hasFlag(filter.filterByOptions, FilterBy.ResourceEnvironmentVariableValues)) {
        return values.map(() => 0);
    }

    if (!filter.isRegex) {
        return values.map((value) => countLiteralOccurrences(value, filter.searchText ?? "", filter.ignoreCase));
    }

    const counted = countRegexMatches(filter.effectiveSearchText ?? "", filter.ignoreCase ? "gi" : "g", values);
    if (counted === "timeout") {
        filter.markPatternTimedOut();
        return values.map(() => 0);
    }

    return counted;
}
