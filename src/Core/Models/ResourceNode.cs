using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Extensions;
using Cats.Telescope.VsExtension.Core.Utils;
using Cats.Telescope.VsExtension.Mvvm.Commands;
using Microsoft.VisualStudio.Shell;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Cats.Telescope.VsExtension.Core.Models;

/// <summary>
/// Presents a tree node for an Azure Resource
/// </summary>
internal class ResourceNode : ViewModelBase, IClipboardTreeNode
{
    #region Fields

    private Func<Task<IEnumerable<ResourceNode>>> _loadMoreAction;
    private readonly RetryableLoad<string> _dataLoad = new();
    private readonly RetryableLoad<Dictionary<string, string>> _environmentVariablesLoad = new();
    private string _data;
    private Dictionary<string, string> _environmentVariables;
    private string _configurationError;
    private string _environmentVariablesError;
    private ObservableCollection<ResourceNode> _resourceNodes;
    private bool _isLoaded;
    private bool _isVisible;
    private bool _isExpanded;
    private bool _isSelected;
    private bool _isCurrent;
    private FilterMatchViewModel _filterMatches;
    private ResourceNode _parentNode;

    #endregion

    #region Constructors

    public ResourceNode(string id, ResourceNodeType type, Func<Task<IEnumerable<ResourceNode>>> loadMoreAction = null, bool isAutoExpanded = false)
    {
        Id = id;
        Type = type;
        IsAutoExpanded = isAutoExpanded;
        FilterMatches = new();

        _loadMoreAction = loadMoreAction;

        // To make it available for expanding
        if (Type == ResourceNodeType.Subscription)
            ResourceNodes = new ObservableCollection<ResourceNode>()
            {
                new ResourceNode("Loading...", ResourceNodeType.Empty)
            };

        // DS
        // group node should consider if it has some children;
        // the Empty nodes are used as inline loading placeholders, so they stay visible
        IsVisible = Type != ResourceNodeType.GenericResource;

        ExpandCommand = new AsyncRelayCommand(OnExpandAsync);
        RetryCommand = new RelayCommand(_ => true, _ => ParentNode?.RetryLoad());
        RetryDetailsCommand = new AsyncRelayCommand(RetryDetailsAsync, _ => HasDetailLoadError);
    }

    #endregion

    #region Commands

    /// <summary>
    /// Command to perform expanding of the node
    /// </summary>
    public AsyncRelayCommand ExpandCommand { get; }

    /// <summary>
    /// Command to retry the failed loading; used by the error placeholder nodes
    /// </summary>
    public RelayCommand RetryCommand { get; }

    /// <summary>
    /// Retries a failed configuration or app-settings load in the details pane
    /// </summary>
    public AsyncRelayCommand RetryDetailsCommand { get; }

    #endregion

    #region Properties

    /// <summary>
    /// Contains results of filter application to this node
    /// </summary>
    public FilterMatchViewModel FilterMatches
    {
        get => _filterMatches;
        set
        {
            _filterMatches = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Node id(usually it is an azure resource identifier as well)
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Full azure resource manager identifier of the resource, e.g. /subscriptions/../resourcegroups/../providers/../workflows/name
    /// </summary>
    public string ArmId { get; set; }

    /// <summary>
    /// Node data(usually - json of the resource properties); materialized on demand
    /// by <see cref="EnsureDataAsync"/> when a loader is set
    /// </summary>
    public string Data
    {
        get => _data;
        set
        {
            _data = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(IsConfigurationPaneVisible));
        }
    }

    /// <summary>
    /// Loads the node data on demand; used to avoid materializing the configuration
    /// JSON of every app in the tree
    /// </summary>
    public Func<Task<string>> DataLoader
    {
        get => _dataLoad.Loader;
        set => _dataLoad.Loader = value;
    }

    /// <summary>
    /// Link to the resource in Azure Portal
    /// </summary>
    public string LinkToResource { get; set; }

    /// <summary>
    /// Resource tags
    /// </summary>
    public Dictionary<string, string> Tags { get; set; }

    /// <summary>
    /// Resource environment variables (app settings); materialized on demand by
    /// <see cref="EnsureEnvironmentVariablesAsync"/> when a loader is set.
    /// A successful load returns a dictionary. An empty dictionary is a genuine empty bag.
    /// </summary>
    public Dictionary<string, string> EnvironmentVariables
    {
        get => _environmentVariables;
        set
        {
            _environmentVariables = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(IsEnvironmentVariablesPaneVisible));
        }
    }

    /// <summary>
    /// Set when app settings failed to load, so an empty tab is not mistaken for no settings
    /// </summary>
    public string EnvironmentVariablesError
    {
        get => _environmentVariablesError;
        set
        {
            _environmentVariablesError = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(IsEnvironmentVariablesPaneVisible));
            RaisePropertyChanged(nameof(HasDetailLoadError));
            RetryDetailsCommand?.RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// Set when configuration JSON failed to load, so an empty tab is not mistaken for no configuration
    /// </summary>
    public string ConfigurationError
    {
        get => _configurationError;
        set
        {
            _configurationError = value;
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(IsConfigurationPaneVisible));
            RaisePropertyChanged(nameof(HasDetailLoadError));
            RetryDetailsCommand?.RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// True when the details pane has a failed optional load that can be retried
    /// </summary>
    public bool HasDetailLoadError =>
        !string.IsNullOrEmpty(ConfigurationError) || !string.IsNullOrEmpty(EnvironmentVariablesError);

    /// <summary>
    /// Shows the configuration tab for loaded JSON, a completed empty load, or a visible failure
    /// </summary>
    public bool IsConfigurationPaneVisible =>
        !string.IsNullOrEmpty(ConfigurationError) || Data != null || _dataLoad.HasValue;

    /// <summary>
    /// Shows the environment variables tab for loaded settings, a completed empty load, or a visible failure
    /// </summary>
    public bool IsEnvironmentVariablesPaneVisible =>
        !string.IsNullOrEmpty(EnvironmentVariablesError) || EnvironmentVariables != null || _environmentVariablesLoad.HasValue;

    /// <summary>
    /// Loads the environment variables on demand; they cost an extra ARM request per
    /// app, so they are only fetched when the node is selected or a filter needs them
    /// </summary>
    public Func<Task<Dictionary<string, string>>> EnvironmentVariablesLoader
    {
        get => _environmentVariablesLoad.Loader;
        set => _environmentVariablesLoad.Loader = value;
    }

    /// <summary>
    /// Resource type. The value is <see cref="ResourceNodeType"/>
    /// </summary>
    public ResourceNodeType Type { get; }

    /// <summary>
    /// Indicates if the node can contain other nodes, e.g. Subscription, Resource Group etc.
    /// </summary>
    public bool IsContainerNode => Type == ResourceNodeType.Subscription || Type == ResourceNodeType.ResourceGroup;

    /// <summary>
    /// Indicates if the node should be expanded automatically while the parent node is being expanded
    /// </summary>
    public bool IsAutoExpanded { get; }

    /// <summary>
    /// The node which contains this one
    /// </summary>
    public ResourceNode ParentNode
    {
        get => _parentNode;
        set
        {
            _parentNode = value;
            RaisePropertyChanged();

            // rebuild the link considering the parent node link
            LinkToResource = RebuildResourceLink();
        }
    }

    /// <summary>
    /// Idicates if the node should be visible
    /// </summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            _isVisible = value;

            if (!_isVisible)
                IsSelected = false;

            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Indicates if the node is selected
    /// </summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!SelectSelfAndChildren(value))
                return;

            // the checkbox state of every ancestor is derived from its children; raised
            // once here, after the cascade, so each ancestor is read a single time
            for (ResourceNode ancestor = ParentNode; ancestor != null; ancestor = ancestor.ParentNode)
                ancestor.RaisePropertyChanged(nameof(IsChecked));
        }
    }

    /// <summary>
    /// The tree's current item (the blue selection), distinct from the checkbox
    /// <see cref="IsSelected"/> which cascades to children.
    /// </summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value)
                return;

            _isCurrent = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Three-state checkbox value of the node:
    /// for containers it is derived from the children(all selected, none selected or mixed),
    /// for leaves it repeats <see cref="IsSelected"/>
    /// </summary>
    public bool? IsChecked
    {
        get
        {
            if (!IsContainerNode)
                return IsSelected;

            List<ResourceNode> realChildren = ResourceNodes?
                .Where(n => n.Type != ResourceNodeType.Empty && n.Type != ResourceNodeType.Error)
                .ToList();

            if (realChildren is null || realChildren.Count == 0)
                return false;

            if (realChildren.All(n => n.IsChecked == true))
                return true;

            return realChildren.Any(n => n.IsChecked != false) ? null : false;
        }
        set
        {
            if (!value.HasValue)
                return;

            IsSelected = value.Value;
        }
    }

    /// <summary>
    /// Resets the private loading state so the next expand reloads the children
    /// </summary>
    internal void RetryLoad()
    {
        _isLoaded = false;
        ResourceNodes?.Clear();
        ExpandCommand.Execute(null);
    }

    /// <summary>
    /// Indicate if the node is expanded
    /// </summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            _isExpanded = value;
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Child nodes collection
    /// </summary>
    public ObservableCollection<ResourceNode> ResourceNodes
    { 
        get => _resourceNodes;
        set
        {
            _resourceNodes = value;
            RaisePropertyChanged();
        }
    }

    #endregion

    #region Methods

    /// <summary>
    /// Materializes <see cref="Data"/>; concurrent callers share the same load.
    /// A failure or cancellation is not memoized — the loader is restored so the next call retries.
    /// </summary>
    public Task<string> EnsureDataAsync()
        => _dataLoad.EnsureAsync(PublishDataAsync, PublishConfigurationFailureAsync);

    /// <summary>
    /// Materializes <see cref="EnvironmentVariables"/>; concurrent callers share the same load.
    /// A failure or cancellation is not memoized — the loader is restored so the next call retries.
    /// </summary>
    public Task<Dictionary<string, string>> EnsureEnvironmentVariablesAsync()
        => _environmentVariablesLoad.EnsureAsync(PublishEnvironmentVariablesAsync, PublishEnvironmentVariablesFailureAsync);

    /// <summary>
    /// Retries the detail loads that currently show an error in the pane
    /// </summary>
    public async Task RetryDetailsAsync(object parameter)
    {
        if (!string.IsNullOrEmpty(ConfigurationError) || (Data is null && DataLoader != null))
            await EnsureDataAsync().ConfigureAwait(true);

        if (!string.IsNullOrEmpty(EnvironmentVariablesError) || (EnvironmentVariables is null && EnvironmentVariablesLoader != null && !_environmentVariablesLoad.HasValue))
            await EnsureEnvironmentVariablesAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Publishes configuration JSON on the UI thread. Runs outside the load lock, so the
    /// thread switch cannot deadlock against a caller that already holds it.
    /// </summary>
    private async Task PublishDataAsync(string data)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ConfigurationError = null;
        Data = data;
        RaisePropertyChanged(nameof(IsConfigurationPaneVisible));
    }

    /// <summary>
    /// Publishes app settings on the UI thread. Same threading rules as <see cref="PublishDataAsync"/>.
    /// </summary>
    private async Task PublishEnvironmentVariablesAsync(Dictionary<string, string> environmentVariables)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        EnvironmentVariablesError = null;
        EnvironmentVariables = environmentVariables;
        RaisePropertyChanged(nameof(IsEnvironmentVariablesPaneVisible));
    }

    private async Task PublishConfigurationFailureAsync(Exception exception)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ConfigurationError = DescribeDetailFailure(exception);
        RaisePropertyChanged(nameof(IsConfigurationPaneVisible));
    }

    private async Task PublishEnvironmentVariablesFailureAsync(Exception exception)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        EnvironmentVariablesError = DescribeDetailFailure(exception);
        RaisePropertyChanged(nameof(IsEnvironmentVariablesPaneVisible));
    }

    private static string DescribeDetailFailure(Exception exception)
    {
        return exception is DetailLoadException detail
            ? detail.Message
            : LoadFailure.Describe(exception);
    }

    /// <summary>
    /// Handles expanding of the node
    /// </summary>
    /// <param name="parameter">any <see cref="object"/> parameter</param>
    /// <returns></returns>
    public async Task OnExpandAsync(object parameter)
    {
        IsExpanded = true;

        if (_isLoaded)
        {
            return;
        }

        if (ResourceNodes != null)
            ResourceNodes.Clear();
        else
            ResourceNodes = new();

        _isLoaded = true;

        // take the delegate out of the field: its closure captures the Azure SDK resources
        // and the view model, which should not be kept alive once the load has succeeded;
        // on failure it is put back so the retry link keeps working
        Func<Task<IEnumerable<ResourceNode>>> loadMoreAction = _loadMoreAction;
        _loadMoreAction = null;

        if (loadMoreAction != null)
        {
            try
            {
                // show an inline loading indicator while the children are being loaded
                ResourceNodes.Add(new ResourceNode("Loading...", ResourceNodeType.Empty));

                IEnumerable<ResourceNode> children = await loadMoreAction();

                // back to the UI thread to update the nodes collection
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                ResourceNodes.Clear();

                if (children.Any())
                {
                    foreach (ResourceNode node in children)
                    {
                        // set the parent
                        node.ParentNode = this;

                        await ThreadHelper.JoinableTaskFactory.RunAsync(async delegate {
                            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                            ResourceNodes.Add(node);
                        });

                        if(node.IsAutoExpanded)
                            node.ExpandCommand.Execute(this);
                    }

                    if (Type == ResourceNodeType.ResourceGroup)
                    {
                        IsVisible = true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // the loading has been cancelled by the user
                _loadMoreAction = loadMoreAction;

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // a node without children reads as "nothing in here": say the load was
                // cancelled and offer the retry, the same way a failed load does
                AddRetryNode("Loading cancelled. Click to retry");
            }
            catch(Exception ex)
            {
                // replace the loading placeholder with a retryable error node
                _loadMoreAction = loadMoreAction;

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                AddRetryNode("Loading failed. Click to retry");

                ex.LogAsync().Forget();
            }
        }
        else
        {
            //if(Type != ResourceNodeType.LogicApp)
            //    ResourceNodes.Add(new ResourceNode("-No items-", ResourceNodeType.Empty));
        }
    }

    /// <summary>
    /// Replaces the loading placeholder with a retryable error node
    /// </summary>
    private void AddRetryNode(string text)
    {
        ResourceNodes.Clear();

        ResourceNode errorNode = new(text, ResourceNodeType.Error);
        errorNode.ParentNode = this;
        ResourceNodes.Add(errorNode);
    }

    /// <summary>
    /// Child rows for a tree copy. Hidden and collapsed rows stay in this list;
    /// <see cref="ClipboardCopy"/> decides which of them are on screen.
    /// </summary>
    IEnumerable<IClipboardTreeNode> IClipboardTreeNode.Children
    {
        get
        {
            if (ResourceNodes is null)
                yield break;

            foreach (ResourceNode child in ResourceNodes)
                yield return child;
        }
    }

    /// <summary>
    /// Returns all node descendants
    /// </summary>
    /// <returns></returns>
    public IEnumerable<ResourceNode> Descendants(Func<ResourceNode, bool> predicate = null)
    {
        Stack<ResourceNode> nodes = new (new[] { this });
        while (nodes.Any())
        {
            ResourceNode node = nodes.Pop();
            yield return node;
            
            if(node.ResourceNodes != null && node.ResourceNodes.Count > 0)
                foreach (var n in node.ResourceNodes)
                {
                    if (predicate is null)
                        nodes.Push(n);
                    else if (predicate(n))
                        nodes.Push(n);
                }
        }
    }

    /// <summary>
    /// Applies <paramref name="filter"/> to the node and calculates how many matches there are
    /// </summary>
    /// <param name="filter">node filter</param>
    /// <returns></returns>
    public NodeFilterResult MatchesCount(NodeFilter filter)
    {
        return NodeFilterMatcher.MatchesCount(Id, Data, Tags, EnvironmentVariables, filter);
    }

    /// <summary>
    /// Sets <see cref="IsSelected"/> on this node and cascades it to the children.
    /// The children do not notify this node back: <see cref="IsChecked"/> is derived
    /// from the children and costs a walk of the subtree, so it is raised once here,
    /// after the cascade, instead of once per child
    /// </summary>
    /// <returns>false when the value did not change</returns>
    private bool SelectSelfAndChildren(bool value)
    {
        if (_isSelected == value)
            return false;

        _isSelected = value;
        RaisePropertyChanged();

        if (ResourceNodes != null && ResourceNodes.Count > 0)
        {
            foreach (ResourceNode node in ResourceNodes)
                node.SelectSelfAndChildren(value);
        }

        // once, with the children in place: the derived state is read as of now
        RaisePropertyChanged(nameof(IsChecked));
        return true;
    }

    /// <summary>
    /// Builds and returns a link to the resource based on <see cref="ParentNode" /> link
    /// </summary>
    /// <returns></returns>
    private string RebuildResourceLink()
    {
        string link = null;

        // DS
        // A resource link is built based on the parent one
        if (!string.IsNullOrEmpty(ParentNode.LinkToResource))
        {
            if(ParentNode?.Type == ResourceNodeType.ResourceGroup)
            {
                if (Type == ResourceNodeType.LogicApp)
                {
                    link = ParentNode.LinkToResource + "/providers/Microsoft.Logic/workflows/" + Id;
                }
                else if (Type == ResourceNodeType.Function || Type == ResourceNodeType.WebService)
                {
                    link = ParentNode.LinkToResource + "/providers/Microsoft.Web/sites/" + Id;
                }
            }            
            else if (Type == ResourceNodeType.ResourceGroup && ParentNode?.Type == ResourceNodeType.Subscription)
            {
                link = ParentNode.LinkToResource + "/resourcegroups/" + Id;
            }
            else if (Type == ResourceNodeType.DeploymentSlot &&
                     (ParentNode?.Type == ResourceNodeType.Function || ParentNode?.Type == ResourceNodeType.WebService))
            {
                link = ParentNode.LinkToResource + "/slots/" + Id;
            }
        }

        return link;
    }

    #endregion
}