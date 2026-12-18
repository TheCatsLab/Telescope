import { FilterBy, hasFlag, type FilterByValue } from "../filtering/filterBy";
import { NodeFilter } from "../filtering/nodeFilter";
import { NodeFilterMatcher } from "../filtering/nodeFilterMatcher";
import type { FilterMatch } from "../filtering/nodeFilterResult";

/**
 * Header, configuration document, and per-tab counts for one selected resource.
 * The counts come from the same matcher as the tree badge, and a tab is highlighted
 * only when its scope is on, so the badge and the yellow marks describe one payload.
 */
export interface DetailSurface {
    header: string;
    configurationJson: string | null;
    configurationCount: number;
    tagsCount: number;
    environmentCount: number;
    highlightConfiguration: boolean;
    highlightTagKeys: boolean;
    highlightTagValues: boolean;
    highlightEnvironmentKeys: boolean;
    highlightEnvironmentValues: boolean;
}

export interface DetailSnapshot {
    label: string;
    data?: string | null;
    tags?: Readonly<Record<string, string>> | null;
    environmentVariables?: Readonly<Record<string, string>> | null;
}

function countFor(matches: readonly FilterMatch[], flag: FilterByValue): number {
    return matches.filter((match) => match.by === flag).reduce((sum, match) => sum + match.count, 0);
}

export function detailSurface(node: DetailSnapshot, filter: NodeFilter | null | undefined): DetailSurface {
    const options = filter?.filterByOptions ?? 0;
    const counts = NodeFilterMatcher.matchesCount(
        node.label,
        node.data,
        node.tags,
        node.environmentVariables,
        filter ?? null,
    );
    const searching = !!filter?.searchText && !filter.patternTimedOut;

    return {
        header: node.label,
        configurationJson: node.data ?? null,
        configurationCount: countFor(counts.matches, FilterBy.ResourceData),
        tagsCount: countFor(counts.matches, FilterBy.ResourceTagKeys) + countFor(counts.matches, FilterBy.ResourceTagValues),
        environmentCount:
            countFor(counts.matches, FilterBy.ResourceEnvironmentVariableKeys)
            + countFor(counts.matches, FilterBy.ResourceEnvironmentVariableValues),
        highlightConfiguration: searching && hasFlag(options, FilterBy.ResourceData),
        highlightTagKeys: searching && hasFlag(options, FilterBy.ResourceTagKeys),
        highlightTagValues: searching && hasFlag(options, FilterBy.ResourceTagValues),
        highlightEnvironmentKeys: searching && hasFlag(options, FilterBy.ResourceEnvironmentVariableKeys),
        highlightEnvironmentValues: searching && hasFlag(options, FilterBy.ResourceEnvironmentVariableValues),
    };
}
