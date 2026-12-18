using System;
using System.Threading.Tasks;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// Shares one in-flight load among callers and remembers a successful result,
/// including a successful null. A failure or cancellation drops that memoized task
/// and restores the loader, so the next <see cref="EnsureAsync"/> retries instead of
/// returning the failed result forever.
/// </summary>
/// <typeparam name="T">loaded value</typeparam>
internal sealed class RetryableLoad<T>
{
    private readonly object _sync = new();
    private Func<Task<T>> _loader;
    private Task<T> _task;
    private bool _hasValue;
    private T _value;

    public RetryableLoad(Func<Task<T>> loader = null)
    {
        _loader = loader;
    }

    /// <summary>
    /// The deferred loader. Cleared while a load is in flight so its closure can be
    /// dropped after success; restored when that load fails or is cancelled.
    /// </summary>
    public Func<Task<T>> Loader
    {
        get
        {
            lock (_sync)
                return _loader;
        }
        set
        {
            lock (_sync)
                _loader = value;
        }
    }

    /// <summary>
    /// True after a load has completed without throwing. A null <see cref="Value"/> is still a result.
    /// </summary>
    public bool HasValue
    {
        get
        {
            lock (_sync)
                return _hasValue;
        }
    }

    public T Value
    {
        get
        {
            lock (_sync)
                return _value;
        }
    }

    /// <summary>
    /// Returns the memoized value or runs <see cref="Loader"/> once for every concurrent caller.
    /// <paramref name="publish"/> runs once, after a successful load and before the result is
    /// memoized, so waiters do not observe the value until it has been published.
    /// <paramref name="onFailure"/> runs when the load throws (except cancellation): the failure
    /// is not memoized, the loader is restored, and the next call retries.
    /// Neither callback must block on <see cref="EnsureAsync"/> of the same instance.
    /// </summary>
    public Task<T> EnsureAsync(Func<T, Task> publish = null, Func<Exception, Task> onFailure = null)
    {
        lock (_sync)
        {
            if (_hasValue)
                return Task.FromResult(_value);

            // assign before the load can publish: a reentrant Ensure from publish joins this task
            // instead of starting a second load. The async method yields before it takes the lock again.
            return _task ??= LoadAsync(publish, onFailure);
        }
    }

    private async Task<T> LoadAsync(Func<T, Task> publish, Func<Exception, Task> onFailure)
    {
        // yield so the caller can publish _task before this method touches the lock or the loader
        await Task.Yield();

        Func<Task<T>> loader;

        lock (_sync)
        {
            loader = _loader;
            _loader = null;
        }

        try
        {
            T value = loader != null
                ? await loader().ConfigureAwait(false)
                : default;

            if (publish != null)
                await publish(value).ConfigureAwait(false);

            lock (_sync)
            {
                _value = value;
                _hasValue = true;
                // drop the state machine so the loader closure is not kept for the node's lifetime
                _task = null;
            }

            return value;
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _hasValue = false;
                _value = default;
                _loader ??= loader;
                _task = null;
            }

            // cancellation is not "no settings" and not a user-visible load error
            return default;
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                _hasValue = false;
                _value = default;
                // keep a loader installed while this one was in flight
                _loader ??= loader;
                _task = null;
            }

            if (onFailure != null)
                await onFailure(ex).ConfigureAwait(false);

            return default;
        }
    }
}
