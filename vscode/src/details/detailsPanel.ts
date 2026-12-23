import { randomBytes } from "crypto";
import * as vscode from "vscode";

import { describeLoadFailure } from "../azure/loadFailure";
import { detailSurface } from "./detailSurface";
import type { EnvVarRow } from "./envProjection";
import { projectEnvironmentVariables } from "./envProjection";
import type { NodeFilter } from "../filtering/nodeFilter";
import { ResourceNode, ResourceNodeType } from "../models/resourceNode";
import { isAllowedPortalUrl } from "./portalUrl";

/**
 * The resource details pane of the VS Code port: a webview with the three
 * tabs of the WPF original - Configuration JSON, Tags and Environment
 * variables (app settings). The matches of the active search filter are
 * highlighted inside the tab contents, and the Configuration JSON gets
 * clickable hit marks next to the scrollbar, like the AvalonEdit marks
 * of the Visual Studio extension. A tab is highlighted only for a scope
 * that is on, and its badge is the matcher count for that same scope.
 */
interface DetailsPayload {
    name: string;
    kindLabel: string;
    path: string;
    armId: string;
    portalUrl: string | null;
    configJson: string | null;
    /** Set when the configuration request failed. The JSON may still hold a slot fallback. */
    configError: string | null;
    tags: Record<string, string> | null;
    /** Set when app settings failed to load. Distinct from an app that has no settings. */
    envError: string | null;
    /** Keys and hidden-value match counts. The values themselves are not part of the page. */
    envVars: EnvVarRow[] | null;
    /**
     * The active search filter, or null. Counts and highlight flags come from the
     * same matcher as the tree, so a badge of 0 is a tab with no painted hits.
     */
    filter: {
        pattern: string;
        ignoreCase: boolean;
        highlightConfiguration: boolean;
        highlightTagKeys: boolean;
        highlightTagValues: boolean;
        highlightEnvironmentKeys: boolean;
        highlightEnvironmentValues: boolean;
        configurationCount: number;
        tagsCount: number;
        environmentCount: number;
    } | null;
}

const kindLabels: Readonly<Partial<Record<ResourceNodeType, string>>> = {
    [ResourceNodeType.LogicApp]: "Logic App",
    [ResourceNodeType.Function]: "Function App",
    [ResourceNodeType.WebService]: "App Service",
    [ResourceNodeType.DeploymentSlot]: "Deployment Slot",
};

export class DetailsPanel {
    private static readonly openPanels = new Map<string, DetailsPanel>();

    /** The panel the tree selection rebinds when the selected resource has no panel of its own. */
    private static lastShown: DetailsPanel | undefined;

    /** Reloads configuration and app settings for the details Retry button. */
    private static reloader: ((node: ResourceNode) => Promise<void>) | undefined;

    public static setReloader(reloader: (node: ResourceNode) => Promise<void>): void {
        DetailsPanel.reloader = reloader;
    }

    private readonly panel: vscode.WebviewPanel;

    private armId: string;

    /** App-setting values. Sent to the page only after Show values, never in the initial HTML. */
    private envValues: string[] | null;

    private node: ResourceNode;

    private filter: NodeFilter | undefined;

    private constructor(
        armId: string,
        node: ResourceNode,
        filter: NodeFilter | undefined,
        private payload: DetailsPayload,
        envValues: string[] | null,
        private readonly extensionUri: vscode.Uri,
    ) {
        this.armId = armId;
        this.node = node;
        this.filter = filter;
        this.envValues = envValues;
        this.panel = vscode.window.createWebviewPanel(
            "telescope.details",
            `${payload.name} — Telescope`,
            { viewColumn: vscode.ViewColumn.Beside, preserveFocus: false },
            {
                enableScripts: true,
                localResourceRoots: [vscode.Uri.joinPath(extensionUri, "resources")],
            },
        );

        this.panel.title = `${payload.name} — Telescope`;
        this.panel.webview.html = this.renderHtml(payload);

        this.panel.webview.onDidReceiveMessage((message: { type: string; text?: string }) => {
            if (message.type === "copy" && message.text !== undefined) {
                vscode.env.clipboard.writeText(message.text);
                vscode.window.showInformationMessage("Telescope: copied to the clipboard.");
            } else if (message.type === "open" && message.text !== undefined) {
                // only the portal link this page was given, never an arbitrary URI
                if (isAllowedPortalUrl(message.text, this.payload.portalUrl)) {
                    void vscode.env.openExternal(vscode.Uri.parse(message.text));
                }
            } else if (message.type === "reveal-env") {
                void this.panel.webview.postMessage({ type: "env-values", values: this.envValues ?? [] });
            } else if (message.type === "retry-details") {
                void this.retryDetails();
            }
        });

        this.panel.onDidDispose(() => {
            if (DetailsPanel.openPanels.get(this.armId) === this) {
                DetailsPanel.openPanels.delete(this.armId);
            }
            if (DetailsPanel.lastShown === this) {
                DetailsPanel.lastShown = undefined;
            }
        });
    }

    /**
     * Points an already open details panel at the tree selection.
     * Does nothing when no panel is open, so selecting a row does not pop a new one.
     */
    public static showSelection(node: ResourceNode, filter: NodeFilter | undefined, extensionUri: vscode.Uri): void {
        if (DetailsPanel.openPanels.size === 0) {
            return;
        }

        const armId = node.armId ?? node.id;
        if (DetailsPanel.openPanels.has(armId)) {
            DetailsPanel.open(node, filter, extensionUri, true);
            return;
        }

        const current = DetailsPanel.lastShown;
        if (!current) {
            return;
        }

        DetailsPanel.openPanels.delete(current.armId);
        current.armId = armId;
        DetailsPanel.openPanels.set(armId, current);
        DetailsPanel.open(node, filter, extensionUri, true);
    }

    /**
     * Opens (or focuses) the details of a resource; the contents are highlighted
     * with the active filter - the accepted search query or the tree filter.
     * <code>followsSelection</code> is set when the tree selection moves the panel:
     * the keyboard focus then stays in the tree.
     */
    public static open(node: ResourceNode, filter: NodeFilter | undefined, extensionUri: vscode.Uri, followsSelection = false): void {
        const armId = node.armId ?? node.id;
        const existing = DetailsPanel.openPanels.get(armId);

        // The selection landing on the resource the panel already shows, under the same
        // filter, changes nothing: a re-render reset the tab, the scroll position and the
        // JSON tree, and the reveal took the keyboard focus out of the tree.
        if (followsSelection && existing && existing.node === node && existing.filter === filter) {
            return;
        }

        const subscription = node.parent?.parent;
        const resourceGroup = node.parent;
        const projected = projectEnvironmentVariables(node.environmentVariables, filter);
        const surface = detailSurface(node, filter);
        const payload: DetailsPayload = {
            name: surface.header,
            kindLabel: kindLabels[node.type] ?? "Resource",
            path: [subscription?.label, resourceGroup?.label].filter(Boolean).join(" › "),
            armId,
            portalUrl: node.linkToResource ?? null,
            configJson: surface.configurationJson,
            configError: node.configurationError ?? null,
            tags: node.tags ?? null,
            envError: node.environmentVariablesError ?? null,
            envVars: projected.rows,
            filter: filter
                ? {
                    pattern: filter.effectiveSearchText ?? "",
                    ignoreCase: filter.ignoreCase,
                    highlightConfiguration: surface.highlightConfiguration,
                    highlightTagKeys: surface.highlightTagKeys,
                    highlightTagValues: surface.highlightTagValues,
                    highlightEnvironmentKeys: surface.highlightEnvironmentKeys,
                    highlightEnvironmentValues: surface.highlightEnvironmentValues,
                    configurationCount: surface.configurationCount,
                    tagsCount: surface.tagsCount,
                    environmentCount: surface.environmentCount,
                }
                : null,
        };

        if (existing) {
            // re-render for the new filter or the newly selected resource.
            // values stay off the page until Show values is clicked again
            existing.node = node;
            existing.filter = filter;
            existing.envValues = projected.values;
            existing.payload = payload;
            existing.panel.title = `${surface.header} — Telescope`;
            existing.panel.webview.html = existing.renderHtml(payload);
            // while the panel follows the tree selection, the keyboard stays in the tree
            existing.panel.reveal(existing.panel.viewColumn, followsSelection);
            DetailsPanel.lastShown = existing;
            return;
        }

        const created = new DetailsPanel(armId, node, filter, payload, projected.values, extensionUri);
        DetailsPanel.openPanels.set(armId, created);
        DetailsPanel.lastShown = created;
    }

    /** Asks the extension to reload this resource, then re-renders from the updated node. */
    private async retryDetails(): Promise<void> {
        const reloader = DetailsPanel.reloader;
        if (!reloader) {
            return;
        }

        // The tree selection can rebind this panel to another resource while the reload
        // is in flight. The outcome belongs to the resource the retry was clicked for;
        // it must not land on whatever resource the panel shows by the time it arrives.
        const target = this.node;
        const filter = this.filter;

        try {
            await reloader(target);
        } catch (error) {
            target.configurationError = describeLoadFailure(error);
        }

        if (DetailsPanel.openPanels.get(target.armId ?? target.id) !== this) {
            return;
        }

        DetailsPanel.open(target, filter, this.extensionUri);
    }

    private renderHtml(payload: DetailsPayload): string {
        const nonce = this.generateNonce();
        const data = JSON.stringify(payload).replace(/</g, "\\u003c");

        return /* html */ `<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="UTF-8">
    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'nonce-${nonce}';">
    <style>
        body { font-family: var(--vscode-font-family); color: var(--vscode-foreground); padding: 0 16px 16px; }
        header { display: flex; align-items: baseline; gap: 10px; padding: 12px 0 8px; flex-wrap: wrap; }
        h1 { font-size: 1.2em; margin: 0; }
        .kind { color: var(--vscode-descriptionForeground); font-size: 0.9em; }
        .path { color: var(--vscode-descriptionForeground); font-size: 0.85em; margin-left: auto; }
        .toolbar { display: flex; gap: 8px; align-items: center; margin: 4px 0 12px; flex-wrap: wrap; }
        button {
            background-color: var(--vscode-button-secondaryBackground);
            color: var(--vscode-button-secondaryForeground);
            border: none; padding: 3px 10px; cursor: pointer; font-size: 0.85em; border-radius: 2px;
        }
        button:hover { background-color: var(--vscode-button-secondaryHoverBackground); }
        .tabs { display: flex; gap: 2px; border-bottom: 1px solid var(--vscode-panel-border); }
        .tabs button {
            background: transparent; color: var(--vscode-foreground);
            border: none; border-bottom: 2px solid transparent; padding: 6px 12px;
        }
        .tabs button.active { border-bottom-color: var(--vscode-focusBorder); font-weight: 600; }
        .badge {
            background-color: var(--vscode-badge-background); color: var(--vscode-badge-foreground);
            border-radius: 8px; padding: 0 6px; margin-left: 6px; font-size: 0.8em;
        }
        section { display: none; }
        section.active { display: block; }
        .config-area { position: relative; }
        .scroll-container { position: relative; overflow: auto; max-height: 70vh; }
        pre {
            font-family: var(--vscode-editor-font-family); font-size: var(--vscode-editor-font-size);
            background-color: var(--vscode-textCodeBlock-background); padding: 10px; border-radius: 4px;
            margin: 0; white-space: pre; padding-right: 18px;
        }
        /* the collapsible JSON tree */
        .j-tree {
            font-family: var(--vscode-editor-font-family); font-size: var(--vscode-editor-font-size);
            background-color: var(--vscode-textCodeBlock-background); padding: 10px; border-radius: 4px;
            overflow: auto; max-height: 70vh;
        }
        .j-row { line-height: 1.45; }
        .j-children { margin-left: 6px; padding-left: 12px; border-left: 1px dotted var(--vscode-panel-border); }
        .j-collapsed > .j-children { display: none; }
        .j-caret, .j-summary {
            cursor: pointer; user-select: none;
            color: var(--vscode-descriptionForeground);
        }
        .j-caret { display: inline-block; width: 1.1em; }
        .j-caret:hover, .j-summary:hover { color: var(--vscode-foreground); }
        .j-caret-hits { color: var(--vscode-editorOverviewRuler-findMatchForeground, #d18616); font-weight: 700; }
        .j-hits { color: var(--vscode-editorOverviewRuler-findMatchForeground, #d18616); }
        .j-key { color: var(--vscode-charts-blue, #9cdcfe); }
        .j-str { color: var(--vscode-charts-orange, #ce9178); word-break: break-all; }
        .j-num { color: var(--vscode-charts-green, #b5cea8); }
        .j-bool { color: var(--vscode-charts-purple, #c586c0); }
        .j-punct { color: var(--vscode-descriptionForeground); }
        .hits { position: absolute; top: 0; right: 0; bottom: 0; width: 12px; }
        .hit {
            position: absolute; right: 3px; width: 6px; min-height: 3px; border-radius: 1px; cursor: pointer;
            background-color: var(--vscode-editorOverviewRuler-findMatchForeground, #d18616);
        }
        mark {
            background-color: var(--vscode-editor-findMatchHighlightBackground, rgba(234, 92, 0, 0.33));
            color: inherit; border-radius: 2px;
        }
        /* a masked value that contains matches is highlighted itself - it shows
           WHERE the matches are without leaking the secret's content or length */
        .hit-mask {
            background-color: var(--vscode-editor-findMatchHighlightBackground, rgba(234, 92, 0, 0.33));
            border-radius: 2px; cursor: help;
        }
        table { border-collapse: collapse; width: 100%; margin-top: 6px; }
        td, th { text-align: left; padding: 4px 10px 4px 0; border-bottom: 1px solid var(--vscode-panel-border); vertical-align: top; }
        th { color: var(--vscode-descriptionForeground); font-weight: 600; }
        td.value { font-family: var(--vscode-editor-font-family); word-break: break-all; }
        .masked { color: var(--vscode-descriptionForeground); letter-spacing: 2px; }
        .empty { color: var(--vscode-descriptionForeground); font-style: italic; padding: 10px 0; }
    </style>
</head>
<body>
    <header>
        <h1>${escapeHtml(payload.name)}</h1>
        <span class="kind">${escapeHtml(payload.kindLabel)}</span>
        <span class="path">${escapeHtml(payload.path)}</span>
    </header>
    <div class="toolbar">
        <button data-message="copy" data-text="${escapeAttribute(payload.armId)}">Copy ARM ID</button>
        ${payload.portalUrl ? `<button data-message="open" data-text="${escapeAttribute(payload.portalUrl)}">Open in Azure Portal</button>` : ""}
    </div>
    <nav class="tabs">
        <button data-tab="config" class="active">Configuration JSON<span class="badge" id="badge-config" hidden></span></button>
        <button data-tab="tags">Tags<span class="badge" id="badge-tags" hidden></span></button>
        <button data-tab="env">Environment variables<span class="badge" id="badge-env" hidden></span></button>
    </nav>
    <section id="tab-config" class="active">
        <div id="config-content"></div>
    </section>
    <section id="tab-tags">
        <div id="tags-content"></div>
    </section>
    <section id="tab-env">
        <div class="toolbar">
            <button id="reveal-values">Show values</button>
            <button id="copy-env">Copy</button>
        </div>
        <div id="env-content"></div>
    </section>
    <script nonce="${nonce}">
        "use strict";
        // a dead script must never fail silently again: the tabs stay lifeless,
        // the content stays empty, and the only trace is this banner
        window.onerror = function (message) {
            document.body.insertAdjacentHTML("afterbegin",
                '<div style="background:#5a1d1d;color:#f1a8a8;padding:6px 10px;margin-bottom:8px;font-family:monospace">Telescope details script error: ' + String(message) + "</div>");
            return false;
        };
        const vscode = acquireVsCodeApi();
        const DATA = ${data};

        function el(id) { return document.getElementById(id); }
        function text(value) { return value === null || value === undefined || value === "" ? "" : String(value); }
        function empty(message) { return '<p class="empty">' + message + "</p>"; }

        function loadProblem(message) {
            const box = document.createElement("div");
            const paragraph = document.createElement("p");
            paragraph.className = "empty";
            paragraph.textContent = message;
            const retry = document.createElement("button");
            retry.textContent = "Retry";
            retry.addEventListener("click", () => vscode.postMessage({ type: "retry-details" }));
            box.append(paragraph, retry);
            return box;
        }

        // the copy buttons carry their payload in data-text
        for (const button of document.querySelectorAll("button[data-message]")) {
            button.addEventListener("click", () => vscode.postMessage({ type: button.dataset.message, text: button.dataset.text }));
        }

        // tab switching
        for (const tab of document.querySelectorAll(".tabs button")) {
            tab.addEventListener("click", () => {
                for (const other of document.querySelectorAll(".tabs button")) { other.classList.remove("active"); }
                for (const section of document.querySelectorAll("section")) { section.classList.remove("active"); }
                tab.classList.add("active");
                el("tab-" + tab.dataset.tab).classList.add("active");
            });
        }

        // the highlighting of the found values, port of the VS details-pane highlighting
        function makeFilter(spec) {
            if (!spec || !spec.pattern) { return null; }
            try { return new RegExp(spec.pattern, spec.ignoreCase ? "gi" : "g"); } catch (e) { return null; }
        }

        const regex = makeFilter(DATA.filter);
        const configRegex = DATA.filter && DATA.filter.highlightConfiguration ? regex : null;
        const tagKeyRegex = DATA.filter && DATA.filter.highlightTagKeys ? regex : null;
        const tagValueRegex = DATA.filter && DATA.filter.highlightTagValues ? regex : null;
        const envKeyRegex = DATA.filter && DATA.filter.highlightEnvironmentKeys ? regex : null;
        const envValueRegex = DATA.filter && DATA.filter.highlightEnvironmentValues ? regex : null;

        // tab badges are the matcher counts for the scopes that are on.
        // the regex below only paints a tab whose highlight flag is set, so a
        // badge of 0 is a tab with no yellow marks
        function setBadge(id, count) {
            const badge = el(id);
            badge.hidden = !(count > 0);
            badge.textContent = count > 0 ? String(count) : "";
        }

        function collectMatches(source, pattern) {
            const found = [];
            if (!pattern) { return found; }
            pattern.lastIndex = 0;
            let match;
            while ((match = pattern.exec(source)) !== null) {
                if (match[0] === "") { pattern.lastIndex++; continue; }  // zero-length safety
                found.push({ start: match.index, end: match.index + match[0].length });
            }
            pattern.lastIndex = 0;
            return found;
        }

        function appendHighlighted(target, source, pattern, found) {
            const positions = found || collectMatches(source, pattern);
            let last = 0;
            for (const position of positions) {
                if (position.start > last) { target.appendChild(document.createTextNode(source.slice(last, position.start))); }
                const mark = document.createElement("mark");
                mark.textContent = source.slice(position.start, position.end);
                target.appendChild(mark);
                last = position.end;
            }
            if (last < source.length) { target.appendChild(document.createTextNode(source.slice(last))); }
            return positions;
        }

        // ==== the collapsible JSON tree ====

        function countJsonNodes(value) {
            if (!value || typeof value !== "object") { return 1; }
            let count = 1;
            for (const key in value) {
                count += countJsonNodes(value[key]);
                if (count > 15000) { break; }
            }
            return count;
        }

        function jPunct(content) {
            const span = document.createElement("span");
            span.className = "j-punct";
            span.textContent = content;
            return span;
        }

        function jText(className, content, highlight) {
            const span = document.createElement("span");
            span.className = className;
            if (highlight) { appendHighlighted(span, content, configRegex); }
            else { span.textContent = content; }
            return span;
        }

        /**
         * Builds one row of the collapsible tree; returns the row and the number
         * of search matches its whole subtree contains. A collapsed group shows
         * a summary with that count, and its caret lights up when matches hide inside.
         */
        function buildJsonNode(key, value, comma, hideKey) {
            const row = document.createElement("div");
            row.className = "j-row";
            let matches = 0;

            if (value !== null && typeof value === "object") {
                const isArray = Array.isArray(value);
                const entries = isArray ? value.map((item, index) => [index, item]) : Object.entries(value);
                const open = isArray ? "[" : "{";
                const close = isArray ? "]" : "}";

                if (key !== null && !hideKey) {
                    row.appendChild(jText("j-key", JSON.stringify(key), true));
                    row.appendChild(jPunct(": "));
                }

                const caret = document.createElement("span");
                caret.className = "j-caret";
                caret.textContent = "▾";
                row.appendChild(caret);
                row.appendChild(jPunct(open));

                const summary = document.createElement("span");
                summary.className = "j-summary";
                summary.hidden = true;
                summary.appendChild(jPunct("… " + entries.length + (isArray ? " items " : " keys ")));
                row.appendChild(summary);

                const children = document.createElement("div");
                children.className = "j-children";

                entries.forEach(([childKey, childValue], index) => {
                    const child = buildJsonNode(childKey, childValue, index < entries.length - 1, isArray);
                    children.appendChild(child.row);
                    matches += child.matches;
                });

                const closeRow = document.createElement("div");
                closeRow.className = "j-row";
                closeRow.appendChild(jPunct(close + (comma ? "," : "")));
                children.appendChild(closeRow);
                row.appendChild(children);

                if (matches > 0) {
                    const hits = document.createElement("span");
                    hits.className = "j-hits";
                    hits.textContent = "· " + matches + " matches ";
                    summary.appendChild(hits);
                }
                summary.appendChild(jPunct(close + (comma ? "," : "")));

                const sync = () => {
                    const collapsed = row.classList.contains("j-collapsed");
                    caret.textContent = collapsed ? "▸" : "▾";
                    summary.hidden = !collapsed;
                    caret.classList.toggle("j-caret-hits", collapsed && matches > 0);
                };
                const toggle = () => {
                    row.classList.toggle("j-collapsed");
                    sync();
                };
                caret.addEventListener("click", toggle);
                summary.addEventListener("click", toggle);
                sync();

                return { row, matches };
            }

            // a primitive leaf
            if (key !== null && !hideKey) {
                row.appendChild(jText("j-key", JSON.stringify(key), true));
                matches += collectMatches(JSON.stringify(key), configRegex).length;
                row.appendChild(jPunct(": "));
            }

            let valueSpan;
            if (typeof value === "string") {
                const text = JSON.stringify(value);
                valueSpan = jText("j-str", text, true);
                matches += collectMatches(text, configRegex).length;
            } else if (typeof value === "number") {
                valueSpan = jText("j-num", String(value), false);
            } else if (typeof value === "boolean") {
                valueSpan = jText("j-bool", String(value), false);
            } else {
                valueSpan = jText("j-bool", "null", false);
            }
            row.appendChild(valueSpan);
            if (comma) { row.appendChild(jPunct(",")); }

            return { row, matches };
        }

        // the previous plain-text rendering with the scrollbar hit marks
        function renderPlainTextConfig() {
            const area = el("config-content");
            area.innerHTML = '<div class="config-area"><div class="scroll-container" id="config-scroll"></div><div class="hits" id="config-hits"></div></div>';

            const pre = document.createElement("pre");
            const found = appendHighlighted(pre, DATA.configJson, configRegex);
            el("config-scroll").appendChild(pre);

            const totalLines = DATA.configJson.split("\\n").length || 1;
            const hitLines = [];
            for (const position of found) {
                const line = DATA.configJson.slice(0, position.start).split("\\n").length - 1;
                if (hitLines.indexOf(line) === -1) { hitLines.push(line); }
            }

            const hitsBox = el("config-hits");
            for (const line of hitLines) {
                const hit = document.createElement("div");
                hit.className = "hit";
                hit.style.top = (line / totalLines * 100) + "%";
                hit.title = "Line " + (line + 1);
                hit.addEventListener("click", () => {
                    const scroller = el("config-scroll");
                    scroller.scrollTop = (line / totalLines) * (scroller.scrollHeight - scroller.clientHeight);
                });
                hitsBox.appendChild(hit);
            }
        }

        // Configuration JSON tab: a collapsible JSON tree colored by type. The plain
        // highlighted text (with the scrollbar hit marks) remains as the fallback
        // for JSON that cannot be parsed or is too big to build a tree for
        if (DATA.configJson) {
            let parsed = null;
            try { parsed = JSON.parse(DATA.configJson); } catch (error) { parsed = null; }

            if (parsed !== null && countJsonNodes(parsed) <= 15000) {
                const area = el("config-content");
                const wrap = document.createElement("div");
                wrap.className = "config-area";

                const tree = document.createElement("div");
                tree.className = "j-tree";

                const hitsBox = document.createElement("div");
                hitsBox.className = "hits";

                wrap.append(tree, hitsBox);
                area.replaceChildren(wrap);
                tree.appendChild(buildJsonNode(null, parsed, false, false).row);

                // the scrollbar marks follow the folded state: every visible <mark>
                // gets a mark by its live position, a collapsed group hides its marks
                // (the lit caret and the summary count stand in for them)
                const syncHitMarks = () => {
                    hitsBox.replaceChildren();
                    if (!configRegex) { return; }

                    const total = tree.scrollHeight;
                    if (total <= 0) { return; }

                    const treeTop = tree.getBoundingClientRect().top;
                    const seenBuckets = [];
                    for (const mark of tree.querySelectorAll("mark")) {
                        const rect = mark.getBoundingClientRect();
                        if (rect.width === 0 && rect.height === 0) { continue; } // inside a collapsed group

                        const ratio = (rect.top - treeTop + tree.scrollTop) / total;
                        const bucket = Math.round(ratio * 500);
                        if (seenBuckets.indexOf(bucket) !== -1) { continue; }
                        seenBuckets.push(bucket);

                        const hit = document.createElement("div");
                        hit.className = "hit";
                        hit.style.top = (ratio * 100) + "%";
                        hit.title = "Found match";
                        hit.addEventListener("click", () => {
                            tree.scrollTop = ratio * total - tree.clientHeight / 2;
                        });
                        hitsBox.appendChild(hit);
                    }
                };
                syncHitMarks();
                new MutationObserver(syncHitMarks).observe(tree, { attributes: true, attributeFilter: ["class"], subtree: true });
            } else {
                renderPlainTextConfig();
            }
            setBadge("badge-config", DATA.filter ? DATA.filter.configurationCount : 0);
            if (DATA.configError) {
                el("config-content").insertBefore(
                    loadProblem("Configuration could not be loaded: " + DATA.configError + ". Showing a fallback."),
                    el("config-content").firstChild);
            }
        } else if (DATA.configError) {
            el("config-content").replaceChildren(loadProblem("Configuration could not be loaded: " + DATA.configError));
            setBadge("badge-config", 0);
        } else {
            el("config-content").innerHTML = empty("No configuration JSON available for this resource");
            setBadge("badge-config", 0);
        }

        // Tags tab
        const tagsEntries = DATA.tags ? Object.entries(DATA.tags) : [];
        setBadge("badge-tags", DATA.filter ? DATA.filter.tagsCount : 0);
        if (tagsEntries.length > 0) {
            const wrap = document.createElement("div");
            const toolbar = document.createElement("div");
            toolbar.className = "toolbar";
            const copyTags = document.createElement("button");
            copyTags.textContent = "Copy";
            copyTags.addEventListener("click", () =>
                vscode.postMessage({ type: "copy", text: tagsEntries.map(([k, v]) => k + " = " + v).join("\\n") }));
            toolbar.appendChild(copyTags);
            const tableBox = document.createElement("div");
            tableBox.id = "tags-table";
            wrap.append(toolbar, tableBox);
            el("tags-content").replaceChildren(wrap);
            renderTable(tableBox, DATA.tags, false, tagKeyRegex, tagValueRegex);
        } else {
            el("tags-content").innerHTML = empty("The resource has no tags");
        }

        // Environment variables tab - masked by default, like the VS extension.
        // The initial page has keys and match counts only. Values arrive from the
        // extension after Show values, so they are not in the HTML source.
        // A masked value that contains matches gets its mask highlighted.
        // The tab badge is the scoped matcher count, not a second recount.
        let revealed = false;
        let envValues = null;

        function renderEnv() {
            const rows = DATA.envVars || [];
            if (rows.length === 0) {
                if (DATA.envError) {
                    el("env-content").replaceChildren(loadProblem("Environment variables could not be loaded: " + DATA.envError));
                } else {
                    el("env-content").innerHTML = empty("No environment variables (app settings) available");
                }
                return;
            }

            const table = document.createElement("table");
            const headRow = document.createElement("tr");
            for (const caption of ["Name", "Value"]) {
                const head = document.createElement("th");
                head.textContent = caption;
                headRow.appendChild(head);
            }
            table.appendChild(headRow);

            rows.forEach((row, index) => {
                const tr = document.createElement("tr");
                const keyCell = document.createElement("th");
                appendHighlighted(keyCell, text(row.key), envKeyRegex);
                tr.appendChild(keyCell);

                const valueCell = document.createElement("td");
                valueCell.className = "value";
                if (!revealed) {
                    const mask = document.createElement("span");
                    mask.className = "masked";
                    mask.textContent = "\\u2022\\u2022\\u2022\\u2022\\u2022\\u2022";
                    if (row.valueMatches > 0) {
                        mask.classList.add("hit-mask");
                        mask.title = row.valueMatches + ' match(es) - use "Show values" to reveal';
                    }
                    valueCell.appendChild(mask);
                } else if (!envValues || text(envValues[index]) === "") {
                    const hint = document.createElement("span");
                    hint.className = "masked";
                    hint.textContent = "(empty)";
                    valueCell.appendChild(hint);
                } else {
                    appendHighlighted(valueCell, text(envValues[index]), envValueRegex);
                }
                tr.appendChild(valueCell);
                table.appendChild(tr);
            });

            el("env-content").replaceChildren(table);
        }

        window.addEventListener("message", (event) => {
            const message = event.data;
            if (!message || message.type !== "env-values" || !Array.isArray(message.values)) { return; }
            envValues = message.values;
            revealed = true;
            const revealButton = el("reveal-values");
            if (revealButton) { revealButton.textContent = "Hide values"; }
            renderEnv();
        });

        renderEnv();
        setBadge("badge-env", DATA.filter ? DATA.filter.environmentCount : 0);
        if (DATA.envVars && DATA.envVars.length > 0) {
            el("reveal-values").addEventListener("click", () => {
                if (!revealed) {
                    vscode.postMessage({ type: "reveal-env" });
                    return;
                }
                revealed = false;
                el("reveal-values").textContent = "Show values";
                renderEnv();
            });
            el("copy-env").addEventListener("click", () => {
                if (!revealed || !envValues) {
                    vscode.postMessage({ type: "copy", text: DATA.envVars.map((row) => row.key).join("\\n") });
                    return;
                }
                vscode.postMessage({
                    type: "copy",
                    text: DATA.envVars.map((row, index) => row.key + " = " + (envValues[index] ?? "")).join("\\n"),
                });
            });
        } else {
            el("reveal-values").style.display = "none";
            el("copy-env").style.display = "none";
        }

        function renderTable(container, source, maskValues, keyPattern, valuePattern) {
            const entries = source ? Object.entries(source) : [];
            if (entries.length === 0) {
                container.innerHTML = empty("Nothing to show");
                return;
            }

            const table = document.createElement("table");
            const headRow = document.createElement("tr");
            for (const caption of ["Name", "Value"]) {
                const head = document.createElement("th");
                head.textContent = caption;
                headRow.appendChild(head);
            }
            table.appendChild(headRow);

            for (const [key, value] of entries) {
                const row = document.createElement("tr");

                const keyCell = document.createElement("th");
                appendHighlighted(keyCell, text(key), keyPattern);
                row.appendChild(keyCell);

                const valueCell = document.createElement("td");
                valueCell.className = "value";
                if (maskValues) {
                    const mask = document.createElement("span");
                    mask.className = "masked";
                    mask.textContent = "\\u2022\\u2022\\u2022\\u2022\\u2022\\u2022";

                    // the mask itself is highlighted when the hidden value contains matches,
                    // so the user sees where to look without the secret being revealed
                    if (valuePattern) {
                        const hiddenHits = collectMatches(text(value), valuePattern).length;
                        if (hiddenHits > 0) {
                            mask.classList.add("hit-mask");
                            mask.title = hiddenHits + ' match(es) - use "Show values" to reveal';
                        }
                    }
                    valueCell.appendChild(mask);
                } else if (text(value) === "") {
                    const hint = document.createElement("span");
                    hint.className = "masked";
                    hint.textContent = "(empty)";
                    valueCell.appendChild(hint);
                } else {
                    appendHighlighted(valueCell, text(value), valuePattern);
                }
                row.appendChild(valueCell);
                table.appendChild(row);
            }

            container.replaceChildren(table);
        }
    </script>
</body>
</html>`;
    }

    private generateNonce(): string {
        return randomBytes(16).toString("hex");
    }
}

function escapeHtml(value: string): string {
    return value
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;")
        .replace(/'/g, "&#39;");
}

function escapeAttribute(value: string): string {
    return escapeHtml(value);
}
