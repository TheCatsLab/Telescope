using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Cats.Telescope.VsExtension.Core.Utils;

namespace Cats.Telescope.VsExtension.Core.Behaviors;

/// <summary>
/// Ctrl+C on a list copies <see cref="Member"/> of the selected rows.
/// The environment and tag lists have no text selection; the value shown on
/// screen is often the masked bullets, and the real string is on the row.
/// </summary>
public static class ListRowCopy
{
    public static readonly DependencyProperty MemberProperty =
        DependencyProperty.RegisterAttached("Member", typeof(string), typeof(ListRowCopy),
            new PropertyMetadata(null, OnMemberChanged));

    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.RegisterAttached("Command", typeof(ICommand), typeof(ListRowCopy),
            new PropertyMetadata(null));

    public static void SetMember(DependencyObject element, string value)
    {
        element.SetValue(MemberProperty, value);
    }

    public static string GetMember(DependencyObject element)
    {
        return (string)element.GetValue(MemberProperty);
    }

    public static void SetCommand(DependencyObject element, ICommand value)
    {
        element.SetValue(CommandProperty, value);
    }

    public static ICommand GetCommand(DependencyObject element)
    {
        return (ICommand)element.GetValue(CommandProperty);
    }

    private static void OnMemberChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
            return;

        element.PreviewKeyDown -= OnPreviewKeyDown;

        if (e.NewValue is string)
            element.PreviewKeyDown += OnPreviewKeyDown;
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            return;

        if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
            return;

        if (sender is ListBox list && TryCopy(list))
            e.Handled = true;
    }

    /// <summary>
    /// Copies the selected rows through the attached command. Returns false when
    /// there is nothing to copy, so the key is left for whoever else handles it.
    /// </summary>
    internal static bool TryCopy(ListBox list)
    {
        if (list is null)
            return false;

        string member = GetMember(list);
        ICommand command = GetCommand(list);

        if (command is null || string.IsNullOrEmpty(member))
            return false;

        string text = ContextMenuRow.JoinMembers(list.SelectedItems, member);

        if (text is null || !command.CanExecute(text))
            return false;

        command.Execute(text);
        return true;
    }
}
