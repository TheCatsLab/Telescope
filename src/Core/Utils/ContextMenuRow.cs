using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// Reads one field off the row a context menu was opened on.
/// The menu item's own binding does not survive the menu closing, so the copy
/// command is given this value directly.
/// </summary>
internal static class ContextMenuRow
{
    /// <summary>
    /// The row itself. Used when the command wants the whole node, not one field.
    /// </summary>
    public const string Row = "Row";

    /// <summary>
    /// Reads <paramref name="member"/> from <paramref name="row"/>.
    /// <see cref="Row"/> returns the row. A missing row or member returns false
    /// and leaves <paramref name="parameter"/> null, so a later read can keep
    /// a value captured while the menu was still open.
    /// </summary>
    public static bool TryCopyParameter(object row, string member, out object parameter)
    {
        parameter = null;

        if (row is null || string.IsNullOrEmpty(member))
            return false;

        if (member == Row)
        {
            parameter = row;
            return true;
        }

        // A non-generic dictionary (and some WPF views of Dictionary) yield DictionaryEntry.
        // KeyValuePair`2 has the same property names and is handled by reflection below.
        if (row is DictionaryEntry entry)
        {
            if (member == "Key")
            {
                parameter = entry.Key?.ToString() ?? string.Empty;
                return true;
            }

            if (member == "Value")
            {
                parameter = entry.Value?.ToString() ?? string.Empty;
                return true;
            }

            return false;
        }

        PropertyInfo property = row.GetType().GetProperty(member, BindingFlags.Instance | BindingFlags.Public);
        if (property is null)
            return false;

        parameter = property.GetValue(row)?.ToString() ?? string.Empty;
        return true;
    }

    /// <summary>
    /// The selected rows' <paramref name="member"/> values, one per line.
    /// Returns null when nothing selected has that member.
    /// </summary>
    public static string JoinMembers(IEnumerable rows, string member)
    {
        if (rows is null || string.IsNullOrEmpty(member))
            return null;

        var lines = new List<string>();

        foreach (object row in rows)
        {
            if (TryCopyParameter(row, member, out object parameter) && parameter is string text)
                lines.Add(text);
        }

        return lines.Count == 0 ? null : string.Join(System.Environment.NewLine, lines);
    }
}
