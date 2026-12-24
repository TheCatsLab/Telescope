using Cats.Telescope.VsExtension.Core;
using Cats.Telescope.VsExtension.Core.Utils;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace Cats.Telescope.VsExtension.Core.Controls;

internal class HighlightableTextBlock
{
    #region Bold

    public static bool GetBold(DependencyObject obj)
    {
        return (bool)obj.GetValue(BoldProperty);
    }

    public static void SetBold(DependencyObject obj, bool value)
    {
        obj.SetValue(BoldProperty, value);
    }

    // Using a DependencyProperty as the backing store for Bold.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty BoldProperty =
        DependencyProperty.RegisterAttached("Bold", typeof(bool), typeof(HighlightableTextBlock), new PropertyMetadata(false, Refresh));

    #endregion

    #region Italic

    public static bool GetItalic(DependencyObject obj)
    {
        return (bool)obj.GetValue(ItalicProperty);
    }

    public static void SetItalic(DependencyObject obj, bool value)
    {
        obj.SetValue(ItalicProperty, value);
    }

    // Using a DependencyProperty as the backing store for Italic.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty ItalicProperty =
        DependencyProperty.RegisterAttached("Italic", typeof(bool), typeof(HighlightableTextBlock), new PropertyMetadata(false, Refresh));

    #endregion

    #region Underline

    public static bool GetUnderline(DependencyObject obj)
    {
        return (bool)obj.GetValue(UnderlineProperty);
    }

    public static void SetUnderline(DependencyObject obj, bool value)
    {
        obj.SetValue(UnderlineProperty, value);
    }

    // Using a DependencyProperty as the backing store for Underline.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty UnderlineProperty =
        DependencyProperty.RegisterAttached("Underline", typeof(bool), typeof(HighlightableTextBlock), new PropertyMetadata(false, Refresh));

    #endregion

    #region HighlightTextBrush

    public static Brush GetHighlightTextBrush(DependencyObject obj)
    {
        return (Brush)obj.GetValue(HighlightTextBrushProperty);
    }

    public static void SetHighlightTextBrush(DependencyObject obj, Brush value)
    {
        obj.SetValue(HighlightTextBrushProperty, value);
    }

    // Using a DependencyProperty as the backing store for HighlightTextBrush.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty HighlightTextBrushProperty =
        DependencyProperty.RegisterAttached("HighlightTextBrush", typeof(Brush), typeof(HighlightableTextBlock), new PropertyMetadata(SystemColors.HighlightTextBrush, Refresh));

    #endregion

    #region HighlightBrush

    public static Brush GetHighlightBrush(DependencyObject obj)
    {
        return (Brush)obj.GetValue(HighlightBrushProperty);
    }

    public static void SetHighlightBrush(DependencyObject obj, Brush value)
    {
        obj.SetValue(HighlightBrushProperty, value);
    }

    // Using a DependencyProperty as the backing store for HighlightBrush.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty HighlightBrushProperty =
        DependencyProperty.RegisterAttached("HighlightBrush", typeof(Brush), typeof(HighlightableTextBlock), new PropertyMetadata(SystemColors.HighlightBrush, Refresh));

    #endregion

    #region HighlightText

    public static string GetHightlightText(DependencyObject obj)
    {
        return (string)obj.GetValue(HightlightTextProperty);
    }

    public static void SetHightlightText(DependencyObject obj, string value)
    {
        obj.SetValue(HightlightTextProperty, value);
    }

    // Using a DependencyProperty as the backing store for HightlightText.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty HightlightTextProperty =
        DependencyProperty.RegisterAttached("HightlightText", typeof(string), typeof(HighlightableTextBlock), new PropertyMetadata(string.Empty, Refresh));

    #endregion

    #region InternalText

    protected static string GetInternalText(DependencyObject obj)
    {
        return (string)obj.GetValue(InternalTextProperty);
    }

    protected static void SetInternalText(DependencyObject obj, string value)
    {
        obj.SetValue(InternalTextProperty, value);
    }

    // Using a DependencyProperty as the backing store for InternalText.  This enables animation, styling, binding, etc...
    protected static readonly DependencyProperty InternalTextProperty =
        DependencyProperty.RegisterAttached("InternalText", typeof(string),
            typeof(HighlightableTextBlock), new PropertyMetadata(string.Empty, OnInternalTextChanged));

    private static void OnInternalTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock textblock)
            return;

        // mutating the inlines raises a derived Text change, which for the self-binding
        // comes right back here - re-entering Highlight mid-mutation corrupts the inline
        // collection(the IsBusy guard below is exactly what the old descriptor-based
        // handler existed for; #30 removed the handler but not the need for the guard).
        // a change that is not the text we are painting is a newer source value: it used
        // to be dropped, so the header kept the previous resource's name
        if (GetIsBusy(textblock))
        {
            // Clearing inlines reports "" and then the same text. A match clears
            // the queue. Leaving it set made FinishBusy paint again, forever.
            SetRefreshQueued(
                textblock,
                HighlightPaintQueue.IsDifferent(GetPaintingText(textblock), e.NewValue as string));

            return;
        }

        ApplyInternalText(textblock, e.NewValue as string);
    }

    /// <summary>
    /// Shows <paramref name="text"/> and, when highlighting is on, paints it.
    /// When highlighting is off, any inlines left from an earlier name are removed
    /// so the block cannot keep displaying the previous resource.
    /// </summary>
    private static void ApplyInternalText(TextBlock textblock, string text)
    {
        if (textblock == null)
            return;

        if (GetIsBusy(textblock))
        {
            SetRefreshQueued(
                textblock,
                HighlightPaintQueue.IsDifferent(GetPaintingText(textblock), text));
            return;
        }

        SetIsBusy(textblock, true);
        SetPaintingText(textblock, text);
        try
        {
            // the inlines remove the block's own Text binding, so a block that merely
            // mirrors Text would be frozen on this paint: follow the source first. An
            // inactive block is not about to touch its inlines and needs no binding.
            if (GetActive(textblock) && GetSelfBound(textblock))
                EnsureInternalTextBinding(textblock);

            Paint(textblock, text);
        }
        finally
        {
            FinishBusy(textblock);
        }
    }

    #endregion

    #region  IsBusy

    private static bool GetIsBusy(DependencyObject obj)
    {
        return (bool)obj.GetValue(IsBusyProperty);
    }

    private static void SetIsBusy(DependencyObject obj, bool value)
    {
        obj.SetValue(IsBusyProperty, value);
    }

    // Using a DependencyProperty as the backing store for IsBusy.  This enables animation, styling, binding, etc...
    private static readonly DependencyProperty IsBusyProperty =
        DependencyProperty.RegisterAttached("IsBusy", typeof(bool), typeof(HighlightableTextBlock), new PropertyMetadata(false));

    private static string GetPaintingText(DependencyObject obj)
    {
        return (string)obj.GetValue(PaintingTextProperty);
    }

    private static void SetPaintingText(DependencyObject obj, string value)
    {
        obj.SetValue(PaintingTextProperty, value);
    }

    private static readonly DependencyProperty PaintingTextProperty =
        DependencyProperty.RegisterAttached("PaintingText", typeof(string), typeof(HighlightableTextBlock), new PropertyMetadata(null));

    private static bool GetRefreshQueued(DependencyObject obj)
    {
        return (bool)obj.GetValue(RefreshQueuedProperty);
    }

    private static void SetRefreshQueued(DependencyObject obj, bool value)
    {
        obj.SetValue(RefreshQueuedProperty, value);
    }

    private static readonly DependencyProperty RefreshQueuedProperty =
        DependencyProperty.RegisterAttached("RefreshQueued", typeof(bool), typeof(HighlightableTextBlock), new PropertyMetadata(false));

    private static bool GetHasInlines(DependencyObject obj)
    {
        return (bool)obj.GetValue(HasInlinesProperty);
    }

    private static void SetHasInlines(DependencyObject obj, bool value)
    {
        obj.SetValue(HasInlinesProperty, value);
    }

    // Using a DependencyProperty as the backing store for HasInlines.  This enables animation, styling, binding, etc...
    private static readonly DependencyProperty HasInlinesProperty =
        DependencyProperty.RegisterAttached("HasInlines", typeof(bool), typeof(HighlightableTextBlock), new PropertyMetadata(false));

    private static bool GetSelfBound(DependencyObject obj)
    {
        return (bool)obj.GetValue(SelfBoundProperty);
    }

    private static void SetSelfBound(DependencyObject obj, bool value)
    {
        obj.SetValue(SelfBoundProperty, value);
    }

    // Using a DependencyProperty as the backing store for SelfBound.  This enables animation, styling, binding, etc...
    // True while InternalText mirrors the block's own Text instead of following a source.
    // The XAML loader applies {Binding} attributes after simple ones, so the brush that
    // triggers the first Highlight can arrive before the Text binding does and a bound
    // block starts out that way; the paint that would remove the Text binding repoints it.
    private static readonly DependencyProperty SelfBoundProperty =
        DependencyProperty.RegisterAttached("SelfBound", typeof(bool), typeof(HighlightableTextBlock), new PropertyMetadata(false));

    /// <summary>
    /// Leaves the busy state and applies a source value that arrived while the inlines were being built.
    /// </summary>
    private static void FinishBusy(TextBlock textblock)
    {
        string painted = GetPaintingText(textblock);
        bool queued = GetRefreshQueued(textblock);
        string pending = GetInternalText(textblock);

        SetRefreshQueued(textblock, false);
        SetIsBusy(textblock, false);
        SetPaintingText(textblock, null);

        if (!queued || !HighlightPaintQueue.IsDifferent(painted, pending))
            return;

        ApplyInternalText(textblock, pending);
    }

    #endregion

    #region Active

    public static bool GetActive(DependencyObject obj)
    {
        return (bool)obj.GetValue(ActiveProperty);
    }

    public static void SetActive(DependencyObject obj, bool value)
    {
        obj.SetValue(ActiveProperty, value);
    }

    public static readonly DependencyProperty ActiveProperty =
        DependencyProperty.RegisterAttached("Active", typeof(bool), typeof(HighlightableTextBlock), new PropertyMetadata(true, OnActiveChanged));

    private static void OnActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Paint leaves a block whose scope was switched off plain, and a link without its match runs
        Highlight(d);
    }

    #endregion

    #region Caption

    public static string GetCaption(DependencyObject obj)
    {
        return (string)obj.GetValue(CaptionProperty);
    }

    public static void SetCaption(DependencyObject obj, string value)
    {
        obj.SetValue(CaptionProperty, value);
    }

    // Using a DependencyProperty as the backing store for Caption.  This enables animation, styling, binding, etc...
    // Set on a Hyperlink together with the other properties of this class, it is what the link
    // shows, split into match runs: the link can be highlighted and still be clicked
    public static readonly DependencyProperty CaptionProperty =
        DependencyProperty.RegisterAttached("Caption", typeof(string), typeof(HighlightableTextBlock), new PropertyMetadata(null, Refresh));

    #endregion

    #region Case Sensitive

    public static bool GetCaseSensitive(DependencyObject obj)
    {
        return (bool)obj.GetValue(CaseSensitiveProperty);
    }

    public static void SetCaseSensitive(DependencyObject obj, bool value)
    {
        obj.SetValue(CaseSensitiveProperty, value);
    }

    public static readonly DependencyProperty CaseSensitiveProperty =
        DependencyProperty.RegisterAttached("CaseSensitive", typeof(bool), typeof(HighlightableTextBlock), new PropertyMetadata(false, Refresh));

    #endregion

    #region Methods

    private static void Refresh(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        Highlight(d);
    }

    /// <summary>
    /// Repaints the target of a changed property: a block follows its Text, a hyperlink its caption
    /// </summary>
    private static void Highlight(DependencyObject target)
    {
        if (target is TextBlock textblock)
            Highlight(textblock);
        else if (target is Hyperlink hyperlink)
            Highlight(hyperlink);
    }

    /// <summary>
    /// Writes the caption of <paramref name="link"/> with match runs, or as plain text. The
    /// link is rebuilt as a whole, so it needs none of the care a block takes: nothing of it is
    /// bound to the text it shows, and the link itself, its command included, stays in place
    /// </summary>
    private static void Highlight(Hyperlink link)
    {
        string text = GetCaption(link) ?? string.Empty;
        string[] matches = SplitMatches(link, text);

        link.Inlines.Clear();

        if (matches == null && text.Length == 0)
            return;

        foreach (Inline inline in MatchRuns(link, matches ?? new[] { text }))
            link.Inlines.Add(inline);
    }

    private static void Highlight(TextBlock textblock)
    {
        if (textblock == null || GetIsBusy(textblock))
            return;

        // Paint leaves an inactive block plain: it only drops inlines left from a name
        // that was highlighted while the block was still active. Nothing is bound for it -
        // an inactive row shows its value through its own, untouched, Text binding.
        if (GetActive(textblock))
            EnsureInternalTextBinding(textblock);

        if (GetIsBusy(textblock))
            return;

        // A newly installed binding already pushed its value through OnInternalTextChanged
        // when that value changed, and that pass built the inlines. Refresh an existing
        // binding, and paint a stored value that did not raise.
        ApplyInternalText(textblock, BoundText(textblock));
    }

    private static void EnsureInternalTextBinding(TextBlock textblock)
    {
        var textBinding = textblock.GetBindingExpression(TextBlock.TextProperty);
        bool hasInternalBinding = textblock.GetBindingExpression(HighlightableTextBlock.InternalTextProperty) != null;

        if (textBinding != null)
        {
            // InternalText follows the binding's source, never Text: the first inline
            // mutation removes the Text binding, so a block that mirrors Text stops
            // updating after its first paint - it kept the previous resource's name
            if (!hasInternalBinding || GetSelfBound(textblock))
            {
                textblock.SetBinding(HighlightableTextBlock.InternalTextProperty, textBinding.ParentBindingBase);
                SetSelfBound(textblock, false);
            }

            return;
        }

        if (hasInternalBinding)
            return;

        // no Text binding: a one-shot self-binding delivers the change notifications
        // through the binding engine instead of the DependencyPropertyDescriptor,
        // whose static table roots the TextBlock until an Unloaded that is not
        // guaranteed to fire
        SetSelfBound(textblock, true);
        textblock.SetBinding(HighlightableTextBlock.InternalTextProperty, new Binding(nameof(TextBlock.Text))
        {
            Source = textblock,
            Mode = BindingMode.OneWay
        });
    }

    /// <summary>
    /// The text the block is bound to. Text still reads as the previous resource while its
    /// inlines are on screen, so a block that follows a source is read through InternalText.
    /// </summary>
    private static string BoundText(TextBlock textblock)
    {
        return textblock.GetBindingExpression(HighlightableTextBlock.InternalTextProperty) != null
            ? GetInternalText(textblock)
            : textblock.Text;
    }

    /// <summary>
    /// Writes <paramref name="text"/> with match runs, or as plain text when highlighting
    /// is off, the text is empty or nothing matches. The caller owns <see cref="IsBusyProperty"/>
    /// and always leaves it in a finally, including when the regex rejects the pattern.
    /// </summary>
    private static void Paint(TextBlock textblock, string text)
    {
        string[] matches = SplitMatches(textblock, text);

        if (matches == null)
        {
            ShowPlain(textblock, text);
            return;
        }

        // flagged first: a paint that stops halfway is still stripped by the next plain one
        SetHasInlines(textblock, true);
        textblock.Inlines.Clear();

        foreach (Inline inline in MatchRuns(textblock, matches))
            textblock.Inlines.Add(inline);
    }

    /// <summary>
    /// The parts of a text split by <see cref="SplitMatches"/> as inlines: a match carries the
    /// highlight brushes and the emphasis set on <paramref name="target"/>, the rest is plain
    /// </summary>
    private static IEnumerable<Inline> MatchRuns(DependencyObject target, string[] matches)
    {
        string toHighlight = GetHightlightText(target);
        var highlightBrush = GetHighlightBrush(target);
        var highlightTextBrush = GetHighlightTextBrush(target);

        foreach (var subString in matches)
        {
            if (string.Compare(subString, toHighlight, true) != 0)
            {
                yield return new Run(subString);

                continue;
            }

            var formattedText = new Run(subString)
            {
                Background = highlightBrush,
                Foreground = highlightTextBrush,
            };

            if (GetBold(target))
            {
                formattedText.FontWeight = FontWeights.Bold;
            }

            if (GetItalic(target))
            {
                formattedText.FontStyle = FontStyles.Italic;
            }

            if (GetUnderline(target))
            {
                formattedText.TextDecorations.Add(TextDecorations.Underline);
            }

            yield return formattedText;
        }
    }

    /// <summary>
    /// Splits <paramref name="text"/> for <see cref="Paint"/>.
    /// </summary>
    /// <returns>
    /// The text split into plain and match parts, or null when there is nothing to emphasize.
    /// </returns>
    private static string[] SplitMatches(DependencyObject target, string text)
    {
        string toHighlight = GetActive(target) ? GetHightlightText(target) : null;

        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(toHighlight))
            return null;

        RegexOptions regexOptions = RegexOptions.None;

        if (!GetCaseSensitive(target))
            regexOptions ^= RegexOptions.IgnoreCase;

        string[] matches;

        try
        {
            // the highlight text is escaped, so this is a literal search; the timeout
            // still caps a pathological input the same way the tree filter does
            matches = Regex.Split(
                text,
                string.Format("({0})", Regex.Escape(toHighlight)),
                regexOptions,
                TelescopeConstants.Filter.MatchTimeout);
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }

        // the parts are told apart in Paint the same way
        return Array.Exists(matches, subString => string.Compare(subString, toHighlight, true) == 0)
            ? matches
            : null;
    }

    /// <summary>
    /// Shows <paramref name="text"/> without match runs. A block that shows it already is
    /// left alone: WPF answers any inline mutation by replacing a bound Text with plain
    /// content, which removes the binding. An inactive row that was never touched keeps
    /// showing its value through that binding.
    /// </summary>
    private static void ShowPlain(TextBlock textblock, string text)
    {
        if (text == null)
            text = string.Empty;

        if (!GetHasInlines(textblock) && string.Equals(textblock.Text, text, StringComparison.Ordinal))
            return;

        SetHasInlines(textblock, false);
        textblock.Inlines.Clear();

        // Text is written through an empty value: until a block has formatted once (a
        // collapsed pane, a row just created) Text keeps the old value after its content
        // was cleared, so comparing would skip the write and leave the block empty.
        // SetCurrentValue, unlike a direct assignment, keeps whatever binding is left.
        textblock.SetCurrentValue(TextBlock.TextProperty, string.Empty);
        textblock.SetCurrentValue(TextBlock.TextProperty, text);
    }

    #endregion
}
