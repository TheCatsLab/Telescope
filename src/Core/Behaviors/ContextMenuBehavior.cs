using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Cats.Telescope.VsExtension.Core.Behaviors;

/// <summary>
/// Attached behavior for context menus declared in a <c>Style</c> setter.
/// </summary>
public static class ContextMenuBehavior
{
    #region ClearPlacementTargetOnClose (Attached DependencyProperty)

    public static readonly DependencyProperty ClearPlacementTargetOnCloseProperty =
        DependencyProperty.RegisterAttached("ClearPlacementTargetOnClose", typeof(bool), typeof(ContextMenuBehavior),
            new PropertyMetadata(false, OnClearPlacementTargetOnCloseChanged));

    public static bool GetClearPlacementTargetOnClose(DependencyObject obj)
    {
        return (bool)obj.GetValue(ClearPlacementTargetOnCloseProperty);
    }

    public static void SetClearPlacementTargetOnClose(DependencyObject obj, bool value)
    {
        obj.SetValue(ClearPlacementTargetOnCloseProperty, value);
    }

    private static void OnClearPlacementTargetOnCloseChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ContextMenu menu)
            return;

        // the callback can run more than once for the same instance
        menu.Closed -= Menu_Closed;

        if (e.NewValue is true)
            menu.Closed += Menu_Closed;
    }

    private static void Menu_Closed(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
            return;

        // A ContextMenu declared in a Style setter is a single instance shared by every
        // item the style applies to. WPF stores the item it was opened for in
        // PlacementTarget and never clears it, so the shared menu rooted the last opened
        // item (and its whole subtree) for the lifetime of the tool window.
        //
        // Do not clear it in this handler. MenuItem.OnClickImpl closes the menu from
        // PreviewClick, then runs the command later at DispatcherPriority.Render
        // (InvokeClickAfterRender). Clearing PlacementTarget here drops the inherited
        // data context first, so CommandParameter is null by the time the command
        // runs and the environment value is gone.
        // Render runs before Input, so the command still sees the item.
        menu.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ReleaseSharedMenu(menu));
    }

    private static void ReleaseSharedMenu(ContextMenu menu)
    {
        if (menu.IsOpen)
            return;

        menu.PlacementTarget = null;
        menu.DataContext = null;
    }

    #endregion
}
