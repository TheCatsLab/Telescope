using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.ResourceManager;
using Azure.ResourceManager.AppService;
using Azure.ResourceManager.AppService.Models;
using Azure.ResourceManager.Resources;
using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Models;
using Cats.Telescope.VsExtension.Core.Utils;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Cats.Telescope.VsExtension.Core.Services;

internal class TelescopeService : IDisposable
{
    private readonly ArmClient _armClient;
    private readonly object _sessionSync = new();
    private bool _isDisposed;

    // bounds the ARM fan-out: the tree loads all subscriptions and their resource groups
    // concurrently, so a large tenant would otherwise issue hundreds of simultaneous
    // requests (memory spikes, socket pressure, ARM 429s); the helpers called inside a
    // gated method inherit its slot - they must never be gated themselves, that would
    // deadlock under saturation
    private readonly SemaphoreSlim _armGate = new(8, 16);

    // the app settings fetched for the search scope are cached keyed by the app id -
    // Refresh recreates the nodes and would otherwise re-request every app's settings
    // on the next search; the LRU bounds the entry count and the user-selected retention
    // bounds their lifetime (caching is off by default - the settings often contain
    // secrets), and failed fetches (null) are not cached, so they are retried
    private readonly LruCache<string, Dictionary<string, string>> _settingsCache = new(300);

    // the content cache retention selected in the options popup; guarded by _sessionSync,
    // since the value arrives on the UI thread while the cache is used on worker threads
    private ContentCacheRetention _contentCacheRetention = ContentCacheRetention.DoNotStore;

    // cancels all the loading operations of the current loading session
    private CancellationTokenSource _loadingCancellationTokenSource = new();

    public TelescopeService()
    {
        _armClient = new ArmClient(new DefaultAzureCredential());
    }

    /// <summary>
    /// Cancels all the loading operations that are currently in progress
    /// </summary>
    public void CancelLoading()
    {
        CancellationTokenSource previous;

        lock (_sessionSync)
        {
            if (_isDisposed)
                return;

            previous = _loadingCancellationTokenSource;
            _loadingCancellationTokenSource = new CancellationTokenSource();
        }

        // cancel outside the lock: the linked sources' callbacks run synchronously
        // and must not be able to re-enter the session lock
        previous.Cancel();
        previous.Dispose();
    }

    /// <summary>
    /// Releases the session-wide cancellation source; the service must not be used afterwards
    /// </summary>
    public void Dispose()
    {
        CancellationTokenSource current;

        lock (_sessionSync)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
            current = _loadingCancellationTokenSource;
        }

        current.Cancel();
        current.Dispose();
    }

    /// <summary>
    /// Applies the content cache retention selected in the options popup: "do not store"
    /// empties the cache and stops caching, a time span re-bounds the lifetime of the
    /// cached environment variables (they often contain secrets) right away
    /// </summary>
    public void ApplyContentCacheRetention(ContentCacheRetention retention)
    {
        lock (_sessionSync)
        {
            if (_isDisposed)
                return;

            _contentCacheRetention = retention;
        }

        if (retention == ContentCacheRetention.DoNotStore)
        {
            // the secrets the user has just asked to stop storing must not outlive the change
            _settingsCache.Clear();

            return;
        }

        // the numeric value of the enum is the retention in hours
        _settingsCache.Retention = TimeSpan.FromHours((int)retention);
        _settingsCache.RemoveExpired();
    }

    /// <summary>
    /// Creates a source linked to the session-wide one; the caller owns its lifetime and must
    /// dispose it - the linked registration is a strong reference from the session source,
    /// so a disposed-late linked source would stay rooted by it
    /// </summary>
    private CancellationTokenSource CombineTokens(CancellationToken cancellationToken)
    {
        // the session source is replaced and disposed on cancel, so linking to it is
        // only safe while holding the same lock
        lock (_sessionSync)
        {
            if (_isDisposed)
                return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            return CancellationTokenSource.CreateLinkedTokenSource(_loadingCancellationTokenSource.Token, cancellationToken);
        }
    }

    /// <summary>
    /// Token of the current loading session; deferred loaders (invoked when a node is
    /// selected) must not capture the token of the session that created the node
    /// </summary>
    private CancellationToken SessionToken
    {
        get
        {
            lock (_sessionSync)
            {
                return _isDisposed ? CancellationToken.None : _loadingCancellationTokenSource.Token;
            }
        }
    }

    public event EventHandler<Guid> LoadingStarted;
    public event EventHandler<Guid> LoadingCompleted;

    /// <summary>
    /// Raises <see cref="LoadingStarted"/> without letting a faulty subscriber break the
    /// loading; the pairing <see cref="LoadingCompleted"/> is raised from a finally block
    /// </summary>
    private void RaiseLoadingStarted(Guid actionId)
    {
        try
        {
            LoadingStarted?.Invoke(this, actionId);
        }
        catch
        {
            // the loading itself must go on; an unbalanced id in a subscriber is its own issue
        }
    }

    /// <summary>
    /// Raises <see cref="LoadingCompleted"/> without letting a faulty subscriber mask the
    /// original loading exception
    /// </summary>
    private void RaiseLoadingCompleted(Guid actionId)
    {
        try
        {
            LoadingCompleted?.Invoke(this, actionId);
        }
        catch
        {
        }
    }

    public virtual async Task<IEnumerable<TenantResource>> GetTenantsAsync(CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource sessionLink = CombineTokens(cancellationToken);
        cancellationToken = sessionLink.Token;
        List<TenantResource> tenants = new();
        TenantCollection tenantCollection = _armClient.GetTenants();

        Guid actionId = Guid.NewGuid();

        try
        {
            RaiseLoadingStarted(actionId);

            await _armGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await foreach (TenantResource tenant in tenantCollection.ConfigureAwait(false))
                {
                    tenants.Add(tenant);

                    cancellationToken.ThrowIfCancellationRequested();
                }

                return tenants;
            }
            finally
            {
                _armGate.Release();
            }
        }
        finally
        {
            RaiseLoadingCompleted(actionId);
        }
    }

    public virtual async Task<IEnumerable<SubscriptionResource>> GetSubscriptionsAsync(CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource sessionLink = CombineTokens(cancellationToken);
        cancellationToken = sessionLink.Token;
        List<SubscriptionResource> subscriptions = new();
        SubscriptionCollection subscriptionCollection = _armClient.GetSubscriptions();

        Guid actionId = Guid.NewGuid();

        try
        {
            RaiseLoadingStarted(actionId);

            await _armGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await foreach (SubscriptionResource subscription in subscriptionCollection.ConfigureAwait(false))
                {
                    subscriptions.Add(subscription);

                    cancellationToken.ThrowIfCancellationRequested();
                }

                return subscriptions;
            }
            finally
            {
                _armGate.Release();
            }
        }
        finally
        {
            RaiseLoadingCompleted(actionId);
        }
    }

    public virtual async Task<IEnumerable<ResourceGroupResource>> GetResourceGroupsAsync(SubscriptionResource subscription, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource sessionLink = CombineTokens(cancellationToken);
        cancellationToken = sessionLink.Token;
        List<ResourceGroupResource> groups = new();
        ResourceGroupCollection groupCollection = subscription.GetResourceGroups();

        Guid actionId = Guid.NewGuid();

        try
        {
            RaiseLoadingStarted(actionId);

            await _armGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await foreach (ResourceGroupResource group in groupCollection.ConfigureAwait(false))
                {
                    groups.Add(group);

                    cancellationToken.ThrowIfCancellationRequested();
                }

                return groups;
            }
            finally
            {
                _armGate.Release();
            }
        }
        finally
        {
            RaiseLoadingCompleted(actionId);
        }
    }

    public virtual async Task<IEnumerable<AzureLogicAppInfo>> GetLogicAppsAsync(ResourceGroupResource resourceGroup, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource sessionLink = CombineTokens(cancellationToken);
        cancellationToken = sessionLink.Token;
        AsyncPageable<GenericResource> resources = resourceGroup.GetGenericResourcesAsync(filter: "resourceType eq 'Microsoft.Logic/workflows'", cancellationToken: cancellationToken);
        List<AzureLogicAppInfo> apps = new();

        Guid actionId = Guid.NewGuid();

        try
        {
            RaiseLoadingStarted(actionId);

            await _armGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await foreach (var resource in resources)
                {
                    GenericResource app = await resource.GetAsync();

                    // keep the raw JSON in the deferred loader - a parsed JToken graph costs
                    // several times the string and would sit in every not-yet-inspected node
                    string rawData = app.Data.Properties?.ToString();

                    apps.Add(
                        new AzureLogicAppInfo(app.Data.Name)
                        {
                            ArmId = app.Data.Id?.ToString(),
                            // the formatted JSON is only needed when the node is inspected
                            // Task.Run keeps the parse and the indentation of a large
                            // definition off the UI thread when a node is selected
                            DataLoader = rawData is null
                                ? null
                                : () => Task.Run(() => FormatJson(rawData)),
                            Tags = app.Data.Tags?.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)
                        });

                    cancellationToken.ThrowIfCancellationRequested();
                }

                return apps;
            }
            finally
            {
                _armGate.Release();
            }
        }
        finally
        {
            RaiseLoadingCompleted(actionId);
        }
    }

    public virtual async Task<IEnumerable<WebAppInfo>> GetWebAppsAsync(ResourceGroupResource resourceGroup, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource sessionLink = CombineTokens(cancellationToken);
        cancellationToken = sessionLink.Token;
        AsyncPageable<GenericResource> resources = resourceGroup.GetGenericResourcesAsync(filter: "resourceType eq 'Microsoft.Web/sites'", cancellationToken: cancellationToken);
        List<WebAppInfo> apps = new();

        Guid actionId = Guid.NewGuid();

        try
        {
            RaiseLoadingStarted(actionId);

            await _armGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await foreach (var resource in resources)
                {
                    GenericResource app = await resource.GetAsync();

                    // keep the raw JSON in the deferred loader - a parsed JToken graph costs
                    // several times the string and would sit in every not-yet-inspected node
                    string rawData = app.Data.Properties?.ToString();

                    // kind is a top-level ARM envelope field (functionapp,linux), not a
                    // property inside the site configuration JSON
                    ResourceNodeType nodeType = WebSiteKindClassifier.Classify(app.Data.Kind);

                    // the slots of the app are loaded lazily when the node is expanded;
                    // the closure outlives this loading session, so it passes CancellationToken.None -
                    // capturing the combined token of this load would pin its linked CTS for as long
                    // as the node holds the closure; GetSlotsAsync combines with the session-wide
                    // token itself, so cancelling loadings still works
                    ResourceIdentifier siteId = app.Data.Id;
                    ResourceIdentifier appId = resource.Id;

                    apps.Add(
                        new WebAppInfo(app.Data.Name, nodeType, () => GetSlotsAsync(siteId, CancellationToken.None))
                        {
                            ArmId = app.Data.Id?.ToString(),
                            // configuration and app settings are materialized on demand:
                            // fetching the settings for every app in every resource group
                            // costs one extra ARM request per app during the tree load
                            // Task.Run keeps the parse and the indentation of a large
                            // definition off the UI thread when a node is selected
                            DataLoader = rawData is null
                                ? null
                                : () => Task.Run(() => FormatJson(rawData)),
                            Tags = app.Data.Tags?.ToDictionary(kvp => kvp.Key, kvp => kvp.Value),
                            EnvironmentVariablesLoader = () => GetEnvironmentVariablesOrThrowAsync(appId, SessionToken)
                        });

                    cancellationToken.ThrowIfCancellationRequested();
                }

                return apps;
            }
            finally
            {
                _armGate.Release();
            }
        }
        finally
        {
            RaiseLoadingCompleted(actionId);
        }
    }

    /// <summary>
    /// Returns the environment variables (app settings) of a web app.
    /// A failure is reported and not cached; a successful empty bag is an empty dictionary with no error.
    /// </summary>
    /// <param name="siteId">id of a Microsoft.Web/sites resource</param>
    /// <param name="cancellationToken"></param>
    private async Task<Loaded<Dictionary<string, string>>> GetEnvironmentVariablesAsync(ResourceIdentifier siteId, CancellationToken cancellationToken = default)
    {
        // the session cache serves the search scope without re-requesting settings that
        // were already fetched - including after a Refresh recreated the nodes
        string cacheKey = siteId.ToString();

        // a torn read of an enum field is impossible, and the worst a stale value does
        // is one redundant fetch or one cached entry too many - not worth the session lock
        bool cachingEnabled = _contentCacheRetention != ContentCacheRetention.DoNotStore;

        if (_settingsCache.TryGet(cacheKey, out Dictionary<string, string> cached))
            return Loaded<Dictionary<string, string>>.Ok(cached);

        // this overload serves the deferred loader of a selected node - it runs outside
        // any other gated method, so it takes its own slot; the slot-based overload below
        // is only called from gated GetSlotsAsync and must not gate again
        await _armGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WebSiteResource site = _armClient.GetWebSiteResource(siteId);

            Loaded<Dictionary<string, string>> settings = await FetchEnvironmentVariablesAsync(() => site.GetApplicationSettingsAsync(cancellationToken)).ConfigureAwait(false);

            // failures are not cached, so the next pass retries; the retention policy gates
            // whether a successful bag is stored at all
            if (!settings.Failed && settings.Value != null && cachingEnabled)
                _settingsCache.Set(cacheKey, settings.Value);

            return settings;
        }
        finally
        {
            _armGate.Release();
        }
    }

    /// <summary>
    /// Detail-loader entry point: unwraps <see cref="Loaded{T}"/> so a 403 becomes a
    /// <see cref="DetailLoadException"/> instead of a silent empty bag.
    /// </summary>
    private async Task<Dictionary<string, string>> GetEnvironmentVariablesOrThrowAsync(ResourceIdentifier siteId, CancellationToken cancellationToken)
    {
        Loaded<Dictionary<string, string>> loaded = await GetEnvironmentVariablesAsync(siteId, cancellationToken).ConfigureAwait(false);
        return UnwrapOrThrow(loaded);
    }

    /// <summary>
    /// Returns the environment variables (app settings) of a web app deployment slot.
    /// </summary>
    /// <param name="slot">the slot resource</param>
    /// <param name="cancellationToken"></param>
    private Task<Loaded<Dictionary<string, string>>> GetEnvironmentVariablesAsync(WebSiteSlotResource slot, CancellationToken cancellationToken = default)
    {
        return FetchEnvironmentVariablesAsync(() => slot.GetApplicationSettingsSlotAsync(cancellationToken));
    }

    private async Task<Dictionary<string, string>> GetEnvironmentVariablesOrThrowAsync(WebSiteSlotResource slot, CancellationToken cancellationToken)
    {
        Loaded<Dictionary<string, string>> loaded = await GetEnvironmentVariablesAsync(slot, cancellationToken).ConfigureAwait(false);
        return UnwrapOrThrow(loaded);
    }

    /// <summary>
    /// Fetches the environment variables (app settings) using the passed <paramref name="fetch"/> delegate.
    /// Cancellation still propagates. Any other failure becomes a loaded error.
    /// </summary>
    private static async Task<Loaded<Dictionary<string, string>>> FetchEnvironmentVariablesAsync(Func<Task<Response<AppServiceConfigurationDictionary>>> fetch)
    {
        try
        {
            Response<AppServiceConfigurationDictionary> appSettings = await fetch().ConfigureAwait(false);

            // a missing properties bag is a genuine empty result - never a load failure
            Dictionary<string, string> settings = appSettings?.Value?.Properties is { } properties
                ? properties.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)
                : new Dictionary<string, string>();

            return Loaded<Dictionary<string, string>>.Ok(settings);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Loaded<Dictionary<string, string>>.Fail(LoadFailure.Describe(ex));
        }
    }

    private static T UnwrapOrThrow<T>(Loaded<T> loaded)
    {
        if (loaded.Failed)
            throw LoadFailure.AsException(loaded.Error);

        return loaded.Value;
    }

    /// <summary>
    /// Returns the deployment slots of a web app; throws if they cannot be listed(the node shows a retry link)
    /// </summary>
    /// <param name="siteId">id of a Microsoft.Web/sites resource</param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public virtual async Task<IEnumerable<ResourceNode>> GetSlotsAsync(ResourceIdentifier siteId, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource sessionLink = CombineTokens(cancellationToken);
        cancellationToken = sessionLink.Token;

        // the list is allocated lazily - apps without slots(the common case) skip the allocation entirely
        List<DeploymentSlotInfo> slots = null;

        Guid actionId = Guid.NewGuid();

        try
        {
            RaiseLoadingStarted(actionId);

            await _armGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                WebSiteResource site = _armClient.GetWebSiteResource(siteId);

                WebSiteSlotCollection slotCollection = site.GetWebSiteSlots();

                await foreach (WebSiteSlotResource slot in slotCollection.GetAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    // the slot resource name is composite("sitename/slotname"), the display name is its last segment
                    string slotName = slot.Data?.Id?.Name ?? slot.Data?.Name?.Split('/').Last() ?? "unknown";

                    Loaded<Dictionary<string, string>> environmentVariables = await GetEnvironmentVariablesAsync(slot, cancellationToken).ConfigureAwait(false);
                    Loaded<string> configuration = await GetSlotConfigJsonAsync(slot, cancellationToken).ConfigureAwait(false);

                    slots ??= new List<DeploymentSlotInfo>();

                    DeploymentSlotInfo slotInfo = new(slotName)
                    {
                        ArmId = slot.Data?.Id?.ToString(),
                        Tags = slot.Data?.Tags?.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)
                    };

                    // WebSiteSlotResource is captured only for a retry loader after a failure;
                    // a successful load keeps neither the SDK handle nor a settings error
                    if (environmentVariables.Failed)
                    {
                        slotInfo.EnvironmentVariablesError = environmentVariables.Error;
                        WebSiteSlotResource slotForRetry = slot;
                        slotInfo.EnvironmentVariablesLoader = () => GetEnvironmentVariablesOrThrowAsync(slotForRetry, CancellationToken.None);
                    }
                    else
                    {
                        slotInfo.EnvironmentVariables = environmentVariables.Value;
                    }

                    // a failed slot configuration stays an error with Retry, even when
                    // app settings loaded as a dictionary (empty or not)
                    SlotConfigurationPane configurationPane = SlotConfiguration.Present(
                        configuration,
                        GetEnvironmentVariablesJson(environmentVariables.Value));

                    if (configurationPane.ShowsErrorWithRetry)
                    {
                        slotInfo.ConfigurationError = configurationPane.Error;
                        WebSiteSlotResource slotForRetry = slot;
                        slotInfo.DataLoader = () => GetSlotConfigJsonOrThrowAsync(slotForRetry, CancellationToken.None);
                    }
                    else
                    {
                        slotInfo.Data = configurationPane.Data;
                    }

                    slots.Add(slotInfo);

                    cancellationToken.ThrowIfCancellationRequested();
                }

                return slots ?? Enumerable.Empty<DeploymentSlotInfo>();
            }
            finally
            {
                _armGate.Release();
            }
        }
        finally
        {
            RaiseLoadingCompleted(actionId);
        }
    }

    /// <summary>
    /// The Key Vault vault with the given name in one of the subscriptions, or null when none of
    /// them holds it; throws when no subscription could be asked at all.
    /// Only the vault is asked for - the secrets of a vault are never requested
    /// </summary>
    /// <param name="vaultName">name of the vault, unique in Azure</param>
    /// <param name="subscriptionIds">ARM ids of the subscriptions to look in ("/subscriptions/...")</param>
    /// <param name="cancellationToken"></param>
    public virtual async Task<KeyVaultInfo?> FindKeyVaultAsync(string vaultName, IEnumerable<string> subscriptionIds, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(vaultName))
            return null;

        using CancellationTokenSource sessionLink = CombineTokens(cancellationToken);
        CancellationToken token = sessionLink.Token;

        // the subscriptions are asked in parallel - the vault can sit in any of them, and a
        // sequential walk would wait for every empty one - the gate bounds the requests
        int listed = 0;
        Exception firstFailure = null;

        Task<KeyVaultInfo>[] lookups = subscriptionIds
            .Select(async subscriptionId =>
            {
                try
                {
                    KeyVaultInfo vault = await FindKeyVaultInSubscriptionAsync(vaultName, subscriptionId, token).ConfigureAwait(false);

                    Interlocked.Increment(ref listed);

                    return vault;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // a subscription that cannot be listed is skipped as long as another one answers
                    Interlocked.CompareExchange(ref firstFailure, ex, null);

                    return default;
                }
            })
            .ToArray();

        // a subscription without the vault answers with an empty ArmId
        KeyVaultInfo found = (await Task.WhenAll(lookups).ConfigureAwait(false)).FirstOrDefault(vault => vault.ArmId is not null);

        if (found.ArmId is null && listed == 0 && firstFailure is not null)
            ExceptionDispatchInfo.Capture(firstFailure).Throw();

        return found.ArmId is null ? null : found;
    }

    /// <summary>
    /// The vault of the given name in a subscription, or an empty <see cref="KeyVaultInfo.ArmId" />
    /// when it holds none
    /// </summary>
    private async Task<KeyVaultInfo> FindKeyVaultInSubscriptionAsync(string vaultName, string subscriptionId, CancellationToken cancellationToken)
    {
        // the type is the filter and the name is matched here: ARM documents `name` for eq, but
        // not together with resourceType, and a subscription holds a handful of vaults at most
        AsyncPageable<GenericResource> vaults = _armClient
            .GetSubscriptionResource(new ResourceIdentifier(subscriptionId))
            .GetGenericResourcesAsync(filter: "resourceType eq 'Microsoft.KeyVault/vaults'", cancellationToken: cancellationToken);

        await _armGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await foreach (GenericResource vault in vaults.ConfigureAwait(false))
            {
                if (string.Equals(vault.Data.Name, vaultName, StringComparison.OrdinalIgnoreCase))
                    return DescribeVault(vault.Data, vaultName);

                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            _armGate.Release();
        }

        return default;
    }

    /// <summary>
    /// The vault with its data plane address, which the portal needs to point at a secret; when
    /// the management plane did not return the address, it is rebuilt from the name
    /// </summary>
    private static KeyVaultInfo DescribeVault(GenericResourceData vault, string vaultName)
    {
        string vaultUri = null;

        try
        {
            vaultUri = vault.Properties is null ? null : JObject.Parse(vault.Properties.ToString())["vaultUri"]?.ToString();
        }
        catch (Newtonsoft.Json.JsonException)
        {
            // an address the management plane did not deliver is rebuilt from the name below
        }

        return new KeyVaultInfo(vault.Id.ToString(), vaultUri ?? $"https://{vaultName}.vault.azure.net/");
    }

    /// <summary>
    /// Formats a raw JSON string as indented; used by the deferred data loaders,
    /// which keep only the raw string until the node is inspected
    /// </summary>
    private static string FormatJson(string raw)
    {
        return JValue.Parse(raw).ToString(Newtonsoft.Json.Formatting.Indented);
    }

    /// <summary>
    /// Returns the environment variables serialized as an indented JSON string.
    /// Used when a successful slot-configuration load has no payload.
    /// </summary>
    private static string GetEnvironmentVariablesJson(Dictionary<string, string> environmentVariables)
    {
        return environmentVariables is null
            ? null
            : JToken.FromObject(environmentVariables).ToString(Newtonsoft.Json.Formatting.Indented);
    }

    /// <summary>
    /// Returns the slot configuration serialized as an indented JSON string.
    /// A missing configuration is a successful null. Cancellation propagates.
    /// Any other failure is <see cref="Loaded{T}.Fail"/> with a short message such as "Access denied (403)".
    /// </summary>
    private static Task<Loaded<string>> GetSlotConfigJsonAsync(WebSiteSlotResource slot, CancellationToken cancellationToken)
    {
        return SlotConfiguration.CaptureAsync(async () =>
        {
            // the SDK exposes only the sync variant - it runs off the UI thread here
            WebSiteSlotConfigResource config = await Task.Run(() => slot.GetWebSiteSlotConfig(), cancellationToken).ConfigureAwait(false);

            return config.HasData && config.Data is not null
                ? JToken.FromObject(config.Data).ToString(Newtonsoft.Json.Formatting.Indented)
                : null;
        });
    }

    private static async Task<string> GetSlotConfigJsonOrThrowAsync(WebSiteSlotResource slot, CancellationToken cancellationToken)
    {
        Loaded<string> loaded = await GetSlotConfigJsonAsync(slot, cancellationToken).ConfigureAwait(false);
        return UnwrapOrThrow(loaded);
    }
}
