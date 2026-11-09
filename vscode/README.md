# Telescope for Azure

Fast search across your Azure **Logic Apps, App Services and Function Apps** and their configuration — the Visual Studio Code port of the [Telescope extension for Visual Studio](../README.md) from this repository.

If you have a lot of Azure resources, Telescope makes it easier to find the one you need, inspect its configuration, copy what matters or jump straight to it in the Azure portal.

## Features

### Search and filtering
- `Telescope: Search Resources` (or **Alt+Shift+T**) opens a live search over all your subscriptions — the pick opens instantly and streams results in while the resources load (the tree shows a live `N resources loaded…` counter)
- **The tree filters as you type**, like the VS tool window: non-matching nodes hide, matching ones wear match-count badges (`name ×1 · tag keys ×2`), group nodes show the number of matching descendants, and the view header shows `N of M resources match "…"`; Enter keeps the filter, Esc clears it
- Filter by **resource name, tags and environment variables (app settings)**; add the **Configuration JSON** scope in the filter (`$(filter)`) button when you need to search inside the configuration itself
- **Literal text by default**; toggle `.*` for regular expressions — a broken regex safely falls back to a literal search
- Match counters per scope next to every result, mirrored as badges on the details tabs
- Accept a result to reveal it in the tree and open its details
- **Recent searches** are remembered and offered at the top of an empty search
- An empty result suggests the **disabled scopes that could widen the search** — enabling one takes a single Enter

### Resources
- **Logic Apps, App Services and Function Apps** grouped by tenant, subscription and resource group
- **Deployment slots** are child nodes of App Services and Function Apps — expand an app to load them, with configuration, tags and app settings per slot (the Configuration JSON falls back to the app settings when the slot configuration is unavailable)
- App settings are shown **masked by default** — reveal them with *Show values*

### Details pane
- **Configuration JSON** as a **collapsible tree colored by type** (keys, strings, numbers, booleans/null in the VS Code theme colors) — click a caret to fold a group; a collapsed group shows its size and a match count, and its caret lights up when matches hide inside; the **scrollbar hit marks** follow the folded state — clicking one scrolls to the match
- **Tags** and **Environment variables** tabs, all with match-count badges
- **Found values are highlighted** in every tab, with the colors of the VS Code find-widget; the plain-text fallback (for very large JSON) also shows clickable hit marks next to the scrollbar
- Masked environment values stay unhighlighted until revealed — the marks cannot leak secret positions
- Copy the resource name, the full **ARM ID** or the configuration; multi-select tree nodes and copy the whole list
- Open the resource in the Azure portal

## Authentication
The extension authenticates through the **Azure CLI**:

```
az login
```

then run `Telescope: Sign In to Azure` (or just refresh the tree). If the CLI is missing, the sign-in message links to the installer.

## Requirements
- Visual Studio Code 1.90 or newer
- [Azure CLI](https://aka.ms/GetTheAzureCli) signed in (`az login`)
- An Azure account with permissions to read the subscriptions you want to browse

## Settings
| Setting | Default | Description |
| --- | --- | --- |
| `telescope.filter.useRegex` | `false` | Treat the search text as a regular expression instead of literal text |
| `telescope.filter.matchCase` | `false` | Match the search text case-sensitively |
| `telescope.filter.searchConfigurationJson` | `false` | Search inside the resource Configuration JSON as well (slower) |
| `telescope.cache.appSettingsRetention` | `0` (off) | How long fetched app settings stay cached, speeding up searches after a refresh. They often contain secrets, so caching is off by default (0 / 1 / 3 / 6 / 12 / 24 hours) |

The filter buttons in the search update these settings, so your toggles stick between sessions — like the Visual Studio extension.

## Development
Open the `vscode/` folder (this folder) in VS Code and:

```
npm install
npm run compile   # type-check + bundle to dist/
npm test          # the filter engine suite (a port of the xUnit tests)
```

Press **F5** to launch the Extension Development Host, or `npm run package` to produce a `.vsix`.

## Roadmap
- Searching the deployment slots of expanded apps

## License
[MIT](LICENSE) — © The Cats Dev Lab
