using System;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// Outcome of an optional detail load. <see cref="Value"/> with no <see cref="Error"/>
/// is a genuine empty payload; a failure never looks like an empty bag.
/// </summary>
/// <typeparam name="T">loaded value</typeparam>
internal readonly struct Loaded<T>
{
    public Loaded(T value, string error)
    {
        Value = value;
        Error = error;
    }

    public T Value { get; }

    /// <summary>
    /// Short description of the failure, or null when the load succeeded.
    /// </summary>
    public string Error { get; }

    public bool Failed => Error != null;

    public static Loaded<T> Ok(T value) => new(value, null);

    public static Loaded<T> Fail(string error) => new(default, error ?? "The request failed");
}

/// <summary>
/// Turns an ARM / Azure SDK failure into a short UI string. Status codes are preferred
/// over the raw message so a 403 is visible and a response body cannot leak into the UI.
/// </summary>
internal static class LoadFailure
{
    public static string Describe(Exception exception)
    {
        if (exception is null)
            return "The request failed";

        if (TryGetStatusCode(exception, out int status))
        {
            return status switch
            {
                401 => "Not authenticated (401)",
                403 => "Access denied (403)",
                429 => "Azure throttled the request (429)",
                _ => $"Request failed ({status})"
            };
        }

        if (!string.IsNullOrWhiteSpace(exception.Message))
        {
            string message = exception.Message.Trim();
            return message.Length <= 300 ? message : message.Substring(0, 300);
        }

        return "The request failed";
    }

    /// <summary>
    /// Wraps <paramref name="error"/> so a detail loader can fail without looking like an empty result.
    /// </summary>
    public static Exception AsException(string error) => new DetailLoadException(error);

    private static bool TryGetStatusCode(Exception exception, out int status)
    {
        // Azure.RequestFailedException exposes Status; reading it by name keeps this
        // helper free of an Azure.Core package reference so the filter tests can cover it
        for (Exception current = exception; current != null; current = current.InnerException)
        {
            try
            {
                object value = current.GetType().GetProperty("Status")?.GetValue(current)
                    ?? current.GetType().GetProperty("StatusCode")?.GetValue(current);

                if (value is int code && code > 0)
                {
                    status = code;
                    return true;
                }
            }
            catch
            {
                // fall through to the message-based description
            }
        }

        status = 0;
        return false;
    }
}

/// <summary>
/// Signals that an optional detail load failed with a user-visible reason.
/// </summary>
internal sealed class DetailLoadException : Exception
{
    public DetailLoadException(string message)
        : base(string.IsNullOrWhiteSpace(message) ? "The request failed" : message)
    {
    }
}
