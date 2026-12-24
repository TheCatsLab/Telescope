using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Cats.Telescope.VsExtension.Core.Utils;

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
        menu.Opened -= Menu_Opened;

        if (menu.Items is INotifyCollectionChanged items)
            items.CollectionChanged -= MenuItemsChanged;

        if (e.NewValue is true)
        {
            menu.Closed += Menu_Closed;
            menu.Opened += Menu_Opened;

            if (menu.Items is INotifyCollectionChanged itemsNow)
                itemsNow.CollectionChanged += MenuItemsChanged;

            // XAML sets this property before the menu items exist. CollectionChanged
            // hooks the items as they are added. Hook whatever is already there too.
            HookItems(menu);
        }
    }

    private static void MenuItemsChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is null)
            return;

        foreach (object child in e.NewItems)
        {
            if (child is MenuItem menuItem)
                HookItem(menuItem);
        }
    }

    private static void Menu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
            return;

        HookItems(menu);
        StampItems(menu);
    }

    private static void Menu_Closed(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
            return;

        // MenuItem.OnClickImpl raises PreviewClick, which closes the menu, and only
        // then queues the command at DispatcherPriority.Render. Closing raises this
        // event before PopupControlService clears the menu owner. That clear coerces
        // PlacementTarget back to null, and a {Binding} on the item updates to null
        // at DataBind priority, which runs before Render. Copy the row out now.
        // A local CommandParameter is not a binding, so the later clear cannot wipe it.
        StampItems(menu);

        // Render runs before Input, so the command still sees PlacementTarget if
        // anything else reads it. Then drop it: a menu declared in a Style is one
        // shared instance, and a leftover PlacementTarget would root the last item.
        // Do not assign DataContext = null. A local null blocks inheritance the
        // next time this shared menu opens.
        menu.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ReleaseSharedMenu(menu));
    }

    private static void ReleaseSharedMenu(ContextMenu menu)
    {
        if (menu.IsOpen)
            return;

        menu.ClearValue(FrameworkElement.DataContextProperty);
        menu.PlacementTarget = null;

        // The command WPF queued at Render has run by now. A stamped CommandParameter is
        // a local value the close cannot wipe: on the shared tree menu it kept the last
        // right-clicked node, and with it that node's whole subtree, alive until the next
        // copy. The next open stamps the items again.
        foreach (object child in menu.Items)
        {
            if (child is MenuItem menuItem && !string.IsNullOrEmpty(GetMember(menuItem)))
                menuItem.ClearValue(MenuItem.CommandParameterProperty);
        }
    }

    #endregion

    #region Member (Attached DependencyProperty)

    /// <summary>
    /// Which member of the row under the menu to copy: "Key", "Value", or
    /// <see cref="ContextMenuRow.Row"/> for the row itself.
    /// </summary>
    public static readonly DependencyProperty MemberProperty =
        DependencyProperty.RegisterAttached("Member", typeof(string), typeof(ContextMenuBehavior),
            new PropertyMetadata(null));

    public static void SetMember(DependencyObject element, string value)
    {
        element.SetValue(MemberProperty, value);
    }

    public static string GetMember(DependencyObject element)
    {
        return (string)element.GetValue(MemberProperty);
    }

    private static void HookItems(ContextMenu menu)
    {
        foreach (object child in menu.Items)
        {
            if (child is MenuItem menuItem)
                HookItem(menuItem);
        }
    }

    private static void HookItem(MenuItem menuItem)
    {
        menuItem.PreviewMouseLeftButtonUp -= OnPreviewMouseUp;
        menuItem.PreviewMouseRightButtonUp -= OnPreviewMouseUp;
        menuItem.PreviewKeyDown -= OnPreviewKeyDown;
        menuItem.Click -= OnItemClick;

        menuItem.PreviewMouseLeftButtonUp += OnPreviewMouseUp;
        menuItem.PreviewMouseRightButtonUp += OnPreviewMouseUp;
        menuItem.PreviewKeyDown += OnPreviewKeyDown;
        menuItem.Click += OnItemClick;
    }

    private static void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        // Mouse up calls ClickItem, which closes the menu. The target is still set here.
        if (sender is MenuItem menuItem)
            StampFromItem(menuItem);
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Space)
            return;

        if (sender is MenuItem menuItem)
            StampFromItem(menuItem);
    }

    private static void OnItemClick(object sender, RoutedEventArgs e)
    {
        // Runs in the same call as the command, after the menu has closed.
        // PlacementTarget is usually already null; keep the value captured above.
        if (sender is MenuItem menuItem)
            StampFromItem(menuItem);
    }

    private static void StampFromItem(MenuItem menuItem)
    {
        ContextMenu menu = FindMenu(menuItem);
        if (menu is null)
            return;

        StampItem(menuItem, (menu.PlacementTarget as FrameworkElement)?.DataContext);
    }

    private static void StampItems(ContextMenu menu)
    {
        object row = (menu.PlacementTarget as FrameworkElement)?.DataContext;

        foreach (object child in menu.Items)
        {
            if (child is MenuItem menuItem)
                StampItem(menuItem, row);
        }
    }

    private static void StampItem(MenuItem menuItem, object row)
    {
        string member = GetMember(menuItem);
        if (string.IsNullOrEmpty(member))
            return;

        if (!ContextMenuRow.TryCopyParameter(row, member, out object parameter))
            return;

        menuItem.SetValue(MenuItem.CommandParameterProperty, parameter);
    }

    private static ContextMenu FindMenu(MenuItem item)
    {
        DependencyObject current = item;

        while (current != null)
        {
            if (current is ContextMenu menu)
                return menu;

            current = LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    #endregion
}
