import { afterEach, describe, expect, it, vi } from "vitest";

const vscodeState = vi.hoisted(() => ({
    createQuickPick: (): unknown => {
        throw new Error("createQuickPick was not set");
    },
    update: vi.fn(() => Promise.resolve()),
    warn: vi.fn(),
    get: (_key: string, fallback?: unknown) => fallback,
}));

vi.mock("vscode", () => ({
    window: {
        createQuickPick: () => vscodeState.createQuickPick(),
        showWarningMessage: (message: string) => vscodeState.warn(message),
        showInformationMessage: () => undefined,
        showQuickPick: async () => undefined,
        createWebviewPanel: () => { throw new Error("not used"); },
    },
    workspace: {
        getConfiguration: () => ({
            get: vscodeState.get,
            update: vscodeState.update,
        }),
    },
    ConfigurationTarget: { Global: 1 },
    ThemeIcon: class {
        public constructor(public id: string) {}
    },
    Uri: { joinPath: (...parts: unknown[]) => ({ fsPath: parts.map(String).join("/") }) },
    ViewColumn: { Beside: 1 },
    env: { clipboard: { writeText: async () => undefined }, openExternal: () => undefined },
    TreeItem: class {},
    TreeItemCollapsibleState: { None: 0, Collapsed: 1, Expanded: 2 },
    EventEmitter: class {
        public readonly event = () => ({ dispose() { /* unused */ } });
        public fire(): void { /* unused */ }
    },
    MarkdownString: class {},
}));

import * as vscode from "vscode";

import { TelescopeService } from "../src/azure/telescopeService";
import { FilterBy } from "../src/filtering/filterBy";
import { PATTERN_TOO_COMPLEX } from "../src/filtering/safeRegex";
import { ResourceNode, ResourceNodeType } from "../src/models/resourceNode";
import { SearchController } from "../src/search/searchController";

afterEach(() => {
    vi.useRealTimers();
    vscodeState.update.mockReset();
    vscodeState.update.mockImplementation(() => Promise.resolve());
    vscodeState.warn.mockReset();
});

interface FakePick {
    placeholder: string;
    value: string;
    title: string;
    busy: boolean;
    buttons: vscode.QuickInputButton[];
    items: vscode.QuickPickItem[];
    itemWrites: number;
    selectedItems: vscode.QuickPickItem[];
    activeItems: vscode.QuickPickItem[];
    matchOnDescription: boolean;
    matchOnDetail: boolean;
    disposed: boolean;
    onDidChangeValue: (handler: () => void) => { dispose: () => void };
    onDidTriggerButton: (handler: (button: vscode.QuickInputButton) => void) => { dispose: () => void };
    onDidAccept: (handler: () => void) => { dispose: () => void };
    onDidHide: (handler: () => void) => { dispose: () => void };
    show: () => void;
    hide: () => void;
    dispose: () => void;
    change: () => void;
    press: (button: vscode.QuickInputButton) => void;
    hideNow: () => void;
}

function fakePick(): FakePick {
    let change: () => void = () => undefined;
    let press: (button: vscode.QuickInputButton) => void = () => undefined;
    let hide: () => void = () => undefined;
    const pick: FakePick = {
        placeholder: "",
        value: "",
        title: "",
        busy: false,
        buttons: [],
        items: [],
        itemWrites: 0,
        selectedItems: [],
        activeItems: [],
        matchOnDescription: false,
        matchOnDetail: false,
        disposed: false,
        onDidChangeValue: (handler) => {
            change = handler;
            return { dispose() { /* unused */ } };
        },
        onDidTriggerButton: (handler) => {
            press = handler;
            return { dispose() { /* unused */ } };
        },
        onDidAccept: () => ({ dispose() { /* unused */ } }),
        onDidHide: (handler) => {
            hide = handler;
            return { dispose() { /* unused */ } };
        },
        show: () => undefined,
        hide: () => hide(),
        dispose: () => {
            pick.disposed = true;
        },
        change: () => change(),
        press: (button) => press(button),
        hideNow: () => hide(),
    };
    Object.defineProperty(pick, "items", {
        get: () => [],
        set: () => {
            pick.itemWrites++;
        },
    });
    return pick;
}

function controller(): SearchController {
    const provider = {
        getChildren: async () => [],
        applyTreeFilter: () => undefined,
        expandFilteredMatches: () => undefined,
    };
    return new SearchController(
        new TelescopeService(),
        provider as never,
        { message: undefined } as never,
        {} as never,
        { get: () => [], update: async () => undefined } as never,
    );
}

describe("search quick pick lifecycle", () => {
    it("does not filter after the pick is hidden", async () => {
        vi.useFakeTimers();
        const pick = fakePick();
        vscodeState.createQuickPick = () => pick;

        await controller().showSearch();
        await vi.runAllTimersAsync();
        const writes = pick.itemWrites;

        pick.change();
        pick.hideNow();
        await vi.advanceTimersByTimeAsync(500);

        expect(pick.disposed).toBe(true);
        expect(pick.itemWrites).toBe(writes);
    });

    it("reports a failed search-setting write", async () => {
        const pick = fakePick();
        vscodeState.createQuickPick = () => pick;
        vscodeState.update.mockImplementation(() => Promise.reject(new Error("restricted")));

        await controller().showSearch();
        pick.press(pick.buttons[1]);
        await Promise.resolve();
        await Promise.resolve();

        expect(vscodeState.update).toHaveBeenCalledWith("useRegex", true, vscode.ConfigurationTarget.Global);
        expect(vscodeState.warn).toHaveBeenCalledWith(expect.stringContaining("useRegex"));
        expect(vscodeState.warn).toHaveBeenCalledWith(expect.stringContaining("restricted"));
    });

    it("clears the too-complex notice once the query is fine again", () => {
        vi.useFakeTimers();
        const treeView = { message: undefined as string | undefined };
        const search = new SearchController(
            new TelescopeService(),
            {
                getChildren: async () => [],
                applyTreeFilter: () => undefined,
                expandFilteredMatches: () => undefined,
            } as never,
            treeView as never,
            {} as never,
            { get: () => [], update: async () => undefined } as never,
        );
        const pick = fakePick();
        pick.value = "app";
        pick.placeholder = PATTERN_TOO_COMPLEX;
        treeView.message = PATTERN_TOO_COMPLEX;

        const resource = new ResourceNode("app-service", ResourceNodeType.WebService);
        const internal = search as unknown as {
            applyFilter: (quickPick: FakePick, index: ResourceNode[], state: { useRegex: boolean; matchCase: boolean; scopes: number }) => void;
        };

        internal.applyFilter(pick, [resource], { useRegex: false, matchCase: false, scopes: FilterBy.ResourceName });

        // the notice belonged to the earlier pattern; the results are the new query's
        expect(pick.placeholder).toBe("Search across 1 loaded resources…");
        expect(treeView.message).toBeUndefined();
        expect(pick.itemWrites).toBe(1);
    });
});
