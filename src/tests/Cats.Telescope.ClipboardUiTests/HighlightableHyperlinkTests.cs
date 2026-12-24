using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Cats.Telescope.VsExtension.Core.Controls;
using Xunit;

namespace Cats.Telescope.ClipboardUiTests;

/// <summary>
/// The Key Vault link of an environment variable row shows a caption that HighlightableTextBlock
/// writes into the hyperlink itself. The values are masked most of the time, so that line is
/// the only place where a search hit in the reference can be seen - and a highlighted link
/// still has to be the same link, with its command.
/// </summary>
public class HighlightableHyperlinkTests
{
    private const string Caption = "Key Vault: kv-prod/payment-provider--Db-UserName";

    [Fact]
    public void AMatchInTheCaptionIsPaintedInsideTheLink()
    {
        Sta.Run(() =>
        {
            Hyperlink link = Link(Caption);

            HighlightableTextBlock.SetHightlightText(link, "Db-User");

            Assert.Equal(new[] { "Key Vault: kv-prod/payment-provider--", "Db-User", "Name" }, Texts(link));

            Run hit = Assert.Single(Highlighted(link));

            Assert.Equal("Db-User", hit.Text);
            Assert.Same(HighlightableTextBlock.GetHighlightBrush(link), hit.Background);
            Assert.Same(HighlightableTextBlock.GetHighlightTextBrush(link), hit.Foreground);
        });
    }

    [Fact]
    public void TheSearchIsLiteral()
    {
        Sta.Run(() =>
        {
            Hyperlink link = Link(Caption);

            // the slash and the hyphens are characters, not a pattern
            HighlightableTextBlock.SetHightlightText(link, "kv-prod/payment-provider");

            Assert.Equal("kv-prod/payment-provider", Assert.Single(Highlighted(link)).Text);
        });
    }

    [Fact]
    public void WithoutAMatchTheCaptionIsOnePlainRun()
    {
        Sta.Run(() =>
        {
            Hyperlink link = Link(Caption);

            HighlightableTextBlock.SetHightlightText(link, "nothing-here");

            Assert.Equal(new[] { Caption }, Texts(link));
            Assert.Empty(Highlighted(link));
        });
    }

    [Fact]
    public void TheSearchFollowsTheCaseOption()
    {
        Sta.Run(() =>
        {
            Hyperlink link = Link(Caption);
            HighlightableTextBlock.SetHightlightText(link, "db-user");

            Assert.Equal("db-user", Assert.Single(Highlighted(link)).Text.ToLowerInvariant());

            HighlightableTextBlock.SetCaseSensitive(link, true);

            Assert.Empty(Highlighted(link));

            HighlightableTextBlock.SetCaseSensitive(link, false);

            Assert.Single(Highlighted(link));
        });
    }

    [Fact]
    public void AScopeThatIsOffShowsTheCaptionPlain()
    {
        Sta.Run(() =>
        {
            Hyperlink link = Link(Caption);
            HighlightableTextBlock.SetHightlightText(link, "Db-User");

            Assert.Single(Highlighted(link));

            HighlightableTextBlock.SetActive(link, false);

            Assert.Equal(new[] { Caption }, Texts(link));

            HighlightableTextBlock.SetActive(link, true);

            Assert.Single(Highlighted(link));
        });
    }

    [Fact]
    public void ClearingTheSearchLeavesTheCaption()
    {
        Sta.Run(() =>
        {
            Hyperlink link = Link(Caption);
            HighlightableTextBlock.SetHightlightText(link, "Db-User");

            HighlightableTextBlock.SetHightlightText(link, string.Empty);

            Assert.Equal(new[] { Caption }, Texts(link));
        });
    }

    [Fact]
    public void TheSearchMayArriveBeforeTheCaption()
    {
        Sta.Run(() =>
        {
            // the XAML loader attaches bindings after simple properties, and the caption is
            // the one that arrives last
            Hyperlink link = Link(null);
            HighlightableTextBlock.SetHightlightText(link, "Db-User");

            HighlightableTextBlock.SetCaption(link, Caption);

            Assert.Equal("Db-User", Assert.Single(Highlighted(link)).Text);
        });
    }

    [Fact]
    public void TheLinkStaysTheSameLinkInsideItsBlock()
    {
        Sta.Run(() =>
        {
            var command = new LinkCommand();
            var link = new Hyperlink { Command = command };
            var block = new TextBlock(link);

            HighlightableTextBlock.SetHighlightBrush(link, Brushes.Yellow);
            HighlightableTextBlock.SetCaption(link, Caption);
            HighlightableTextBlock.SetHightlightText(link, "Db-User");

            Assert.Same(link, block.Inlines.FirstInline);
            Assert.Same(command, link.Command);
            Assert.Equal("Db-User", Assert.Single(Highlighted(link)).Text);

            // the row is reused for another variable
            HighlightableTextBlock.SetCaption(link, "Key Vault: kv-dev/storage-connection");

            Assert.Same(link, block.Inlines.FirstInline);
            Assert.Same(command, link.Command);
            Assert.Equal(new[] { "Key Vault: kv-dev/storage-connection" }, Texts(link));
        });
    }

    [Fact]
    public void ACaptionThatIsNotThereLeavesTheLinkEmpty()
    {
        Sta.Run(() =>
        {
            // a variable with a plain value: the row's link is collapsed anyway
            Hyperlink link = Link(null);
            HighlightableTextBlock.SetHightlightText(link, "Db-User");

            Assert.Empty(link.Inlines);
        });
    }

    [Fact]
    public void TheCaptionFollowsItsBinding()
    {
        Sta.Run(() =>
        {
            var row = new Row { Caption = Caption };
            var link = new Hyperlink();
            link.SetBinding(HighlightableTextBlock.CaptionProperty, new Binding(nameof(Row.Caption)) { Source = row, Mode = BindingMode.OneWay });

            HighlightableTextBlock.SetHighlightBrush(link, Brushes.Yellow);
            HighlightableTextBlock.SetHightlightText(link, "Db-User");
            Settle();

            Assert.Equal("Db-User", Assert.Single(Highlighted(link)).Text);

            row.Caption = "Key Vault: kv-dev/storage-connection";
            Settle();

            Assert.Equal(new[] { "Key Vault: kv-dev/storage-connection" }, Texts(link));
        });
    }

    private static Hyperlink Link(string caption)
    {
        var link = new Hyperlink { Command = new LinkCommand() };

        HighlightableTextBlock.SetHighlightBrush(link, Brushes.Yellow);
        HighlightableTextBlock.SetHighlightTextBrush(link, Brushes.Black);
        HighlightableTextBlock.SetCaption(link, caption);

        return link;
    }

    private static string[] Texts(Hyperlink link)
    {
        return link.Inlines.OfType<Run>().Select(run => run.Text).ToArray();
    }

    private static Run[] Highlighted(Hyperlink link)
    {
        return link.Inlines.OfType<Run>().Where(run => run.Background != null).ToArray();
    }

    private static void Settle()
    {
        // a binding re-evaluates at DataBind priority
        var frame = new DispatcherFrame();

        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private sealed class LinkCommand : ICommand
    {
        public bool CanExecute(object parameter) => true;

        public void Execute(object parameter)
        {
        }

        public event EventHandler CanExecuteChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class Row : INotifyPropertyChanged
    {
        private string _caption;

        public string Caption
        {
            get => _caption;
            set
            {
                _caption = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Caption)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
