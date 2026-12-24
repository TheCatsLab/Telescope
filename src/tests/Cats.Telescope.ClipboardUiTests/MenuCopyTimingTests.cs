using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Cats.Telescope.VsExtension.Core.Behaviors;
using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Utils;
using Xunit;

namespace Cats.Telescope.ClipboardUiTests;

/// <summary>
/// The environment "Copy value" item binds CommandParameter to the row.
/// WPF closes the menu before the command: PopupControlService drops the menu
/// owner during PreviewClick, the binding updates to null at DataBind priority,
/// and the command only runs afterwards at Render. These tests drive that order.
/// </summary>
public class MenuCopyTimingTests
{
    [Fact]
    public void InheritedNameBinding_IsNullByTheTimeTheCommandRuns()
    {
        Sta.Run(() =>
        {
            var row = new KeyValuePair<string, string>("API_TOKEN", "secret-value");
            var item = new MenuItem { Header = "Copy name", DataContext = row };
            item.SetBinding(MenuItem.CommandParameterProperty, new Binding("Key"));
            UpdateBinding(item);
            Assert.Equal("API_TOKEN", item.CommandParameter);

            // The menu close drops the row before the command runs at Render.
            item.DataContext = null;
            UpdateBinding(item);

            Assert.Null(item.CommandParameter);
            ClipboardCopyPlan plan = ClipboardCopy.Plan(item.CommandParameter, new IClipboardTreeNode[] { new CheckedSlot() }, "app-id", "{ }");
            Assert.Equal(ClipboardCopyKind.None, plan.Kind);
            Assert.Equal(string.Empty, plan.Text);
        });
    }

    [Fact]
    public void InheritedValueBinding_IsNullByTheTimeTheCommandRuns()
    {
        Sta.Run(() =>
        {
            var row = new KeyValuePair<string, string>("API_TOKEN", "secret-value");
            var target = new ContentControl { DataContext = row };
            var menu = new ContextMenu { PlacementTarget = target, DataContext = row };
            var item = new MenuItem { Header = "Copy value", DataContext = row };
            item.SetBinding(MenuItem.CommandParameterProperty, new Binding("Value"));
            menu.Items.Add(item);
            UpdateBinding(item);
            Assert.Equal("secret-value", item.CommandParameter);

            // What the close does before Render: the inherited row is gone.
            menu.DataContext = null;
            item.DataContext = null;
            menu.PlacementTarget = null;
            UpdateBinding(item);

            Assert.Null(item.CommandParameter);

            ClipboardCopyPlan plan = ClipboardCopy.Plan(item.CommandParameter, new IClipboardTreeNode[] { new CheckedSlot() }, "app", "{ }");
            Assert.Equal(ClipboardCopyKind.None, plan.Kind);
            Assert.Equal(string.Empty, plan.Text);
        });
    }

    [Fact]
    public void PlacementTargetBinding_IsAlsoNullOnceTheMenuTargetIsCleared()
    {
        Sta.Run(() =>
        {
            var row = new KeyValuePair<string, string>("API_TOKEN", "secret-value");
            var target = new ContentControl { DataContext = row };
            var menu = new ContextMenu { PlacementTarget = target };
            var item = new MenuItem { Header = "Copy value" };
            menu.Items.Add(item);
            item.SetBinding(
                MenuItem.CommandParameterProperty,
                new Binding("PlacementTarget.DataContext.Value") { Source = menu });
            UpdateBinding(item);
            Assert.Equal("secret-value", item.CommandParameter);

            menu.PlacementTarget = null;
            UpdateBinding(item);

            Assert.Null(item.CommandParameter);
        });
    }

    [Fact]
    public void ClosedMenu_KeepsTheStampedValueForTheRenderCommand()
    {
        Sta.Run(() =>
        {
            string clipboard = null;
            var command = new RecordingCommand(parameter =>
            {
                clipboard = ClipboardCopy.Plan(parameter, new IClipboardTreeNode[] { new CheckedSlot() }, "app", "{ }").Text;
            });

            MenuItem item = CreateCopyValueItem(command, out ContextMenu menu, out ContentControl target);

            // XAML order: the behavior is set before the items exist, then the item is added.
            menu.Items.Add(item);
            menu.PlacementTarget = target;

            // Service-shaped close: our handler runs first and stamps, then the target is dropped
            // still inside PreviewClick, and only then the command is queued at Render.
            menu.Closed += (_, _) =>
            {
                menu.PlacementTarget = null;
                menu.DataContext = null;
            };

            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent, menu));

            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                command.Execute(item.CommandParameter);
            }));

            Pump(DispatcherPriority.ApplicationIdle);

            Assert.Equal("secret-value" + Environment.NewLine, clipboard);
            Assert.DoesNotContain("staging", clipboard);
            Assert.Null(menu.PlacementTarget);
            Assert.Equal(DependencyProperty.UnsetValue, menu.ReadLocalValue(FrameworkElement.DataContextProperty));
            // the stamped secret does not outlive the command that needed it
            Assert.Null(item.CommandParameter);
        });
    }

    [Fact]
    public void ClosedMenu_KeepsTheStampedNameForTheRenderCommand()
    {
        Sta.Run(() =>
        {
            string clipboard = null;
            var command = new RecordingCommand(parameter =>
            {
                clipboard = ClipboardCopy.Plan(parameter, new IClipboardTreeNode[] { new CheckedSlot() }, "app-id", "{ }").Text;
            });

            var row = new KeyValuePair<string, string>("API_TOKEN", "secret-value");
            var target = new ContentControl { DataContext = row };
            var menu = new ContextMenu();
            ContextMenuBehavior.SetClearPlacementTargetOnClose(menu, true);

            var nameItem = new MenuItem { Header = "Copy name", Command = command };
            nameItem.SetBinding(MenuItem.CommandParameterProperty, new Binding("Key"));
            ContextMenuBehavior.SetMember(nameItem, "Key");

            var valueItem = new MenuItem { Header = "Copy value", Command = command };
            valueItem.SetBinding(MenuItem.CommandParameterProperty, new Binding("Value"));
            ContextMenuBehavior.SetMember(valueItem, "Value");

            menu.Items.Add(nameItem);
            menu.Items.Add(valueItem);
            menu.PlacementTarget = target;
            menu.Closed += (_, _) =>
            {
                menu.PlacementTarget = null;
                menu.DataContext = null;
            };

            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent, menu));

            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                nameItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, nameItem));
                command.Execute(nameItem.CommandParameter);
            }));

            Pump(DispatcherPriority.ApplicationIdle);

            Assert.Equal("API_TOKEN" + Environment.NewLine, clipboard);
            Assert.DoesNotContain("secret-value", clipboard);
            Assert.DoesNotContain("app-id", clipboard);
            Assert.DoesNotContain("staging", clipboard);

            // The stamp only bridges the close and the Render command: after that the
            // shared menu must not keep the copied values (or the tree node) alive.
            Assert.Null(nameItem.CommandParameter);
            Assert.Null(valueItem.CommandParameter);
        });
    }

    [Fact]
    public void ClosedMenu_HandsTheTreeNodeToTheCommand_ThenReleasesIt()
    {
        Sta.Run(() =>
        {
            object received = null;
            var command = new RecordingCommand(parameter => received = parameter);

            var row = new TreeRow();
            var target = new ContentControl { DataContext = row };
            var menu = new ContextMenu();
            ContextMenuBehavior.SetClearPlacementTargetOnClose(menu, true);
            var item = new MenuItem { Header = "Copy name", Command = command };
            item.SetBinding(MenuItem.CommandParameterProperty, new Binding());
            ContextMenuBehavior.SetMember(item, ContextMenuRow.Row);
            menu.Items.Add(item);
            menu.PlacementTarget = target;
            menu.Closed += (_, _) =>
            {
                menu.PlacementTarget = null;
                menu.DataContext = null;
            };

            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent, menu));

            // WPF raises Click at Render: the node is still stamped for the command,
            // and the release queued at Input has not run yet
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                command.Execute(item.CommandParameter);
            }));

            Pump(DispatcherPriority.Render);

            Assert.Same(row, received);
            Assert.Same(row, item.CommandParameter);

            // Input: the shared menu lets the node go
            Pump(DispatcherPriority.ApplicationIdle);

            Assert.Null(item.CommandParameter);
        });
    }

    [Fact]
    public void RealMenuClick_CopiesTheSecretAfterTheMenuCloses()
    {
        Sta.Run(() =>
        {
            string clipboard = null;
            var command = new RecordingCommand(parameter =>
            {
                clipboard = ClipboardCopy.Plan(parameter, new IClipboardTreeNode[] { new CheckedSlot() }, "app", "{ }").Text;
            });

            var list = new ListView
            {
                ItemsSource = new Dictionary<string, string> { ["API_TOKEN"] = "secret-value" }
            };

            var menu = new ContextMenu();
            ContextMenuBehavior.SetClearPlacementTargetOnClose(menu, true);
            var item = new MenuItem { Header = "Copy value", Command = command };
            item.SetBinding(MenuItem.CommandParameterProperty, new Binding("Value"));
            ContextMenuBehavior.SetMember(item, "Value");
            menu.Items.Add(item);

            // Runs after the behavior's Closed handler: PlacementTarget is gone before Render,
            // which is what PopupControlService does by clearing the menu owner.
            menu.Closed += (_, _) =>
            {
                menu.DataContext = null;
            };

            var style = new Style(typeof(ListViewItem));
            style.Setters.Add(new Setter(FrameworkElement.ContextMenuProperty, menu));
            list.ItemContainerStyle = style;

            var window = new Window
            {
                Content = list,
                Width = 320,
                Height = 200,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                window.Show();
                list.UpdateLayout();

                var container = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.NotNull(container);

                ClickCopy(menu, container);
                Assert.Equal("secret-value" + Environment.NewLine, clipboard);

                // The previous fix wrote a local null DataContext on close, which made the
                // next copy bind to nothing. A second click still has to return the secret.
                menu.DataContext = null;
                clipboard = null;
                ClickCopy(menu, container);
                Assert.Equal("secret-value" + Environment.NewLine, clipboard);
                Assert.DoesNotContain("staging", clipboard);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void RealMenuClick_CopiesTheNameAfterTheMenuCloses()
    {
        Sta.Run(() =>
        {
            string clipboard = null;
            var command = new RecordingCommand(parameter =>
            {
                clipboard = ClipboardCopy.Plan(parameter, new IClipboardTreeNode[] { new CheckedSlot() }, "app-id", "{ }").Text;
            });

            var list = new ListView
            {
                ItemsSource = new Dictionary<string, string> { ["API_TOKEN"] = "secret-value" }
            };

            var menu = new ContextMenu();
            ContextMenuBehavior.SetClearPlacementTargetOnClose(menu, true);

            var nameItem = new MenuItem { Header = "Copy name", Command = command };
            nameItem.SetBinding(MenuItem.CommandParameterProperty, new Binding("Key"));
            ContextMenuBehavior.SetMember(nameItem, "Key");

            var valueItem = new MenuItem { Header = "Copy value", Command = command };
            valueItem.SetBinding(MenuItem.CommandParameterProperty, new Binding("Value"));
            ContextMenuBehavior.SetMember(valueItem, "Value");

            menu.Items.Add(nameItem);
            menu.Items.Add(valueItem);
            menu.Closed += (_, _) => menu.DataContext = null;

            var style = new Style(typeof(ListViewItem));
            style.Setters.Add(new Setter(FrameworkElement.ContextMenuProperty, menu));
            list.ItemContainerStyle = style;

            var window = new Window
            {
                Content = list,
                Width = 320,
                Height = 200,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                window.Show();
                list.UpdateLayout();

                var container = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.NotNull(container);

                ClickCopy(menu, container, nameItem);
                Assert.Equal("API_TOKEN" + Environment.NewLine, clipboard);
                Assert.DoesNotContain("secret-value", clipboard);
                Assert.DoesNotContain("app-id", clipboard);

                menu.DataContext = null;
                clipboard = null;
                ClickCopy(menu, container, nameItem);
                Assert.Equal("API_TOKEN" + Environment.NewLine, clipboard);

                clipboard = null;
                ClickCopy(menu, container, valueItem);
                Assert.Equal("secret-value" + Environment.NewLine, clipboard);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void CtrlC_CopiesTheSelectedValue()
    {
        Sta.Run(() =>
        {
            var list = new ListView
            {
                ItemsSource = new Dictionary<string, string> { ["API_TOKEN"] = "secret-value" }
            };

            object received = null;
            ListRowCopy.SetCommand(list, new RecordingCommand(parameter => received = parameter));
            ListRowCopy.SetMember(list, "Value");

            var window = new Window
            {
                Content = list,
                Width = 320,
                Height = 200,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                window.Show();
                list.UpdateLayout();
                list.SelectedIndex = 0;

                Assert.True(ListRowCopy.TryCopy(list));
                Assert.Equal("secret-value", received);

                received = null;
                ListRowCopy.SetNameMember(list, "Key");
                Assert.True(ListRowCopy.TryCopyName(list));
                Assert.Equal("API_TOKEN", received);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void RealClipboard_NameAndValueReplaceThePreviousCopy()
    {
        Sta.Run(() =>
        {
            Clipboard.SetText("previous-copy");

            ClipboardWriteResult name = ClipboardText.TryWrite(
                "API_TOKEN" + Environment.NewLine,
                Clipboard.SetText,
                ClipboardText.Attempts,
                () => Thread.Sleep(ClipboardText.PauseMilliseconds));

            Assert.True(name.Written);
            Assert.Equal("API_TOKEN" + Environment.NewLine, Clipboard.GetText());

            ClipboardWriteResult value = ClipboardText.TryWrite(
                "secret-value" + Environment.NewLine,
                Clipboard.SetText,
                ClipboardText.Attempts,
                () => Thread.Sleep(ClipboardText.PauseMilliseconds));

            Assert.True(value.Written);
            Assert.Equal("secret-value" + Environment.NewLine, Clipboard.GetText());
            Assert.DoesNotContain("API_TOKEN", Clipboard.GetText());
            Assert.DoesNotContain("previous-copy", Clipboard.GetText());

            Clipboard.SetText("previous-copy");
            ClipboardWriteResult skipped = ClipboardText.TryWrite(string.Empty, Clipboard.SetText, ClipboardText.Attempts, () => { });

            Assert.False(skipped.Written);
            Assert.Null(skipped.Error);
            Assert.Equal("previous-copy", Clipboard.GetText());
        });
    }

    private static void ClickCopy(ContextMenu menu, ListViewItem container)
    {
        ClickCopy(menu, container, (MenuItem)menu.Items[0]);
    }

    private static void ClickCopy(ContextMenu menu, ListViewItem container, MenuItem item)
    {
        menu.PlacementTarget = container;
        menu.IsOpen = true;
        Pump(DispatcherPriority.Loaded);

        MethodInfo onClick = typeof(MenuItem).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        Assert.NotNull(onClick);
        onClick.Invoke(item, null);

        Pump(DispatcherPriority.ApplicationIdle);
    }

    private static MenuItem CreateCopyValueItem(RecordingCommand command, out ContextMenu menu, out ContentControl target)
    {
        var row = new KeyValuePair<string, string>("API_TOKEN", "secret-value");
        target = new ContentControl { DataContext = row };
        menu = new ContextMenu();
        ContextMenuBehavior.SetClearPlacementTargetOnClose(menu, true);

        var item = new MenuItem { Header = "Copy value", Command = command };
        item.SetBinding(MenuItem.CommandParameterProperty, new Binding("Value"));
        ContextMenuBehavior.SetMember(item, "Value");
        return item;
    }

    private static void UpdateBinding(MenuItem item)
    {
        BindingExpression expression = BindingOperations.GetBindingExpression(item, MenuItem.CommandParameterProperty);
        Assert.NotNull(expression);
        expression.UpdateTarget();
    }

    private static void Pump(DispatcherPriority priority)
    {
        // PushFrame processes the queued priority from inside the test callback.
        // Dispatcher.Invoke at a lower priority would wait on itself.
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            priority,
            new DispatcherOperationCallback(delegate
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private sealed class TreeRow
    {
    }

    private sealed class CheckedSlot : IClipboardTreeNode
    {
        public string Id => "staging";

        public ResourceNodeType Type => ResourceNodeType.DeploymentSlot;

        public bool IsSelected => true;

        public bool IsVisible => true;

        public bool IsExpanded => false;

        public IEnumerable<IClipboardTreeNode> Children => null;
    }

    private sealed class RecordingCommand : ICommand
    {
        private readonly Action<object> _execute;

        public RecordingCommand(Action<object> execute)
        {
            _execute = execute;
        }

        public event EventHandler CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object parameter) => true;

        public void Execute(object parameter) => _execute(parameter);
    }
}

internal static class Sta
{
    private static readonly object Gate = new object();
    private static Dispatcher _dispatcher;

    public static void Run(Action action)
    {
        // Application cannot be constructed twice in one process, even after Shutdown.
        // Every test runs on the dispatcher that created the single instance.
        lock (Gate)
        {
            EnsureDispatcher();

            Exception error = null;
            _dispatcher.Invoke(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            }, DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(30));

            if (error != null)
                ExceptionDispatchInfo.Capture(error).Throw();
        }
    }

    private static void EnsureDispatcher()
    {
        if (_dispatcher != null)
            return;

        Exception startError = null;
        using (var ready = new ManualResetEventSlim(false))
        {
            var thread = new Thread(() =>
            {
                try
                {
                    new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    _dispatcher = Dispatcher.CurrentDispatcher;
                }
                catch (Exception ex)
                {
                    startError = ex;
                }

                ready.Set();

                if (startError == null)
                    Dispatcher.Run();
            });

            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            ready.Wait();
        }

        if (startError != null)
            ExceptionDispatchInfo.Capture(startError).Throw();
    }
}
