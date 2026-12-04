using System;
using System.Threading.Tasks;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// What the Configuration tab shows for one deployment slot.
/// A non-null <see cref="Error"/> is the message next to the Retry link.
/// </summary>
internal readonly struct SlotConfigurationPane
{
    public SlotConfigurationPane(string data, string error)
    {
        Data = data;
        Error = error;
    }

    public string Data { get; }

    public string Error { get; }

    /// <summary>
    /// True when the tab shows <see cref="Error"/> and Retry.
    /// </summary>
    public bool ShowsErrorWithRetry => Error != null;
}

/// <summary>
/// Slot configuration loads and how they appear in the Configuration tab.
/// </summary>
internal static class SlotConfiguration
{
    /// <summary>
    /// Chooses the Configuration tab for a slot.
    /// A failed configuration load is an error with Retry. App-settings JSON,
    /// including the JSON of an empty dictionary, is left off that tab.
    /// A successful configuration is shown as-is. A successful null falls back
    /// to <paramref name="settingsJson"/> when that string is present.
    /// </summary>
    public static SlotConfigurationPane Present(Loaded<string> configuration, string settingsJson)
    {
        if (configuration.Failed)
            return new SlotConfigurationPane(null, configuration.Error);

        return new SlotConfigurationPane(configuration.Value ?? settingsJson, null);
    }

    /// <summary>
    /// Runs <paramref name="fetch"/>. Cancellation still propagates. Any other
    /// failure becomes <see cref="Loaded{T}.Fail"/> with a short user-visible message,
    /// the same way app settings are loaded.
    /// </summary>
    public static async Task<Loaded<T>> CaptureAsync<T>(Func<Task<T>> fetch)
    {
        try
        {
            return Loaded<T>.Ok(await fetch().ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Loaded<T>.Fail(LoadFailure.Describe(ex));
        }
    }
}
