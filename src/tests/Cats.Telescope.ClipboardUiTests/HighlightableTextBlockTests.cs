using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Cats.Telescope.VsExtension.Core.Controls;
using Xunit;

namespace Cats.Telescope.ClipboardUiTests;

/// <summary>
/// HighlightableTextBlock rebuilds a TextBlock's inlines, and WPF answers any inline
/// mutation by removing a bound Text: the value becomes plain content and the binding is
/// gone. These tests pin what kept the details header on the first resource and blanked
/// it and the environment variable names: a highlighted block follows its binding source
/// through InternalText, a block that shows plain text is never touched, and a stripped
/// block gets its text written back even where Text has not caught up with its content.
/// The blocks are never laid out, like a TextBlock in a pane that is still collapsed or a
/// row that was just created - the state the blank ones were in.
/// </summary>
public class HighlightableTextBlockTests
{
    [Fact]
    public void NameFollowsTheSelection_WhenTheBrushReachedTheBlockBeforeItsBinding()
    {
        Sta.Run(() =>
        {
            // The XAML loader applies {Binding} attributes after simple ones, so the header's
            // brush (a StaticResource) reaches the highlighter before its Text binding does.
            var source = new Source();
            var block = new TextBlock();
            HighlightableTextBlock.SetHighlightBrush(block, Brushes.Yellow);
            block.SetBinding(TextBlock.TextProperty, new Binding(nameof(Source.Name)) { Source = source });

            source.Name = "first-app";
            Assert.Equal("first-app", ShownText(block));

            source.Name = "second-app";
            Assert.Equal("second-app", ShownText(block));
        });
    }

    [Fact]
    public void NameFollowsTheSelection_AfterAHighlightWasPainted()
    {
        Sta.Run(() =>
        {
            var source = new Source { Name = "solutions-api-stage-east" };
            var block = BoundBlock(source);
            HighlightableTextBlock.SetHightlightText(block, "api");

            Assert.Equal("api", HighlightedText(block));

            // the inlines replaced the bound Text; the next resource must still arrive
            source.Name = "unitfileload-qualtydistrbn-test-eu-st-la";
            Assert.Equal("unitfileload-qualtydistrbn-test-eu-st-la", ShownText(block));
            Assert.Equal(string.Empty, HighlightedText(block));

            source.Name = "another-api-app";
            Assert.Equal("another-api-app", ShownText(block));
            Assert.Equal("api", HighlightedText(block));

            HighlightableTextBlock.SetHightlightText(block, string.Empty);
            Assert.Equal("another-api-app", ShownText(block));
            Assert.Empty(HighlightedRuns(block));
        });
    }

    [Fact]
    public void FirstSearchThatHits_LeavesTheNameOnScreenAndClearingItKeepsIt()
    {
        Sta.Run(() =>
        {
            // the details pane is collapsed until a resource is selected, so the first
            // name arrives on a header that has not formatted once
            var source = new Source();
            var block = BoundBlock(source);
            HighlightableTextBlock.SetHightlightText(block, "api");

            source.Name = "solutions-api-stage-east";
            Assert.Equal("solutions-api-stage-east", ShownText(block));
            Assert.Equal("api", HighlightedText(block));

            HighlightableTextBlock.SetHightlightText(block, string.Empty);
            Assert.Equal("solutions-api-stage-east", ShownText(block));
            Assert.Empty(HighlightedRuns(block));
        });
    }

    [Fact]
    public void ScopeSwitchedOffAfterAHighlight_LeavesThePlainName()
    {
        Sta.Run(() =>
        {
            var source = new Source { Name = "solutions-api-stage-east" };
            var block = BoundBlock(source);
            HighlightableTextBlock.SetHightlightText(block, "stage");
            Assert.Equal("stage", HighlightedText(block));

            HighlightableTextBlock.SetActive(block, false);

            Assert.Equal("solutions-api-stage-east", ShownText(block));
            Assert.Empty(HighlightedRuns(block));

            source.Name = "unitfileload-qualtydistrbn-test-eu-st-la";
            Assert.Equal("unitfileload-qualtydistrbn-test-eu-st-la", ShownText(block));
        });
    }

    [Fact]
    public void InactiveRow_ShowsItsValuesThroughItsOwnBinding()
    {
        Sta.Run(() =>
        {
            // an environment variable row while the search is scoped to resource names:
            // Active arrives after the key is already on screen
            var block = new TextBlock { DataContext = new KeyValuePair<string, string>("API_TOKEN", "secret-value") };
            block.SetBinding(TextBlock.TextProperty, new Binding("Key"));
            HighlightableTextBlock.SetHighlightBrush(block, Brushes.Yellow);
            HighlightableTextBlock.SetActive(block, false);

            Assert.Equal("API_TOKEN", ShownText(block));

            // the row is reused for the next variable
            block.DataContext = new KeyValuePair<string, string>("WEBSITE_HOSTNAME", "solutions-api-stage-east.azurewebsites.net");
            Settle();

            Assert.Equal("WEBSITE_HOSTNAME", ShownText(block));
            Assert.NotNull(BindingOperations.GetBindingExpression(block, TextBlock.TextProperty));
        });
    }

    [Fact]
    public void SearchWithoutAHit_LeavesTheBlockAndItsBindingAlone()
    {
        Sta.Run(() =>
        {
            var source = new Source { Name = "solutions-api-stage-east" };
            var block = BoundBlock(source);

            HighlightableTextBlock.SetHightlightText(block, "zzz");

            Assert.Equal("solutions-api-stage-east", ShownText(block));
            Assert.Empty(HighlightedRuns(block));
            Assert.NotNull(BindingOperations.GetBindingExpression(block, TextBlock.TextProperty));
        });
    }

    [Fact]
    public void InactiveRow_PaintsOnceItsScopeIsOn()
    {
        Sta.Run(() =>
        {
            var block = new TextBlock { DataContext = new KeyValuePair<string, string>("WEBSITE_HOSTNAME", "solutions-api-stage-east.azurewebsites.net") };
            block.SetBinding(TextBlock.TextProperty, new Binding("Key"));
            HighlightableTextBlock.SetHighlightBrush(block, Brushes.Yellow);
            HighlightableTextBlock.SetActive(block, false);
            HighlightableTextBlock.SetHightlightText(block, "HOST");
            Assert.Empty(HighlightedRuns(block));

            HighlightableTextBlock.SetActive(block, true);

            Assert.Equal("HOST", HighlightedText(block));
            Assert.Equal("WEBSITE_HOSTNAME", ShownText(block));
        });
    }

    [Fact]
    public void LiteralText_IsHighlightedWithoutABinding()
    {
        Sta.Run(() =>
        {
            var block = new TextBlock { Text = "Hello world" };
            HighlightableTextBlock.SetHighlightBrush(block, Brushes.Yellow);

            HighlightableTextBlock.SetHightlightText(block, "WOR");

            Assert.Equal("wor", HighlightedText(block));
            Assert.Equal("Hello world", ShownText(block));

            HighlightableTextBlock.SetHightlightText(block, string.Empty);
            Assert.Equal("Hello world", ShownText(block));
            Assert.Empty(HighlightedRuns(block));
        });
    }

    /// <summary>A block loaded the way the details header is: brush, then the binding.</summary>
    private static TextBlock BoundBlock(Source source)
    {
        var block = new TextBlock();
        HighlightableTextBlock.SetHighlightBrush(block, Brushes.Yellow);
        block.SetBinding(TextBlock.TextProperty, new Binding(nameof(Source.Name)) { Source = source });
        return block;
    }

    private static string ShownText(TextBlock block)
    {
        return new TextRange(block.ContentStart, block.ContentEnd).Text;
    }

    /// <summary>The runs the highlighter emphasized, concatenated.</summary>
    private static string HighlightedText(TextBlock block)
    {
        return string.Concat(HighlightedRuns(block).Select(run => run.Text));
    }

    private static IEnumerable<Run> HighlightedRuns(TextBlock block)
    {
        return block.Inlines.OfType<Run>().Where(run => run.Background != null);
    }

    private static void Settle()
    {
        // a row's bindings re-evaluate at DataBind priority once its DataContext moves on
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new DispatcherOperationCallback(delegate
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private sealed class Source : INotifyPropertyChanged
    {
        private string _name;

        public string Name
        {
            get => _name;
            set
            {
                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
