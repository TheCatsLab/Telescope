using Cats.Telescope.VsExtension.Core;
using Cats.Telescope.VsExtension.Core.Utils;
using System;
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
            if (textblock.Inlines.Count > 0 || !string.Equals(textblock.Text, text, StringComparison.Ordinal))
                textblock.Text = text;

            if (GetActive(textblock))
                Paint(textblock, text);
            else
                ClearHighlight(textblock);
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
        TextBlock textBlock = d as TextBlock;
        bool isActive = (bool)e.NewValue;

        if (isActive)
            Highlight(textBlock);
        else
            ClearHighlight(textBlock);
    }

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
        Highlight(d as TextBlock);
    }

    private static void Highlight(TextBlock textblock)
    {
        if (textblock == null || GetIsBusy(textblock))
            return;

        // an inactive block must drop inlines from a previous name; returning here
        // used to leave that name on screen after the binding had already moved on
        if (!GetActive(textblock))
        {
            ClearHighlight(textblock);
            return;
        }

        bool hadInternalBinding = textblock.GetBindingExpression(HighlightableTextBlock.InternalTextProperty) != null;
        EnsureInternalTextBinding(textblock);

        if (GetIsBusy(textblock))
            return;

        // A newly installed binding already pushed its value through OnInternalTextChanged
        // when that value changed, and that pass built the inlines. Refresh an existing
        // binding, and paint a stored value that did not raise.
        if (hadInternalBinding
            || (textblock.Inlines.Count == 0 && !string.IsNullOrEmpty(textblock.Text)))
        {
            ApplyInternalText(textblock, textblock.Text);
        }
    }

    private static void EnsureInternalTextBinding(TextBlock textblock)
    {
        if (textblock.GetBindingExpression(HighlightableTextBlock.InternalTextProperty) != null)
            return;

        var textBinding = textblock.GetBindingExpression(TextBlock.TextProperty);

        if (textBinding != null)
        {
            textblock.SetBinding(HighlightableTextBlock.InternalTextProperty, textBinding.ParentBindingBase);
            return;
        }

        // no Text binding: a one-shot self-binding delivers the change notifications
        // through the binding engine instead of the DependencyPropertyDescriptor,
        // whose static table roots the TextBlock until an Unloaded that is not
        // guaranteed to fire
        textblock.SetBinding(HighlightableTextBlock.InternalTextProperty, new Binding(nameof(TextBlock.Text))
        {
            Source = textblock,
            Mode = BindingMode.OneWay
        });
    }

    /// <summary>
    /// Writes <paramref name="text"/> with match runs. The caller owns <see cref="IsBusyProperty"/>
    /// and always leaves it in a finally, including when the regex rejects the pattern.
    /// </summary>
    private static void Paint(TextBlock textblock, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            textblock.Inlines.Clear();
            textblock.SetCurrentValue(TextBlock.TextProperty, string.Empty);
            return;
        }

        var toHighlight = GetHightlightText(textblock);

        if (string.IsNullOrEmpty(toHighlight))
        {
            textblock.Inlines.Clear();
            textblock.SetCurrentValue(TextBlock.TextProperty, text);
            return;
        }

        RegexOptions regexOptions = RegexOptions.None;

        if (!GetCaseSensitive(textblock))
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
            textblock.Inlines.Clear();
            textblock.SetCurrentValue(TextBlock.TextProperty, text);
            return;
        }
        catch (ArgumentException)
        {
            textblock.Inlines.Clear();
            textblock.SetCurrentValue(TextBlock.TextProperty, text);
            return;
        }

        textblock.Inlines.Clear();

        var highlightBrush = GetHighlightBrush(textblock);
        var highlightTextBrush = GetHighlightTextBrush(textblock);

        foreach (var subString in matches)
        {
            if (string.Compare(subString, toHighlight, true) == 0)
            {
                var formattedText = new Run(subString)
                {
                    Background = highlightBrush,
                    Foreground = highlightTextBrush,
                };

                if (GetBold(textblock))
                {
                    formattedText.FontWeight = FontWeights.Bold;
                }

                if (GetItalic(textblock))
                {
                    formattedText.FontStyle = FontStyles.Italic;
                }

                if (GetUnderline(textblock))
                {
                    formattedText.TextDecorations.Add(TextDecorations.Underline);
                }

                textblock.Inlines.Add(formattedText);
            }
            else
            {
                textblock.Inlines.Add(subString);
            }
        }
    }

    private static void ClearHighlight(TextBlock textBlock)
    {
        if (textBlock == null)
            return;

        // prefer the bound source over Text, which still reads as the previous
        // resource while its inlines are on screen
        string text = GetInternalText(textBlock);
        if (string.IsNullOrEmpty(text))
            text = textBlock.Text;

        textBlock.Inlines.Clear();

        if (!string.Equals(textBlock.Text, text, StringComparison.Ordinal))
            textBlock.SetCurrentValue(TextBlock.TextProperty, text);
    }

    #endregion
}
