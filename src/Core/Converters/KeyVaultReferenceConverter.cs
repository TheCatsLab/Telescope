using Cats.Telescope.VsExtension.Core.Utils;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Cats.Telescope.VsExtension.Core.Converters;

/// <summary>
/// Presents a Key Vault reference stored as an environment variable value through the link to
/// its secret: the caption of the link (parameter "Text"), its tooltip (parameter "ToolTip") or
/// the visibility of the link, which is collapsed for a value that is not a reference
/// </summary>
internal class KeyVaultReferenceConverter : IValueConverter
{
    private const string OpenSecret = "Open the secret in the Azure portal";

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        KeyVaultReference? reference = value is string text ? KeyVaultReference.Parse(text) : null;

        switch ((parameter as string)?.ToUpper(CultureInfo.InvariantCulture))
        {
            case "TEXT":
                // an empty caption: the link itself is collapsed.
                // The whole caption comes from here: a static run next to the bound one in XAML
                // would get a whitespace run between them, and the caption two spaces
                return reference.HasValue ? $"Key Vault: {reference.Value.Destination}" : null;
            case "TOOLTIP":
                if (!reference.HasValue)
                    return null;

                return reference.Value.Version is null
                    ? OpenSecret
                    : $"{OpenSecret}{Environment.NewLine}Pinned version: {reference.Value.Version}";
            default:
                return reference.HasValue ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
