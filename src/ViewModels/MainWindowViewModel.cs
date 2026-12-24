using Azure.ResourceManager.Resources;
using Cats.Telescope.VsExtension.Core;
using Cats.Telescope.VsExtension.Core.Controls;
using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Extensions;
using Cats.Telescope.VsExtension.Core.Models;
using Cats.Telescope.VsExtension.Core.Services;
using Cats.Telescope.VsExtension.Core.Settings;
using Cats.Telescope.VsExtension.Core.Utils;
using Cats.Telescope.VsExtension.Mvvm.Commands;
using Community.VisualStudio.Toolkit;
using ICSharpCode.AvalonEdit.Highlighting;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Cats.Telescope.VsExtension.ViewModels;

internal class MainWindowViewModel : ViewModelBase, IDisposable
{
    #region Constants

    private const string DefaultBusyText = "Loading...";

    /// <summary>
    /// How often the tree status line is refreshed with the count of the apps streamed so far
    /// </summary>
    private const int ProgressRefreshIntervalMs = 200;

    private const string AzurePortalDomain = "https://portal.azure.com/#";

    #endregion

    #region Fields

    private bool _isBusy;
    private string _busyText;
    private string _searchText;
    private ObservableCollection<ResourceNode> _resourceNodes;
    private ResourceNode _selectedNode;
    private string _appliedSearchQueryText;
    private FilterBy _appliedFilterOption;
    private StringComparison _appliedStringComparison;
    private string _copyPopupText;
    private bool _isCopying;
    private bool _isCaseSensitive;
    private bool _isFilterOptionsOpened;
    private FilterBy _selectedFilterOptions;
    private ContentCacheRetention _selectedContentCacheRetention;
    private string _treeStatusText;
    private bool _isEmptyState;
    private bool _filterPatternTimedOut;
    private bool _matchMarksPatternTimedOut;
    private string _searchPatternHint;
    private IEnumerable<ScopeSuggestion> _scopeSuggestions;
    private bool _showEnvironmentVariableValues;
    private bool _appliedIsRegex;
    private bool _isFilterDataLoading;
    private bool _isSearchPending;

    // the Key Vault vaults resolved from the references among the environment variables, by
    // vault name: the next click on the same vault does not ask Azure again; used on the UI
    // thread only
    private readonly Dictionary<string, KeyVaultInfo> _keyVaults = new(StringComparer.OrdinalIgnoreCase);

    // the input of the last filter pass that failed: nothing more will happen for it, so the
    // search progress must stop instead of promising a search that is over
    private SearchState? _failedSearchState;

    // the filter pass queue: a running pass flips _isFiltering, the requests arriving
    // meanwhile are parked in the pending slots and drained when the pass completes;
    // guarded by _filterQueueSync, since the load-completion re-applies arrive on
    // background threads while the user passes start on the UI thread
    private readonly object _filterQueueSync = new();
    private bool _isFiltering;
    private FilterOptions _pendingFilter;
    private bool _pendingReapply;

    // contains ids of all the loading activities, if empty - it means there are no active loadings;
    // guarded by _loadingsSync since loadings start and complete on different threads
    private readonly object _loadingsSync = new();
    private readonly HashSet<Guid> _activeLoadings = new();

    // refreshes the tree status line with the loading progress while the busy state is on;
    // ticks always arrive on the UI thread, start/stop is marshaled for the same reason -
    // the loading events this reacts to may complete on background threads
    private readonly DispatcherTimer _loadingStatusTimer;

    private IHighlightingDefinition _highlightingDefinition;
    private readonly TelescopeService _telescopeService;

    private readonly List<ResourceNode> _fakeResources;
    private readonly bool _isTestMode;

    private bool _isDisposed;

    #endregion

    #region Contructors

    public MainWindowViewModel()
    {
        _telescopeService = new();
        ResourceNodes = new();
        SelectedFilterOptions = FilterBy.ResourceName;

        _loadingStatusTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(ProgressRefreshIntervalMs),
            IsEnabled = false
        };
        _loadingStatusTimer.Tick += (_, _) => UpdateLoadingStatus();

        FilterCommand = new RelayCommand((parameter) => true, InvokeFilter);
        CopyToClipboardCommand = new RelayCommand(CanCopy, OnCopyToClipboard);
        CopyNodeNameCommand = new RelayCommand(CanCopyNode, OnCopyNodeName);
        CopyNodeArmIdCommand = new RelayCommand(CanCopyNodeArmId, OnCopyNodeArmId);
        OpenResourceCommand = new RelayCommand(CanOpenResource, OnOpenResource);
        OpenKeyVaultSecretCommand = new AsyncRelayCommand(OnOpenKeyVaultSecretAsync, CanOpenKeyVaultSecret);
        RefreshCommand = new RelayCommand(CanRefresh, OnRefresh);
        CancelLoadingCommand = new RelayCommand(CanCancelLoading, OnCancelLoading);
        ExpandAllCommand = new RelayCommand((p) => true, OnExpandAll);
        CollapseAllCommand = new RelayCommand((p) => true, OnCollapseAll);
        ToggleFilterOptionsVisibilityCommand = new RelayCommand((p) => true, OnToggleFilterOptionsVisibility);
        ResetFilterScopesCommand = new RelayCommand((p) => true, OnResetFilterScopes);
        EnableScopeCommand = new RelayCommand((p) => true, OnEnableScope);

        _telescopeService.LoadingStarted += TelescopeService_LoadingStarted;
        _telescopeService.LoadingCompleted += TelescopeService_LoadingCompleted;
                
        _isTestMode = false;
        _fakeResources = new();
    }

    #endregion

    #region Events

    /// <summary>
    /// Occurs when any text has been copied to Clipboard 
    /// </summary>
    internal event EventHandler<string> CopiedToClipboard;

    /// <summary>
    /// Occurs when any filter option has been changed
    /// </summary>
    internal event EventHandler<ActiveFilterOptions> FilterSettingsChanged;

    /// <summary>
    /// Occurs when the content cache retention has been changed
    /// </summary>
    internal event EventHandler<ContentCacheRetention> ContentCacheRetentionChanged;

    #endregion

    #region Commands

    public RelayCommand FilterCommand { get; }
    public RelayCommand CopyToClipboardCommand { get; }
    public RelayCommand CopyNodeNameCommand { get; }
    public RelayCommand CopyNodeArmIdCommand { get; }
    public RelayCommand OpenResourceCommand { get; }
    public AsyncRelayCommand OpenKeyVaultSecretCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand CancelLoadingCommand { get; }
    public RelayCommand ExpandAllCommand { get; }
    public RelayCommand CollapseAllCommand { get; }
    public RelayCommand ToggleFilterOptionsVisibilityCommand { get; }
    public RelayCommand ResetFilterScopesCommand { get; }
    public RelayCommand EnableScopeCommand { get; }

    #endregion

    #region Properties

    public IHighlightingDefinition HighlightingDefinition
    {
        get => _highlightingDefinition;

        set
        {
            if (_highlightingDefinition != value)
            {
                _highlightingDefinition = value;
                RaisePropertyChanged();
            }
        }
    }

    /// <summary>
    /// Contains all selected filter options
    /// </summary>
    public FilterBy SelectedFilterOptions
    {
        get => _selectedFilterOptions;
        set
        {
            _selectedFilterOptions = value;
            RaisePropertyChanged();
            RaiseFilterSettingsChanged();
            UpdateSearchPending();

            // the scope chips and the options popup checkboxes apply live:
            // the current search is re-run as soon as the scopes change
            ReRunCurrentFilter();
        }
    }

    /// <summary>
    /// Text summarizing the tree state: total resources and, when filtering, the number of matches
    /// </summary>
    public string TreeStatusText
    {
        get => _treeStatusText;
        set
        {
            _treeStatusText = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Set when the active pattern exceeded its match timeout. Empty when the pattern is fine.
    /// </summary>
    public string SearchPatternHint
    {
        get => _searchPatternHint;
        private set
        {
            if (_searchPatternHint == value)
                return;

            _searchPatternHint = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Records a timeout from the tree-filter pass. Combined with the editor marks flag.
    /// Call on the UI thread.
    /// </summary>
    internal void SetFilterPatternTimedOut(bool timedOut)
    {
        _filterPatternTimedOut = timedOut;
        UpdateSearchPatternHint();
    }

    /// <summary>
    /// Records a timeout from the configuration / list match marks. Call on the UI thread.
    /// </summary>
    internal void SetMatchMarksPatternTimedOut(bool timedOut)
    {
        _matchMarksPatternTimedOut = timedOut;
        UpdateSearchPatternHint();
    }

    private void UpdateSearchPatternHint()
    {
        SearchPatternHint = _filterPatternTimedOut || _matchMarksPatternTimedOut
            ? TelescopeConstants.Filter.PatternTooComplexHint
            : null;
    }

    /// <summary>
    /// Indicates if a filter has been applied and nothing matches it
    /// </summary>
    public bool IsEmptyState
    {
        get => _isEmptyState;
        set
        {
            _isEmptyState = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Indicates if the data pre-pass of an active filter is fetching the lazy payloads
    /// (configuration data and/or app settings) from Azure right now
    /// </summary>
    public bool IsFilterDataLoading
    {
        get => _isFilterDataLoading;
        set
        {
            _isFilterDataLoading = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// True while the tree does not reflect the search box yet: the text or an option has
    /// changed and the pass for it is still waiting for the debounce or running. The search
    /// box shows its progress strip for exactly that long
    /// </summary>
    public bool IsSearchPending
    {
        get => _isSearchPending;
        private set
        {
            if (_isSearchPending == value)
                return;

            _isSearchPending = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Filter scopes the user can enable right from the empty state to widen the search
    /// </summary>
    public IEnumerable<ScopeSuggestion> ScopeSuggestions
    {
        get => _scopeSuggestions;
        set
        {
            _scopeSuggestions = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Indicates if the filter options popup is opened
    /// </summary>
    public bool IsFilterOptionsOpened
    {
        get => _isFilterOptionsOpened;
        set
        {
            _isFilterOptionsOpened = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Indicates if the active filter is case sensitive
    /// </summary>
    public bool IsCaseSensitive
    {
        get => _isCaseSensitive;
        set
        {
            _isCaseSensitive = value;
            RaisePropertyChanged();
            RaiseFilterSettingsChanged();
            UpdateSearchPending();
        }
    }

    /// <summary>
    /// Content cache retention options the user can pick from in the options popup
    /// </summary>
    public IReadOnlyList<ContentCacheRetention> RetentionOptions { get; } = new[]
    {
        ContentCacheRetention.DoNotStore,
        ContentCacheRetention.OneHour,
        ContentCacheRetention.ThreeHours,
        ContentCacheRetention.SixHours,
        ContentCacheRetention.TwelveHours,
        ContentCacheRetention.TwentyFourHours
    };

    /// <summary>
    /// Defines how long the fetched environment variables are kept in the content cache;
    /// they often contain secrets, so by default nothing is stored at all
    /// </summary>
    public ContentCacheRetention SelectedContentCacheRetention
    {
        get => _selectedContentCacheRetention;
        set
        {
            _selectedContentCacheRetention = value;
            RaisePropertyChanged();

            // applies live: the cache is emptied or re-bounded as soon as the retention changes
            _telescopeService.ApplyContentCacheRetention(value);
            ContentCacheRetentionChanged?.Invoke(this, value);
        }
    }

    /// <summary>
    /// Text displayed in the "Copied" popup
    /// </summary>
    public string CopyPopupText
    {
        get => _copyPopupText;
        set
        {
            _copyPopupText = value;
            RaisePropertyChanged();
        }
    }

    private bool _useRegex;

    /// <summary>
    /// Indicates if the query text is treated as a regular expression -
    /// mirrors the search control toggle, used by the match marks of the configuration editor
    /// </summary>
    public bool UseRegex
    {
        get => _useRegex;
        set
        {
            _useRegex = value;
            RaisePropertyChanged();
            UpdateSearchPending();
        }
    }

    public MainWindow ToolWindowPane { get; set; }

    /// <summary>
    /// Text entered in UI to filter the nodes
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            _searchText = value;
            RaisePropertyChanged();
            UpdateSearchPending();
        }
    }

    /// <summary>
    /// Currently selected tree node
    /// </summary>
    public ResourceNode SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (value is not null && !value.IsVisible)
                return;

            if (ReferenceEquals(_selectedNode, value))
            {
                // the tree reports this node again while its container is being selected.
                // keep the blue bar, and do not load the details a second time
                if (_selectedNode != null)
                    _selectedNode.IsCurrent = true;

                return;
            }

            ResourceNode previous = _selectedNode;
            _selectedNode = value;

            // mark the new row before clearing the old one, so the tree never
            // reports an empty selection in between and re-enters this setter
            if (_selectedNode != null)
                _selectedNode.IsCurrent = true;

            if (previous != null)
                previous.IsCurrent = false;

            RaisePropertyChanged();

            // the configuration and the app settings are loaded lazily
            EnsureSelectedNodeDetailsAsync(value).Forget();
        }
    }

    /// <summary>
    /// Indicates if there is any operation is being performed. Used for displaying loaders
    /// </summary>
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            _isBusy = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(ShowGlobalLoader));
        }
    }

    /// <summary>
    /// Indicates if the global loading overlay should be displayed:
    /// only while the tree is still empty(usually the very first load),
    /// so the tree stays interactive while the nodes are being loaded
    /// </summary>
    public bool ShowGlobalLoader => IsBusy && ResourceNodes?.Count == 0;

    /// <summary>
    /// Indicates if the environment variable values should be displayed as is -
    /// they are masked by default since they often contain secrets
    /// </summary>
    public bool ShowEnvironmentVariableValues
    {
        get => _showEnvironmentVariableValues;
        set
        {
            _showEnvironmentVariableValues = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Text that should be displayed when <see cref="IsBusy"/> set to true
    /// </summary>
    public string BusyText
    {
        get => _busyText ?? DefaultBusyText;
        set
        {
            _busyText = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Azure Resources nodes collection
    /// </summary>
    public ObservableCollection<ResourceNode> ResourceNodes
    {
        get => _resourceNodes;
        set
        {
            _resourceNodes = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(ShowGlobalLoader));
        }
    }

    #endregion

    #region Public Methods

    /// <summary>
    /// Invokes filtering of nodes considering filter <paramref name="parameter"/> as <see cref="FilterOptions"/>
    /// </summary>
    /// <param name="parameter"></param>
    public void InvokeFilter(object parameter)
    {
        if (parameter is not FilterOptions filterOptions)
            return;

        // fire and forget
        OnFilterAsync(filterOptions).Forget();
    }

    /// <summary>
    /// Handles filtering of tree nodes: the requests arriving during a running pass are queued, the latest one wins
    /// </summary>
    /// <param name="filterOptions">filter to apply</param>
    /// <returns></returns>
    public Task OnFilterAsync(FilterOptions filterOptions)
    {
        return RunFilterAsync(filterOptions, forceReapply: false);
    }

    /// <summary>
    /// Runs a filter pass, serializing all the callers: the user passes queue latest-wins,
    /// the load-completion re-applies coalesce into a single pending flag. A fire-and-forget
    /// re-apply that would run in the middle of a user pass used to overwrite its results
    /// (and the applied state) with the stale query's ones - the counts then contradicted
    /// the query the search box and the match marks were showing
    /// </summary>
    private async Task RunFilterAsync(FilterOptions filterOptions, bool forceReapply)
    {
        lock (_filterQueueSync)
        {
            if (_isFiltering)
            {
                if (forceReapply)
                {
                    // a queued (or running) user pass re-snapshots the tree when it runs,
                    // covering the freshly loaded nodes anyway - the re-apply is only
                    // needed when nothing newer is already queued
                    if (_pendingFilter is null)
                        _pendingReapply = true;
                }
                else
                {
                    // only the latest request matters - it runs right after the current pass
                    _pendingFilter = filterOptions;
                }

                return;
            }

            _isFiltering = true;
        }

        if (!forceReapply)
        {
            // a new request is a retry of an input that failed before
            _failedSearchState = null;
        }

        UpdateSearchPending();

        try
        {
            await OnFilterCoreAsync(filterOptions, forceReapply);
        }
        catch
        {
            // InvokeFilter's Forget() still swallows it; the progress strip only has to stop
            _failedSearchState = new SearchState(
                filterOptions.QueryText, SelectedFilterOptions, filterOptions.StringComparison, filterOptions.UseRegex);
            throw;
        }
        finally
        {
            FilterOptions pending;
            bool reapply;

            lock (_filterQueueSync)
            {
                _isFiltering = false;
                pending = _pendingFilter;
                _pendingFilter = null;
                reapply = _pendingReapply;
                _pendingReapply = false;
            }

            UpdateSearchPending();

            if (pending != null)
            {
                await RunFilterAsync(pending, forceReapply: false);
            }
            else if (reapply)
            {
                await RunFilterAsync(BuildAppliedFilterOptions(), forceReapply: true);
            }
        }
    }

    /// <summary>
    /// Recalculates <see cref="IsSearchPending"/>: the tree has caught up when the applied
    /// search asks for the same thing as the box. The input properties change on the UI
    /// thread; the load-completion re-applies can reach here from another thread and are
    /// sent there first
    /// </summary>
    private void UpdateSearchPending()
    {
        if (Application.Current is { } application && !application.Dispatcher.CheckAccess())
        {
            ThreadHelper.JoinableTaskFactory.Run(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                UpdateSearchPending();
            });

            return;
        }

        bool running;

        lock (_filterQueueSync)
        {
            running = _isFiltering;
        }

        IsSearchPending = SearchSync.IsPending(CurrentSearchState(), AppliedSearchState(), _failedSearchState, running);
    }

    private SearchState CurrentSearchState()
    {
        StringComparison comparison = IsCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        return new SearchState(SearchText, SelectedFilterOptions, comparison, UseRegex);
    }

    private SearchState AppliedSearchState()
    {
        return new SearchState(_appliedSearchQueryText, _appliedFilterOption, _appliedStringComparison, _appliedIsRegex);
    }

    /// <summary>
    /// Applies the filter unless the very same result has just been calculated
    /// </summary>
    private async Task OnFilterCoreAsync(FilterOptions filterOptions, bool forceReapply)
    {
        // avoid doing filtering to get the same result
        if (!forceReapply &&
            string.Equals(filterOptions.QueryText, _appliedSearchQueryText) &&
            _appliedFilterOption == SelectedFilterOptions &&
            _appliedStringComparison == filterOptions.StringComparison &&
            _appliedIsRegex == filterOptions.UseRegex)
            return;

        bool hasQuery = !string.IsNullOrEmpty(filterOptions.QueryText) && ((int)SelectedFilterOptions) > 0;

        // a pass that has to fetch lazy payloads can run for a while - reflect that in the
        // UI instead of leaving the search box looking dead until the matches arrive
        bool showsProgress = false;

        // same for the data scopes, as a progress bar right next to the scope chips -
        // the bar counts the payload loads down and lives until the filter has been applied
        bool reportsDataProgress = hasQuery && !_isDisposed && NeedsFilterData(SelectedFilterOptions);

        if (hasQuery && !_isDisposed)
        {
            BusyText = "Filtering...";
            IsBusy = true;
            showsProgress = true;
        }

        try
        {
            // snapshot the tree for the background pass, on the UI thread: the child
            // collections change as the nodes stream in, and a worker enumerating them
            // at the same time is a race
            List<ResourceNode> roots = ResourceNodes.ToList();
            List<ResourceNode> nodes = SnapshotTree(roots);

            Dictionary<ResourceNode, NodeFilterResult> matches = new();

            NodeFilter filter = null;

            if (hasQuery)
            {
                filter = new NodeFilter
                {
                    SearchText = filterOptions.QueryText,
                    FilterByOptions = SelectedFilterOptions,
                    StringComparison = filterOptions.StringComparison,
                    IsRegex = filterOptions.UseRegex
                };

                // the configuration and the app settings are lazy, so the scopes that read
                // them must materialize the payload before the matching pass starts
                await EnsureFilterDataAsync(nodes, filter, reportProgress: reportsDataProgress);

                // the matching is the expensive part - it runs off the UI thread, a partition
                // per core: a data-scope search scans the configuration of every app, seconds
                // of sequential work on a large tree. Only the snapshot is read here.
                NodeFilterResult[] results = new NodeFilterResult[nodes.Count];

                // built up front: the lazy field of the filter is not meant for many threads
                _ = filter.Matcher;

                await Task.Run(() => Parallel.For(0, nodes.Count, i => results[i] = nodes[i].MatchesCount(filter)));

                for (int i = 0; i < nodes.Count; i++)
                    matches[nodes[i]] = results[i];
            }

            // apply the results on the UI thread
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            foreach (ResourceNode root in roots)
            {
                ApplyFilterResults(root, hasQuery, matches);
            }

            _isCaseSensitive = !filterOptions.StringComparison.IsIgnoreCaseComparison();

            if (SelectedNode != null && !SelectedNode.IsVisible)
                SelectedNode = null;

            // remember the query text to avoid doing useless filtering
            _appliedSearchQueryText = filterOptions.QueryText;
            _appliedFilterOption = SelectedFilterOptions;
            _appliedStringComparison = filterOptions.StringComparison;
            _appliedIsRegex = filterOptions.UseRegex;

            UpdateFilterFeedback();
            SetFilterPatternTimedOut(filter?.PatternTimedOut == true);
        }
        finally
        {
            // the bar lives until the filter has been applied(or the pass has failed)
            if (reportsDataProgress)
                EndFilterDataProgress();

            if (showsProgress)
            {
                bool loadingsActive;

                lock (_loadingsSync)
                {
                    loadingsActive = _activeLoadings.Count > 0;
                }

                // a concurrent tree load owns the busy state - the filter must not clear it
                if (!_isDisposed && !loadingsActive)
                    Free();
            }
        }
    }

    /// <summary>
    /// Returns true if the filter scopes include the ones that read the lazy payloads
    /// (configuration data and/or app settings) - such passes wait for the Azure round-trips
    /// </summary>
    private static bool NeedsFilterData(FilterBy options)
    {
        return options.HasFlag(FilterBy.ResourceData) ||
               options.HasFlag(FilterBy.ResourceEnvironmentVariableKeys) ||
               options.HasFlag(FilterBy.ResourceEnvironmentVariableValues);
    }

    /// <summary>
    /// Materializes the node payload(s) that the active filter scopes are going to read;
    /// both are lazy, so without this pre-pass a data/app-settings search would see null.
    /// <paramref name="nodes"/> is a snapshot of the tree taken on the UI thread.
    /// The loads are independent, so they run concurrently off the UI thread - the ARM gate
    /// in the service caps the concurrency, turning the round-trips into ~8 parallel lanes
    /// instead of one sequential request chain.
    /// When <paramref name="reportProgress"/> is set, the scope chips show a spinner while
    /// the loads are running
    /// </summary>
    private async Task EnsureFilterDataAsync(List<ResourceNode> nodes, NodeFilter filter, bool reportProgress = false)
    {
        bool loadData = filter.FilterByOptions.HasFlag(FilterBy.ResourceData);
        bool loadEnvironmentVariables =
            filter.FilterByOptions.HasFlag(FilterBy.ResourceEnvironmentVariableKeys) ||
            filter.FilterByOptions.HasFlag(FilterBy.ResourceEnvironmentVariableValues);

        if (!loadData && !loadEnvironmentVariables)
            return;

        if (reportProgress && nodes.Count > 0)
            IsFilterDataLoading = true;

        await Task.Run(() =>
        {
            List<Task> loads = new(nodes.Count * 2);

            foreach (ResourceNode node in nodes)
            {
                if (loadData)
                    loads.Add(node.EnsureDataAsync());

                if (loadEnvironmentVariables)
                    loads.Add(node.EnsureEnvironmentVariablesAsync());
            }

            return Task.WhenAll(loads);
        });
    }

    /// <summary>
    /// Stops the filter data spinner - the filter has been applied (or the pass has failed)
    /// </summary>
    private void EndFilterDataProgress()
    {
        IsFilterDataLoading = false;
    }

    /// <summary>
    /// Applies the precalculated filter results to the subtree rooted by <paramref name="root"/>
    /// </summary>
    /// <returns>true if the subtree has any visible node</returns>
    private bool ApplyFilterResults(ResourceNode root, bool hasQuery, Dictionary<ResourceNode, NodeFilterResult> matches)
    {
        if (root is null)
            return false;

        return TreeFilterVisibility.Apply(new ResourceFilterNode(root, hasQuery, matches), hasQuery);
    }

    /// <summary>
    /// Adapts a <see cref="ResourceNode"/> to the filter visibility walk.
    /// Each node keeps the match counts that were computed for it: a child shown
    /// because its parent matched by name is not given the parent's counts.
    /// </summary>
    private sealed class ResourceFilterNode : IFilterTreeNode
    {
        private readonly ResourceNode _node;
        private readonly List<IFilterTreeNode> _children;

        public ResourceFilterNode(ResourceNode node, bool hasQuery, Dictionary<ResourceNode, NodeFilterResult> matches)
        {
            _node = node;
            IsContainer = node.IsContainerNode;

            // Containers never wear a match badge. A resource loaded after the
            // snapshot is missing from the dictionary and counts as no match.
            if (!IsContainer && hasQuery && matches.TryGetValue(node, out NodeFilterResult result))
                node.FilterMatches.Apply(result);
            else
                node.FilterMatches.Apply(null);

            SelfMatched = node.FilterMatches.Matches;
            NameMatched = node.FilterMatches.ByNameCount > 0;

            _children = new List<IFilterTreeNode>();

            if (node.ResourceNodes != null)
            {
                foreach (ResourceNode child in node.ResourceNodes)
                    _children.Add(new ResourceFilterNode(child, hasQuery, matches));
            }
        }

        public bool IsContainer { get; }

        public bool SelfMatched { get; }

        public bool NameMatched { get; }

        public IReadOnlyList<IFilterTreeNode> FilterChildren => _children;

        public void ApplyFilterVisibility(bool isVisible, bool isExpanded)
        {
            _node.IsVisible = isVisible;

            if (_node.IsContainerNode || isExpanded)
                _node.IsExpanded = isExpanded;
        }
    }

    /// <summary>
    /// Updates the loading text displayed by the in-window loading form
    /// </summary>
    /// <param name="waitMessage"></param>
    /// <param name="progressText"></param>
    /// <param name="statusBarText"></param>
    /// <param name="currentStep"></param>
    /// <param name="totalStep"></param>
    /// <returns></returns>
    private Task UpdateLoaderAsync(string waitMessage, string progressText, string statusBarText, int currentStep, int totalStep)
    {
        BusyText = progressText;

        return Task.CompletedTask;
    }

    /// <summary>
    /// Raises property changed event for <see cref="SelectedNode"/> property to update it on UI
    /// </summary>
    public void RefreshSelected()
    {
        RaisePropertyChanged(nameof(SelectedNode));
    }

    /// <summary>
    /// Loads the lazily materialized details of the selected node
    /// </summary>
    private async Task EnsureSelectedNodeDetailsAsync(ResourceNode node)
    {
        if (node is null || _isDisposed)
            return;

        try
        {
            await node.EnsureDataAsync();

            await node.EnsureEnvironmentVariablesAsync();
            // the environment variables strip is only recalculated on selection changes -
            // re-raise so it reflects the values that have just arrived; the editor marks
            // are recalculated by the TextArea.DocumentChanged handler on the document swap
            RefreshSelected();
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    /// <summary>
    /// Cancels every loading operation of the current session; used when the tool
    /// window is unloaded or closed while a load is still running
    /// </summary>
    public void CancelLoading()
    {
        if (_isDisposed)
            return;

        _telescopeService.CancelLoading();
    }

    /// <summary>
    /// Detaches the view model from the service and releases the loading session
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        SetLoadingStatusTimerEnabled(false);
        IsSearchPending = false;

        _telescopeService.LoadingStarted -= TelescopeService_LoadingStarted;
        _telescopeService.LoadingCompleted -= TelescopeService_LoadingCompleted;
        _telescopeService.Dispose();

        lock (_loadingsSync)
        {
            _activeLoadings.Clear();
        }

        ToolWindowPane = null;
        SelectedNode = null;
        ResourceNodes?.Clear();
    }

    /// <summary>
    /// Handles initial loading of the view data
    /// </summary>
    /// <param name="parameter">any <see cref="object"/> parameter</param>
    /// <returns></returns>
    public async Task OnLoadedAsync(object parameter)
    {
        if (_isDisposed)
            return;

        try
        {
            if (ResourceNodes.Any())
                ResourceNodes.Clear();

            RaisePropertyChanged(nameof(ShowGlobalLoader));

            if (_isTestMode)
            {
                foreach (var node in _fakeResources)
                {
                    ResourceNodes.Add(node);
                    node.OnExpandAsync(null).Forget();
                }
            }
            else
            {
                await LoadDataAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    #endregion

    #region Private Methods

    #region Data

    /// <summary>
    /// Loads all the data: tenants, subscriptions, groups etc.
    /// </summary>
    /// <returns></returns>
    private async Task LoadDataAsync()
    {
        if (_isDisposed)
            return;

        // loader will be visible until the id is in the list
        Guid loadingId = Guid.NewGuid();

        lock (_loadingsSync)
        {
            _activeLoadings.Add(loadingId);
        }

        try
        {
            await Microsoft.VisualStudio.Shell.ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            await UpdateLoaderAsync("Please wait...", "Loading tenants and subscriptions...", "Loading subscriptions...", 1, 3);

            var tenantsLoad = _telescopeService.GetTenantsAsync().ConfigureAwait(false);
            var subscriptionsLoad = _telescopeService.GetSubscriptionsAsync().ConfigureAwait(false);

            var tenants = await tenantsLoad;
            var subscriptions = await subscriptionsLoad;

            await UpdateLoaderAsync("Please wait...", "Loading resource groups...", "Loading resource groups...", 2, 3);

            if (subscriptions != null && subscriptions.Any())
            {
                foreach (var subscription in subscriptions)
                {
                    string domain = tenants.FirstOrDefault(t => t.Data.TenantId == subscription.Data.TenantId)?.Data.DefaultDomain;

                    ResourceNode node = new(subscription.Data.DisplayName, ResourceNodeType.Subscription, () => ExpandSubscriptionAsync(subscription))
                    {
                        LinkToResource = $"{AzurePortalDomain}@{domain}/resource/subscriptions/{subscription.Id.SubscriptionId}",
                        ArmId = subscription.Id.ToString()
                    };

                    await ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
                    {
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        ResourceNodes.Add(node);

                        // the tree is not empty anymore - the global overlay gives way to inline indicators
                        RaisePropertyChanged(nameof(ShowGlobalLoader));
                    });

                    node.OnExpandAsync(null).Forget();
                }
            }
            else
            {
                await ShowWarningInfoBarAsync("No subscriptions found");
            }

            await UpdateLoaderAsync("Please wait...", "Loading logic apps, azure functions and web services...", "Loading logic apps, azure functions and web services...", 3, 3);
        }
        catch (OperationCanceledException)
        {
            // the loading has been cancelled by the user
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
            await ShowWarningInfoBarAsync("Cannot load subscription data. Please check your credentials."); // see this answer https://stackoverflow.com/a/64341779/7084252
        }
        finally
        {
            if (!_isDisposed)
                TelescopeService_LoadingCompleted(this, loadingId);
        }
    }

    /// <summary>
    /// Callback that's performed when a subscription node is being expanded
    /// </summary>
    /// <param name="subscription">expanding subscription node</param>
    /// <returns></returns>
    private async Task<IEnumerable<ResourceNode>> ExpandSubscriptionAsync(SubscriptionResource subscription)
    {
        IEnumerable<ResourceGroupResource> groups = await _telescopeService.GetResourceGroupsAsync(subscription);

        return groups.Select(g => new ResourceNode(g.Data.Name, ResourceNodeType.ResourceGroup, () => ExpandGroupsAsync(g), true)
        {
            ArmId = g.Data.Id?.ToString()
        });
    }

    /// <summary>
    /// Callback that's performed when a group node is being expanded
    /// </summary>
    /// <param name="subscription">expanding group node</param>
    /// <returns></returns>
    private async Task<IEnumerable<ResourceNode>> ExpandGroupsAsync(ResourceGroupResource resourceGroup)
    {
        Task<IEnumerable<AzureLogicAppInfo>> logicAppsLoad = _telescopeService.GetLogicAppsAsync(resourceGroup);
        Task<IEnumerable<WebAppInfo>> functionsLoad = _telescopeService.GetWebAppsAsync(resourceGroup);

        List<ResourceNode> resources = new(20);

        IEnumerable<AzureLogicAppInfo> logicApps = await logicAppsLoad;
        IEnumerable<WebAppInfo> functions = await functionsLoad;

        if (logicApps.Any())
            resources.AddRange(logicApps);

        if (functions.Any())
            resources.AddRange(functions);

        return resources;
    }

    #endregion

    #region Clipboard

    /// <summary>
    /// Returns true if copying to clipboard is available
    /// </summary>
    /// <param name="param"></param>
    /// <returns></returns>
    private bool CanCopy(object param)
    {
        return !_isCopying;
    }

    /// <summary>
    /// Returns true if the name of the passed tree node can be copied
    /// </summary>
    /// <param name="param">a <see cref="ResourceNode"/> to copy the name of</param>
    /// <returns></returns>
    private bool CanCopyNode(object param)
    {
        return !_isCopying && param is ResourceNode;
    }

    /// <summary>
    /// Returns true if the ARM identifier of the passed tree node can be copied
    /// </summary>
    /// <param name="param">a <see cref="ResourceNode"/> to copy the identifier of</param>
    /// <returns></returns>
    private bool CanCopyNodeArmId(object param)
    {
        return !_isCopying && param is ResourceNode node && !string.IsNullOrEmpty(node.ArmId);
    }

    /// <summary>
    /// Copies a <paramref name="text"/> to the clipboard and shows the confirmation popup.
    /// Empty text is not written, so the previous clipboard contents stay, and the popup does not say the copy succeeded.
    /// A locked clipboard is retried. If it still fails, the previous text stays and the popup says the copy failed.
    /// </summary>
    /// <param name="text">text to copy</param>
    /// <param name="target">copying target used to place the popup</param>
    /// <param name="popupText">text of the confirmation popup</param>
    private void CopyItemToClipboard(string text, string target, string popupText)
    {
        _isCopying = true;

        try
        {
            CopyPopupText = PopupAfterWrite(text, popupText);
            CopiedToClipboard?.Invoke(this, target);
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
            CopyPopupText = TelescopeConstants.Clipboard.CopyFailedText;
            CopiedToClipboard?.Invoke(this, target);
        }
        finally
        {
            _isCopying = false;
        }
    }

    /// <summary>
    /// Writes <paramref name="text"/> and returns the popup string for that outcome.
    /// </summary>
    private string PopupAfterWrite(string text, string successText)
    {
        ClipboardWriteResult write = ClipboardText.TryWrite(
            text,
            Clipboard.SetText,
            ClipboardText.Attempts,
            () => Thread.Sleep(ClipboardText.PauseMilliseconds));

        if (write.Error != null)
            write.Error.LogAsync().Forget();

        if (write.Written)
            return successText;

        return write.Error != null
            ? TelescopeConstants.Clipboard.CopyFailedText
            : TelescopeConstants.Clipboard.NoNodesToCopyText;
    }

    /// <summary>
    /// Copies the name of the <paramref name="param"/> node to the clipboard
    /// </summary>
    /// <param name="param">a <see cref="ResourceNode"/> to copy the name of</param>
    private void OnCopyNodeName(object param)
    {
        if (param is ResourceNode node)
            CopyItemToClipboard(node.Id, "name", TelescopeConstants.Clipboard.ResourceNameCopiedText);
    }

    /// <summary>
    /// Copies the ARM identifier of the <paramref name="param"/> node to the clipboard
    /// </summary>
    /// <param name="param">a <see cref="ResourceNode"/> to copy the identifier of</param>
    private void OnCopyNodeArmId(object param)
    {
        if (param is ResourceNode node)
            CopyItemToClipboard(node.ArmId, "armid", TelescopeConstants.Clipboard.ResourceArmIdCopiedText);
    }

    /// <summary>
    /// Copies either an explicit value (a resource name, configuration JSON, or one
    /// environment variable) or the checked rows that are actually visible in the tree.
    /// A missing parameter does not fall back to the checked rows.
    /// </summary>
    /// <param name="valueToCopy">command parameter</param>
    private void OnCopyToClipboard(object valueToCopy)
    {
        _isCopying = true;

        string target = null;

        try
        {
            ClipboardCopyPlan plan = ClipboardCopy.Plan(valueToCopy, ResourceNodes, SelectedNode?.Id, SelectedNode?.Data);
            string successText = TelescopeConstants.Clipboard.CopiedToClipboardDefaultText;

            switch (plan.Kind)
            {
                case ClipboardCopyKind.Tree:
                    target = "tree";
                    successText = TelescopeConstants.Clipboard.NodesCopiedText;
                    break;
                case ClipboardCopyKind.Name:
                    target = "name";
                    successText = TelescopeConstants.Clipboard.ResourceNameCopiedText;
                    break;
                case ClipboardCopyKind.Data:
                    target = "data";
                    successText = TelescopeConstants.Clipboard.ResourceDataCopiedText;
                    break;
            }

            // An empty plan is not written, so the previous clipboard contents stay.
            // Clipboard.SetText throws ExternalException when the clipboard is locked,
            // which is common while a context menu is closing. Those attempts are retried.
            // If every attempt fails, the popup says so instead of leaving the old text with no error.
            CopyPopupText = PopupAfterWrite(plan.Text, successText);
            CopiedToClipboard?.Invoke(this, target);
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
            CopyPopupText = TelescopeConstants.Clipboard.CopyFailedText;
            CopiedToClipboard?.Invoke(this, target);
        }
        finally
        {
            _isCopying = false;
        }
    }

    #endregion

    #region Filter

    /// <summary>
    /// Raises <see cref="FilterSettingsChanged"/> event with curently selected filter options
    /// </summary>
    private void RaiseFilterSettingsChanged()
    {
        FilterSettingsChanged?.Invoke(this, new ActiveFilterOptions() { FilterByOptions = SelectedFilterOptions, IsCaseSensitive = IsCaseSensitive });
    }

    /// <summary>
    /// Resets the filter scopes to the default name-only search
    /// </summary>
    private void OnResetFilterScopes(object param)
    {
        SelectedFilterOptions = FilterBy.ResourceName;
    }

    /// <summary>
    /// Builds the filter options of the currently applied search - used by the re-runs
    /// </summary>
    private FilterOptions BuildAppliedFilterOptions()
    {
        return new FilterOptions
        {
            QueryText = _appliedSearchQueryText,
            StringComparison = _appliedStringComparison,
            UseRegex = _appliedIsRegex
        };
    }

    /// <summary>
    /// Re-runs the currently applied search - used when the filter scopes change outside of the search text editing
    /// </summary>
    private void ReRunCurrentFilter()
    {
        if (string.IsNullOrEmpty(_appliedSearchQueryText))
            return;

        InvokeFilter(BuildAppliedFilterOptions());
    }

    /// <summary>
    /// Applies <paramref name="isVisibleValue"/> to the filter options popup visibility
    /// </summary>
    /// <param name="isVisibleValue"></param>
    private void OnToggleFilterOptionsVisibility(object isVisibleValue)
    {
        if (isVisibleValue is bool isVisible)
        {
            IsFilterOptionsOpened = isVisible;
        }
    }

    /// <summary>
    /// Enables an additional filter <paramref name="scope"/> and re-runs the last applied search -
    /// used by the empty state to widen the search with one click
    /// </summary>
    /// <param name="scope">a <see cref="FilterBy"/> scope to enable</param>
    private void OnEnableScope(object scope)
    {
        if (scope is FilterBy flags)
        {
            SelectedFilterOptions |= flags;

            InvokeFilter(BuildAppliedFilterOptions());
        }
    }

    /// <summary>
    /// Re-applies the current filter to the nodes that have been loaded after the filter was applied,
    /// so the search results stay complete while the tree is still loading
    /// </summary>
    private void ReApplyFilterToLoadedNodes()
    {
        if (string.IsNullOrEmpty(_appliedSearchQueryText))
        {
            WarmUpFilterData();
            return;
        }

        // dedup is skipped (force): the same query must cover the freshly loaded nodes as well;
        // it still goes through the queue - a fire-and-forget concurrent core call would
        // overwrite the running pass's results with the stale query's ones
        RunFilterAsync(BuildAppliedFilterOptions(), forceReapply: true).Forget();
    }

    /// <summary>
    /// Warms the lazy payload caches in the background right after a load, so the first
    /// search with the data/settings scopes does not pay the fetch; a no-op unless those
    /// scopes are active (users of the name-only search issue no extra requests)
    /// </summary>
    private void WarmUpFilterData()
    {
        if (_isDisposed || _isFiltering)
            return;

        if (!SelectedFilterOptions.HasFlag(FilterBy.ResourceData) &&
            !SelectedFilterOptions.HasFlag(FilterBy.ResourceEnvironmentVariableKeys) &&
            !SelectedFilterOptions.HasFlag(FilterBy.ResourceEnvironmentVariableValues))
            return;

        List<ResourceNode> nodes = SnapshotTree(ResourceNodes.ToList());

        EnsureFilterDataAsync(nodes, new NodeFilter { FilterByOptions = SelectedFilterOptions }).Forget();
    }

    /// <summary>
    /// Lists every node under <paramref name="roots"/>, placeholders included.
    /// Call on the UI thread: the child collections change as the nodes stream in, and a
    /// worker enumerating them at the same time is a race
    /// </summary>
    private static List<ResourceNode> SnapshotTree(List<ResourceNode> roots)
    {
        List<ResourceNode> nodes = new();

        foreach (ResourceNode root in roots)
            nodes.AddRange(root.Descendants());

        return nodes;
    }

    /// <summary>
    /// Counts the app nodes of the tree: how many there are in total and
    /// how many matched the query themselves. Nodes shown only because a parent
    /// matched by name, and parents shown only as the path to a match, are not
    /// matches. The tree badge uses the same own-match counts.
    /// </summary>
    /// <returns>the total and the matched app counts</returns>
    private (int Total, int Matched) CountTreeApps()
    {
        int totalApps = 0;
        int matchedApps = 0;

        foreach (ResourceNode subscription in ResourceNodes)
        {
            foreach (ResourceNode node in subscription.Descendants())
            {
                // placeholders and retry links are not apps
                if (node.IsContainerNode || node.Type == ResourceNodeType.Empty || node.Type == ResourceNodeType.Error || node.Type == ResourceNodeType.GenericResource)
                    continue;

                totalApps++;

                if (TreeFilterVisibility.CountsAsMatch(node.IsVisible, node.FilterMatches.Matches))
                    matchedApps++;
            }
        }

        return (totalApps, matchedApps);
    }

    /// <summary>
    /// Recalculates the tree status line and the empty state after a filter pass or a data load
    /// </summary>
    private void UpdateFilterFeedback()
    {
        bool isFilterActive = !string.IsNullOrEmpty(_appliedSearchQueryText);

        (int totalApps, int matchedApps) = CountTreeApps();

        TreeStatusText = isFilterActive && totalApps > 0
            ? $"{matchedApps} of {totalApps} apps match"
            : $"{totalApps} apps in {ResourceNodes.Count} subscription(s)";

        bool isEmptyState = isFilterActive && totalApps > 0 && matchedApps == 0;
        IsEmptyState = isEmptyState;

        if (isEmptyState)
            ScopeSuggestions = BuildScopeSuggestions();
    }

    /// <summary>
    /// Refreshes the tree status line with the loading progress while the busy state is on -
    /// the app nodes stream into the tree during the load, so their count grows tick by tick
    /// until <see cref="UpdateFilterFeedback"/> writes the final summary on completion
    /// </summary>
    private void UpdateLoadingStatus()
    {
        if (_isDisposed)
            return;

        (int totalApps, _) = CountTreeApps();

        TreeStatusText = totalApps > 0
            ? $"{totalApps} apps loaded..."
            : DefaultBusyText;
    }

    /// <summary>
    /// Builds the list of filter scopes that are currently disabled and could widen the empty search
    /// </summary>
    private IEnumerable<ScopeSuggestion> BuildScopeSuggestions()
    {
        List<ScopeSuggestion> suggestions = new();

        if (!SelectedFilterOptions.HasFlag(FilterBy.ResourceData))
            suggestions.Add(new ScopeSuggestion("Configuration data", FilterBy.ResourceData));

        if (!SelectedFilterOptions.HasFlag(FilterBy.ResourceTagKeys))
            suggestions.Add(new ScopeSuggestion("Tag keys", FilterBy.ResourceTagKeys));

        if (!SelectedFilterOptions.HasFlag(FilterBy.ResourceTagValues))
            suggestions.Add(new ScopeSuggestion("Tag values", FilterBy.ResourceTagValues));

        if (!SelectedFilterOptions.HasFlag(FilterBy.ResourceEnvironmentVariableKeys))
            suggestions.Add(new ScopeSuggestion("Environment variable keys", FilterBy.ResourceEnvironmentVariableKeys));

        if (!SelectedFilterOptions.HasFlag(FilterBy.ResourceEnvironmentVariableValues))
            suggestions.Add(new ScopeSuggestion("Environment variable values", FilterBy.ResourceEnvironmentVariableValues));

        if (!SelectedFilterOptions.HasFlag(FilterBy.ResourceName))
            suggestions.Add(new ScopeSuggestion("Resource name", FilterBy.ResourceName));

        return suggestions;
    }

    #endregion

    #region Event Handlers

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "Async event handler")]
    private async void TelescopeService_LoadingCompleted(object sender, Guid actionId)
    {
        bool removed;
        bool becameIdle;

        lock (_loadingsSync)
        {
            removed = _activeLoadings.Remove(actionId);
            becameIdle = removed && _activeLoadings.Count == 0;
        }

        // duplicate completions and completions of unknown ids must not reset the UI twice
        if (!becameIdle)
            return;

        // loadings complete on worker threads, the tree read below is owned by the UI thread
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

        try
        {
            if (_isDisposed)
                return;

            lock (_loadingsSync)
            {
                // a loading that started while the switch was pending owns the busy state
                // now; its own completion brings the tree up to date
                becameIdle = _activeLoadings.Count == 0;
            }

            if (!becameIdle)
                return;

            Free();
            ReApplyFilterToLoadedNodes();
            UpdateFilterFeedback();
            WarmUpFilterData();
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    private void TelescopeService_LoadingStarted(object sender, Guid actionId)
    {
        if (_isDisposed)
            return;

        lock (_loadingsSync)
        {
            _activeLoadings.Add(actionId);
        }

        if (!IsBusy)
            SetBusy();
    }

    #endregion

    private bool CanOpenResource(object obj)
    {
        // the command supports a node parameter(the tree context menu) and falls back to the selected node
        return !string.IsNullOrEmpty((obj as ResourceNode ?? SelectedNode)?.LinkToResource);
    }

    /// <summary>
    /// Returns true if the tree can be reloaded
    /// </summary>
    private bool CanRefresh(object param)
    {
        return !IsBusy;
    }

    /// <summary>
    /// Cancels the current loading and reloads the whole tree
    /// </summary>
    private void OnRefresh(object param)
    {
        if (_isDisposed)
            return;

        CancelLoading();

        SelectedNode = null;
        OnLoadedAsync(null).Forget();
    }

    /// <summary>
    /// Returns true if there is a loading operation to cancel
    /// </summary>
    private bool CanCancelLoading(object param)
    {
        return IsBusy;
    }

    /// <summary>
    /// Cancels all the loading operations that are currently in progress
    /// </summary>
    private void OnCancelLoading(object param)
    {
        CancelLoading();
    }

    /// <summary>
    /// Expands every loaded container node of the tree
    /// </summary>
    private void OnExpandAll(object param)
    {
        foreach (ResourceNode subscription in ResourceNodes)
        {
            foreach (ResourceNode node in subscription.Descendants(n => n.IsContainerNode))
            {
                node.IsExpanded = true;
            }
        }
    }

    /// <summary>
    /// Collapses every container node of the tree
    /// </summary>
    private void OnCollapseAll(object param)
    {
        foreach (ResourceNode subscription in ResourceNodes)
        {
            foreach (ResourceNode node in subscription.Descendants())
            {
                if (node.IsContainerNode)
                    node.IsExpanded = false;
            }
        }
    }

    private void OnOpenResource(object obj)
    {
        ResourceNode node = obj as ResourceNode ?? SelectedNode;

        try
        {
            // disposing only releases the local process handle, it does not kill the browser
            using var process = Process.Start(new ProcessStartInfo(node.LinkToResource));
        }
        catch(Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    private bool CanOpenKeyVaultSecret(object obj)
    {
        return KeyVaultReference.Parse(obj as string).HasValue;
    }

    /// <summary>
    /// Opens the secret a Key Vault reference points to in the Azure portal, on the page of its
    /// versions. The vault is looked up through the management plane by its name alone - the
    /// secret is shown by the portal, the extension never reads it
    /// </summary>
    /// <param name="obj">the stored value: a Key Vault reference</param>
    private async Task OnOpenKeyVaultSecretAsync(object obj)
    {
        KeyVaultReference? parsed = KeyVaultReference.Parse(obj as string);

        if (!parsed.HasValue)
            return;

        KeyVaultReference reference = parsed.Value;

        if (!_keyVaults.TryGetValue(reference.VaultName, out KeyVaultInfo vault))
        {
            KeyVaultInfo? found;

            try
            {
                found = await _telescopeService.FindKeyVaultAsync(reference.VaultName, SubscriptionArmIds());
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                await ShowWarningInfoBarAsync($"Could not look up the Key Vault '{reference.VaultName}': {LoadFailure.Describe(ex)}");

                return;
            }

            if (!found.HasValue)
            {
                await ShowWarningInfoBarAsync($"Key Vault '{reference.VaultName}' was not found in the subscriptions loaded in the tree.");

                return;
            }

            vault = found.Value;
            _keyVaults[reference.VaultName] = vault;
        }

        try
        {
            // disposing only releases the local process handle, it does not kill the browser
            using var process = Process.Start(new ProcessStartInfo(reference.ToPortalUrl(AzurePortalDomain, vault.ArmId, vault.VaultUri)));
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    private IEnumerable<string> SubscriptionArmIds()
    {
        return ResourceNodes
            .Where(node => node.Type == ResourceNodeType.Subscription && !string.IsNullOrEmpty(node.ArmId))
            .Select(node => node.ArmId);
    }

    /// <summary>
    /// Prepares the view for doing any operation - shows the loader and loading text
    /// </summary>
    private void SetBusy()
    {
        IsBusy = true;
        BusyText = DefaultBusyText;

        SetLoadingStatusTimerEnabled(true);
    }

    /// <summary>
    /// Hides the loader and loading text - should be called right after the operation is completed
    /// </summary>
    private void Free()
    {
        SetLoadingStatusTimerEnabled(false);

        IsBusy = false;
        BusyText = null;
    }

    /// <summary>
    /// Starts/stops the loading progress refresh of the tree status line; the busy state
    /// may be entered from background threads(the loading events), so the timer is always
    /// touched on the dispatcher thread; the first state is painted before the timer starts
    /// </summary>
    private void SetLoadingStatusTimerEnabled(bool enabled)
    {
        if (Application.Current is null)
            return;

        ThreadHelper.JoinableTaskFactory.Run(async () =>
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (enabled)
            {
                if (_isDisposed || _loadingStatusTimer.IsEnabled)
                    return;

                UpdateLoadingStatus();
                _loadingStatusTimer.Start();
            }
            else if (_loadingStatusTimer.IsEnabled)
            {
                _loadingStatusTimer.Stop();
            }
        });
    }

    #region InfoBars

    /// <summary>
    /// Returns <see cref="InfoBarModel"/> that contains warning <paramref name="message"/> to display
    /// </summary>
    /// <param name="message">warning message</param>
    /// <returns></returns>
    private InfoBarModel CreateWarningInfoBar(string message)
    {
        InfoBarModel infoBar = new(
            textSpans: new[]
            {
                new InfoBarTextSpan(message)
            },
            image: KnownMonikers.ApplicationWarning,
            // the close button lets the user dismiss the bar, which raises OnClosed
            // and tears down the advise connection - without it failed loads pile up
            // indistinguishable bars in the tool window
            isCloseButtonVisible: true);

        return infoBar;
    }

    /// <summary>
    /// Displays a warning <paramref name="message"/> based on <see cref="InfoBarModel"/>
    /// </summary>
    /// <param name="message"></param>
    /// <returns></returns>
    private async Task ShowWarningInfoBarAsync(string message)
    {
        if (_isDisposed || ToolWindowPane is null)
            return;

        IVsInfoBarHost host = await ToolWindowPane.GetInfoBarHostAsync();

        await InfoBarService.Instance.ShowInfoBarAsync(host, CreateWarningInfoBar(message));
    }

    #endregion

    #endregion
}

/// <summary>
/// Presents a filter scope suggestion displayed in the empty search state
/// </summary>
internal sealed class ScopeSuggestion
{
    public ScopeSuggestion(string label, FilterBy flags)
    {
        Label = label;
        Flags = flags;
    }

    /// <summary>
    /// User-friendly scope name
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// The filter flag(s) to enable when the suggestion is clicked
    /// </summary>
    public FilterBy Flags { get; }
}
