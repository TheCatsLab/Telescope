using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Cats.Telescope.VsExtension.Core.Utils;

namespace Cats.Telescope.VsExtension.Core.Behaviors;

/// <summary>
/// Keyboard copy for a list whose rows are not selectable text.
/// Ctrl+C copies <see cref="Member"/> (the value, including while it is masked).
/// Ctrl+Shift+C copies <see cref="NameMember"/> (the variable or tag name).
/// </summary>
public static class ListRowCopy
{
    public static readonly DependencyProperty MemberProperty =
        DependencyProperty.RegisterAttached("Member", typeof(string), typeof(ListRowCopy),
            new PropertyMetadata(null, OnHookChanged));

    public static readonly DependencyProperty NameMemberProperty =
        DependencyProperty.RegisterAttached("NameMember", typeof(string), typeof(ListRowCopy),
            new PropertyMetadata(null, OnHookChanged));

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

    public static void SetNameMember(DependencyObject element, string value)
    {
        element.SetValue(NameMemberProperty, value);
    }

    public static string GetNameMember(DependencyObject element)
    {
        return (string)element.GetValue(NameMemberProperty);
    }

    public static void SetCommand(DependencyObject element, ICommand value)
    {
        element.SetValue(CommandProperty, value);
    }

    public static ICommand GetCommand(DependencyObject element)
    {
        return (ICommand)element.GetValue(CommandProperty);
    }

    private static void OnHookChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
            return;

        element.PreviewKeyDown -= OnPreviewKeyDown;

        if (GetMember(element) != null || GetNameMember(element) != null)
            element.PreviewKeyDown += OnPreviewKeyDown;
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            return;

        if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
            return;

        if (sender is not ListBox list)
            return;

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        string member = shift ? GetNameMember(list) : GetMember(list);

        if (TryCopyMember(list, member))
            e.Handled = true;
    }

    /// <summary>
    /// Copies <see cref="Member"/> of the selected rows. Ctrl+C.
    /// </summary>
    internal static bool TryCopy(ListBox list)
    {
        return TryCopyMember(list, list is null ? null : GetMember(list));
    }

    /// <summary>
    /// Copies <see cref="NameMember"/> of the selected rows. Ctrl+Shift+C.
    /// </summary>
    internal static bool TryCopyName(ListBox list)
    {
        return TryCopyMember(list, list is null ? null : GetNameMember(list));
    }

    private static bool TryCopyMember(ListBox list, string member)
    {
        if (list is null)
            return false;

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
