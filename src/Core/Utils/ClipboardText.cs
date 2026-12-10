using System;
using System.Runtime.InteropServices;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// Result of trying to replace the clipboard text.
/// <see cref="Written"/> is false when <c>text</c> was empty or every attempt threw:
/// the clipboard still holds whatever was copied before.
/// </summary>
internal readonly struct ClipboardWriteResult
{
    public ClipboardWriteResult(bool written, ExternalException error)
    {
        Written = written;
        Error = error;
    }

    public bool Written { get; }

    /// <summary>
    /// The last clipboard-busy failure. Null when the text was empty or the write succeeded.
    /// </summary>
    public ExternalException Error { get; }
}

/// <summary>
/// Writes clipboard text.
/// An empty string is not written, so the previous copy stays.
/// <see cref="ExternalException"/> is the locked-clipboard failure (CLIPBRD_E_CANT_OPEN, 0x800401D0).
/// A context menu closing in Visual Studio hits that often. Swallowing it left the previous
/// name or value on the clipboard and looked like the copy had done nothing.
/// </summary>
internal static class ClipboardText
{
    public const int Attempts = 10;

    public const int PauseMilliseconds = 10;

    public static ClipboardWriteResult TryWrite(string text, Action<string> write, int attempts, Action pause)
    {
        if (string.IsNullOrEmpty(text) || write == null || attempts < 1)
            return new ClipboardWriteResult(false, null);

        ExternalException last = null;

        for (int attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                write(text);
                return new ClipboardWriteResult(true, null);
            }
            catch (ExternalException ex)
            {
                last = ex;

                if (attempt == attempts - 1)
                    break;

                if (pause != null)
                    pause();
            }
        }

        return new ClipboardWriteResult(false, last);
    }
}
