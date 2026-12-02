import { afterAll, describe, expect, it } from "vitest";

import { FilterBy } from "../src/filtering/filterBy";
import { NodeFilter } from "../src/filtering/nodeFilter";
import { NodeFilterMatcher } from "../src/filtering/nodeFilterMatcher";
import { disposeRegexWorker, MATCH_TIMEOUT_MS, regexMatchInvocations, resetRegexMatchInvocations } from "../src/filtering/safeRegex";

afterAll(() => {
    disposeRegexWorker();
});

describe("user regex runs off the extension host with a timeout", () => {
    it("counts a normal pattern once per filter application, not once per field", () => {
        resetRegexMatchInvocations();
        const filter = new NodeFilter({
            searchText: "invoice|billing",
            filterByOptions: FilterBy.ResourceName | FilterBy.ResourceData | FilterBy.ResourceTagKeys,
            ignoreCase: true,
            isRegex: true,
        });

        const result = NodeFilterMatcher.matchesCount(
            "invoice-processor",
            "{\"name\":\"billing\"}",
            { invoice: "yes" },
            null,
            filter,
        );

        expect(regexMatchInvocations()).toBe(1);
        expect(filter.patternTimedOut).toBe(false);
        expect(result.matches.map((match) => match.by).sort()).toEqual(
            [FilterBy.ResourceName, FilterBy.ResourceData, FilterBy.ResourceTagKeys].sort(),
        );
    });

    it("a catastrophic pattern times out instead of blocking, and the next node does not wait again", () => {
        const filter = new NodeFilter({
            searchText: "(a+)+$",
            filterByOptions: FilterBy.ResourceName | FilterBy.ResourceData,
            ignoreCase: false,
            isRegex: true,
        });
        // long enough that the backtracking regex cannot finish inside the budget
        const catastrophic = `${"a".repeat(28)}!`;

        const started = Date.now();
        const first = NodeFilterMatcher.matchesCount("app", catastrophic, null, null, filter);
        const elapsed = Date.now() - started;

        expect(filter.patternTimedOut).toBe(true);
        expect(first.success).toBe(false);
        // the host wait is the worker budget plus a little scheduling slack, never an unbounded hang
        expect(elapsed).toBeLessThan(MATCH_TIMEOUT_MS + 2000);

        resetRegexMatchInvocations();
        const againStarted = Date.now();
        const second = NodeFilterMatcher.matchesCount(catastrophic, catastrophic, null, null, filter);
        const againElapsed = Date.now() - againStarted;

        expect(second.success).toBe(false);
        expect(regexMatchInvocations()).toBe(0);
        expect(againElapsed).toBeLessThan(100);
    });
});
