import { Worker } from "worker_threads";

/**
 * Cap for one user-regex application, the same one-second budget as
 * TelescopeConstants.Filter.MatchTimeout on the C# side. The match itself
 * runs in a worker isolate: a catastrophic pattern can be killed with
 * worker.terminate(), which a regex running on the extension host cannot.
 */
export const MATCH_TIMEOUT_MS = 1000;

/** Shown when a user pattern exceeds {@link MATCH_TIMEOUT_MS}. Port of PatternTooComplexHint. */
export const PATTERN_TOO_COMPLEX = "The pattern is too complex";

/**
 * Worker source. Kept as a string so the esbuild bundle does not need a
 * second file: `new Worker(code, { eval: true })` starts an isolate that
 * shares nothing with the extension host except the SharedArrayBuffer used
 * to publish the counts. The pattern is compiled once per distinct
 * pattern+flags and reused for every text in the message.
 */
const WORKER_SOURCE = `
"use strict";
const { parentPort } = require("worker_threads");
const cache = new Map();
parentPort.on("message", (msg) => {
    const view = new Int32Array(msg.sab);
    try {
        const key = msg.flags + "\\0" + msg.pattern;
        let regex = cache.get(key);
        if (!regex) {
            regex = new RegExp(msg.pattern, msg.flags);
            cache.set(key, regex);
            if (cache.size > 32) {
                const oldest = cache.keys().next().value;
                if (oldest !== undefined) {
                    cache.delete(oldest);
                }
            }
        }
        const texts = msg.texts;
        for (let index = 0; index < texts.length; index++) {
            const text = texts[index];
            const matches = text ? text.match(regex) : null;
            Atomics.store(view, index + 1, matches ? matches.length : 0);
        }
        Atomics.store(view, 0, 1);
    } catch (error) {
        Atomics.store(view, 0, 2);
    }
    Atomics.notify(view, 0, 1);
});
`;

export type RegexCountResult = number[] | "timeout";

let worker: Worker | undefined;
let invocations = 0;
let workerUnavailable = false;

/** How many times the worker has been asked to match. Tests use this to prove one compile per call. */
export function regexMatchInvocations(): number {
    return invocations;
}

export function resetRegexMatchInvocations(): void {
    invocations = 0;
}

/** Stops the worker. Called from deactivate and from tests so the process can exit. */
export function disposeRegexWorker(): void {
    const current = worker;
    worker = undefined;
    if (current) {
        void current.terminate();
    }
}

function spawnWorker(): Worker | undefined {
    try {
        const created = new Worker(WORKER_SOURCE, { eval: true });
        // the extension host (and vitest) must be able to exit while the worker is idle
        created.unref();
        created.on("error", (error) => {
            console.error("[Telescope] regex worker failed", error);
        });
        return created;
    } catch (error) {
        workerUnavailable = true;
        console.error("[Telescope] regex worker could not be started; user regex will time out instead of running on the extension host", error);
        return undefined;
    }
}

function replaceWorker(): void {
    disposeRegexWorker();
}

/**
 * Counts global matches of {@link pattern} in each text.
 * The extension host waits at most {@link MATCH_TIMEOUT_MS} and then kills
 * the worker, so a ReDoS pattern cannot block the host longer than that.
 * Returns "timeout" when the budget is exceeded or the worker is unavailable;
 * callers then report the pattern as too complex and do not match on the host.
 */
export function countRegexMatches(pattern: string, flags: string, texts: readonly string[]): RegexCountResult {
    invocations++;

    if (texts.length === 0) {
        return [];
    }

    if (workerUnavailable) {
        return "timeout";
    }

    const current = worker ?? spawnWorker();
    if (!current) {
        return "timeout";
    }
    worker = current;

    const sab = new SharedArrayBuffer(Int32Array.BYTES_PER_ELEMENT * (1 + texts.length));
    const view = new Int32Array(sab);
    current.postMessage({ pattern, flags, texts, sab });

    Atomics.wait(view, 0, 0, MATCH_TIMEOUT_MS);
    const status = Atomics.load(view, 0);

    if (status === 1) {
        return texts.map((_, index) => Atomics.load(view, index + 1));
    }

    if (status !== 2) {
        // still running (or the worker died without publishing): kill the isolate
        // so the runaway match cannot keep using a core, and start fresh next time
        replaceWorker();
    }

    return "timeout";
}
