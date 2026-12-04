/**
 * A failed optional load (app settings, slot config, workflow JSON).
 * `value === null` with no error is a genuine empty payload.
 */
export interface Loaded<T> {
    value: T | null;
    error?: string;
}

/**
 * A short description of an ARM failure. Status codes are preferred over the
 * raw message so a 403 is visible and a response body cannot leak into the UI.
 */
export function describeLoadFailure(error: unknown): string {
    const status = statusCodeOf(error);
    if (status === 401) {
        return "Not authenticated (401)";
    }
    if (status === 403) {
        return "Access denied (403)";
    }
    if (status === 429) {
        return "Azure throttled the request (429)";
    }
    if (typeof status === "number") {
        return `Request failed (${status})`;
    }

    if (error instanceof Error && error.message) {
        return error.message.slice(0, 300);
    }

    return "The request failed";
}

function statusCodeOf(error: unknown): number | undefined {
    if (!error || typeof error !== "object") {
        return undefined;
    }

    const record = error as { statusCode?: unknown; status?: unknown; response?: { status?: unknown } };
    for (const candidate of [record.statusCode, record.status, record.response?.status]) {
        if (typeof candidate === "number") {
            return candidate;
        }
    }

    return undefined;
}
