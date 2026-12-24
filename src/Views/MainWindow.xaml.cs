using Cats.Telescope.VsExtension.Core;
using Cats.Telescope.VsExtension.Core.Controls.AvalonEdit;
using Cats.Telescope.VsExtension.Core.Enums;
using Cats.Telescope.VsExtension.Core.Extensions;
using Cats.Telescope.VsExtension.Core.Models;
using Cats.Telescope.VsExtension.Core.Settings;
using Cats.Telescope.VsExtension.Core.Utils;
using Cats.Telescope.VsExtension.ViewModels;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using Microsoft.Xaml.Behaviors;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Cats.Telescope.VsExtension.Views;

/// <summary>
/// Interaction logic for MainWindowControl.
/// </summary>
public partial class MainWindowControl : UserControl, IDisposable
{
    private readonly DispatcherTimer _resizeTimer = new() { Interval = new TimeSpan(0, 0, 0, 0, TelescopeConstants.Window.ResizeTimerInterval), IsEnabled = false };

    // collapses a burst of search keystrokes into one document scan
    private readonly DispatcherTimer _matchScanTimer = new() { Interval = TimeSpan.FromMilliseconds(TelescopeConstants.Filter.MatchMarksDebounceMilliseconds) };

    private bool _isDisposed;
    private bool _hasLoaded;
    private bool _loadingCancelledOnUnload;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindowControl"/> class.
    /// </summary>
    public MainWindowControl(MainWindow toolWindowPane)
    {

        MainWindowViewModel viewModel = new()
        {
            ToolWindowPane = toolWindowPane
        };

        DataContext = viewModel;

        // required to load Microsoft.Xaml.Behaviors for usage in xaml

#pragma warning disable  CS0168 // the unused variables below are required 
        Behavior b;

        // required to load Community.VisualStudio.Toolkit for usage in xaml
        Community.VisualStudio.Toolkit.Windows a;

        // required to load SharpVectors.Converters.SvgViewbox for usage in xaml
        SharpVectors.Converters.SvgViewbox c;

        // required to load ICSharpCode.AvalonEdit.Document for usage in xaml
        TextDocument td;
#pragma warning restore CS0168

        this.InitializeComponent();

        // Ctrl+E focuses the search box, the standard tool window search shortcut
        this.PreviewKeyDown += MainWindowControl_PreviewKeyDown;

        // enable the standard AvalonEdit find-in-document panel (Ctrl+F)
        ICSharpCode.AvalonEdit.Search.SearchPanel.Install(ConfigurationTextEditor);

        ConfigurationTextEditor.TextArea.TextView.LineTransformers.Add(new ColorizeAvalonEdit());
        _matchHighlightTransformer = new MatchHighlightTransformer();
        ConfigurationTextEditor.TextArea.TextView.LineTransformers.Add(_matchHighlightTransformer);

        // keep the match marks strips and the hit highlighting in sync with the search state;
        // named handlers are required to detach them when the tool window is closed
        ConfigurationTextEditor.TextChanged += ConfigurationTextEditor_TextChanged;
        ConfigurationTextEditor.TextArea.DocumentChanged += ConfigurationTextEditorTextArea_DocumentChanged;
        MatchMarksCanvas.SizeChanged += MatchMarksCanvas_SizeChanged;
        TagMatchMarksCanvas.SizeChanged += TagMatchMarksCanvas_SizeChanged;
        EnvMatchMarksCanvas.SizeChanged += EnvMatchMarksCanvas_SizeChanged;
        viewModel.PropertyChanged += ViewModel_PropertyChanged;

        viewModel.CopiedToClipboard += ViewModel_CopiedToClipboard;
        Loaded += MainWindowControl_Loaded;
        Unloaded += MainWindowControl_Unloaded;

        ContentGridSplitter.DragCompleted += ContentGridSplitter_DragCompleted;
        SizeChanged += MainWindowControl_SizeChanged;
        _resizeTimer.Tick += ResizeTimer_Tick;
        _matchScanTimer.Tick += MatchScanTimer_Tick;

        viewModel.FilterSettingsChanged += ViewModel_FilterSettingsChanged;
        viewModel.ContentCacheRetentionChanged += ViewModel_ContentCacheRetentionChanged;

        // close the filter options popup on Esc
        FilterOptionsPopup.KeyDown += FilterOptionsPopup_KeyDown;
    }

    /// <summary>
    /// Detaches every handler and releases the view model. The tool window pane calls
    /// Dispose on its Content, so the whole control graph becomes collectible on close.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        _resizeTimer.Stop();
        _matchScanTimer.Tick -= MatchScanTimer_Tick;
        ClearSearchHighlights();

        PreviewKeyDown -= MainWindowControl_PreviewKeyDown;
        ConfigurationTextEditor.TextChanged -= ConfigurationTextEditor_TextChanged;
        ConfigurationTextEditor.TextArea.DocumentChanged -= ConfigurationTextEditorTextArea_DocumentChanged;
        MatchMarksCanvas.SizeChanged -= MatchMarksCanvas_SizeChanged;
        TagMatchMarksCanvas.SizeChanged -= TagMatchMarksCanvas_SizeChanged;
        EnvMatchMarksCanvas.SizeChanged -= EnvMatchMarksCanvas_SizeChanged;
        ContentGridSplitter.DragCompleted -= ContentGridSplitter_DragCompleted;
        SizeChanged -= MainWindowControl_SizeChanged;
        _resizeTimer.Tick -= ResizeTimer_Tick;
        _matchScanTimer.Stop();
        FilterOptionsPopup.KeyDown -= FilterOptionsPopup_KeyDown;
        Loaded -= MainWindowControl_Loaded;
        Unloaded -= MainWindowControl_Unloaded;

        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            viewModel.CopiedToClipboard -= ViewModel_CopiedToClipboard;
            viewModel.FilterSettingsChanged -= ViewModel_FilterSettingsChanged;
            viewModel.ContentCacheRetentionChanged -= ViewModel_ContentCacheRetentionChanged;
            viewModel.Dispose();
        }

        DataContext = null;
    }

    private MainWindowViewModel ViewModel => DataContext as MainWindowViewModel;

    /// <summary>
    /// An offset-based search hit; keeps only the small tooltip text instead of the
    /// regex Match, which retains a full copy of the document text(a LOH entry)
    /// </summary>
    private readonly struct MarkSpan
    {
        public MarkSpan(int index, int length, string value)
        {
            Index = index;
            Length = length;
            Value = value;
        }

        public int Index { get; }
        public int Length { get; }
        public string Value { get; }
    }

    /// <summary>
    /// Paints the yellow background behind the search hits of the configuration editor;
    /// a visual line transformer is used since it is the same proven pipeline as the syntax highlighting
    /// </summary>
    private sealed class MatchHighlightTransformer : DocumentColorizingTransformer
    {
        private Brush _brush;
        private System.Collections.Generic.IReadOnlyList<MarkSpan> _matches;

        public void SetMatches(Brush brush, System.Collections.Generic.IReadOnlyList<MarkSpan> matches)
        {
            _brush = brush;
            _matches = matches;
        }

        protected override void ColorizeLine(ICSharpCode.AvalonEdit.Document.DocumentLine line)
        {
            if (_brush is null || _matches is null || _matches.Count == 0)
                return;

            int lineStart = line.Offset;
            int lineEnd = line.EndOffset;

            foreach (MarkSpan match in _matches)
            {
                if (match.Index >= lineEnd || match.Index + match.Length <= lineStart)
                    continue;

                int start = Math.Max(match.Index, lineStart);
                int end = Math.Min(match.Index + match.Length, lineEnd);

                ChangeLinePart(start, end, element => element.TextRunProperties.SetBackgroundBrush(_brush));
            }
        }
    }

    private MatchHighlightTransformer _matchHighlightTransformer;

    // cached search hits of the current query over the configuration document as offsets;
    // the cache key is the document version, the pattern and the regex options, so a repeat
    // refresh (a resize, a second pass of the same query) redraws from the spans and does not
    // touch the text. A miss waits out the debounce and scans a snapshot off the UI thread.
    private ICSharpCode.AvalonEdit.Document.ITextSourceVersion _marksDocumentVersion;
    private string _marksPattern;
    private System.Text.RegularExpressions.RegexOptions _marksRegexOptions;
    private System.Collections.Generic.List<MarkSpan> _marksSpans;
    private bool _marksCacheValid;

    // the span list currently applied to the highlight transformer;
    // when it is unchanged, the transformer state and the redraw are skipped
    private System.Collections.Generic.IReadOnlyList<MarkSpan> _appliedHighlightSpans;

    // bumped whenever a new scan is requested or the highlights are dropped, so a scan
    // that finishes late cannot paint marks for a pattern the user has already replaced
    private int _matchScanGeneration;
    private bool _pendingMatchScanIncludesLists;

    /// <summary>
    /// Refreshes the match marks strips when the search state or the selected node changes.
    /// The scan itself is debounced: each keystroke only restarts the timer.
    /// </summary>
    private void ViewModel_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.SearchText)
            or nameof(MainWindowViewModel.IsCaseSensitive)
            or nameof(MainWindowViewModel.UseRegex)
            or nameof(MainWindowViewModel.SelectedFilterOptions)
            or nameof(MainWindowViewModel.SelectedNode))
        {
            ScheduleSearchMatchRefresh();
        }
    }

    /// <summary>
    /// Returns the search pattern for the current query honoring the literal/regex and case switches
    /// </summary>
    private static string GetSearchPattern(MainWindowViewModel viewModel, out System.Text.RegularExpressions.RegexOptions regexOptions)
    {
        regexOptions = viewModel.IsCaseSensitive
            ? System.Text.RegularExpressions.RegexOptions.None
            : System.Text.RegularExpressions.RegexOptions.IgnoreCase;

        return viewModel.UseRegex ? viewModel.SearchText : System.Text.RegularExpressions.Regex.Escape(viewModel.SearchText);
    }

    /// <summary>
    /// Draws a small mark on the strip next to the scrollbar for every search hit in the document,
    /// and highlights the hits inside the editor;
    /// clicking a mark scrolls the editor to the hit and selects it.
    /// A cache hit redraws immediately. A miss is debounced and scanned off the UI thread.
    /// </summary>
    private void RefreshMatchMarks()
    {
        if (_isDisposed)
            return;

        MainWindowViewModel viewModel = ViewModel;
        ICSharpCode.AvalonEdit.Document.TextDocument document = ConfigurationTextEditor?.Document;

        if (viewModel is null || document is null || string.IsNullOrEmpty(viewModel.SearchText))
        {
            CancelPendingMatchScan();
            InvalidateMarksCache();
            ClearDocumentMatchVisuals();
            viewModel?.SetMatchMarksPatternTimedOut(false);
            return;
        }

        // the configuration badge is the data-scope count; painting hits while that
        // scope is off puts the matches in the tab whose badge says zero
        if (!SearchScopeHighlights.Configuration(viewModel.SelectedFilterOptions))
        {
            InvalidateMarksCache();
            ClearDocumentMatchVisuals();
            return;
        }

        string pattern = GetSearchPattern(viewModel, out System.Text.RegularExpressions.RegexOptions regexOptions);

        if (IsMarksCacheValid(document, pattern, regexOptions))
        {
            ApplyDocumentMatches(document, _marksSpans);
            return;
        }

        ClearDocumentMatchVisuals();
        ScheduleMatchScan(includeLists: false);
    }

    /// <summary>
    /// Restarts the debounce for a search-box change and includes the tag and environment strips,
    /// which follow the same query but are not part of the document cache
    /// </summary>
    private void ScheduleSearchMatchRefresh()
    {
        if (_isDisposed)
            return;

        MainWindowViewModel viewModel = ViewModel;

        if (viewModel is null || string.IsNullOrEmpty(viewModel.SearchText))
        {
            CancelPendingMatchScan();
            InvalidateMarksCache();
            ClearDocumentMatchVisuals();
            TagMatchMarksCanvas.Children.Clear();
            EnvMatchMarksCanvas.Children.Clear();
            viewModel?.SetMatchMarksPatternTimedOut(false);
            return;
        }

        bool highlightConfiguration = SearchScopeHighlights.Configuration(viewModel.SelectedFilterOptions);
        bool highlightLists = SearchScopeHighlights.Tags(viewModel.SelectedFilterOptions)
            || SearchScopeHighlights.EnvironmentVariables(viewModel.SelectedFilterOptions);

        ICSharpCode.AvalonEdit.Document.TextDocument document = ConfigurationTextEditor?.Document;
        string pattern = GetSearchPattern(viewModel, out System.Text.RegularExpressions.RegexOptions regexOptions);

        if (!highlightConfiguration)
        {
            InvalidateMarksCache();
            ClearDocumentMatchVisuals();
        }
        else if (document is null || !IsMarksCacheValid(document, pattern, regexOptions))
        {
            ClearDocumentMatchVisuals();
        }

        TagMatchMarksCanvas.Children.Clear();
        EnvMatchMarksCanvas.Children.Clear();

        if (!highlightConfiguration && !highlightLists)
        {
            CancelPendingMatchScan();
            return;
        }

        ScheduleMatchScan(includeLists: highlightLists);
    }

    /// <summary>
    /// Arms the debounce timer. <paramref name="includeLists"/> is sticky until the timer fires,
    /// so a document-only request cannot drop a search refresh that is already waiting.
    /// </summary>
    private void ScheduleMatchScan(bool includeLists)
    {
        if (includeLists)
            _pendingMatchScanIncludesLists = true;

        _matchScanGeneration++;
        _matchScanTimer.Stop();
        _matchScanTimer.Start();
    }

    /// <summary>
    /// Drops a scan that has not been applied yet. An in-flight scan notices the generation change and bails out.
    /// </summary>
    private void CancelPendingMatchScan()
    {
        _matchScanGeneration++;
        _pendingMatchScanIncludesLists = false;
        _matchScanTimer.Stop();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "Async event handler")]
    private async void MatchScanTimer_Tick(object sender, EventArgs e)
    {
        _matchScanTimer.Stop();

        try
        {
            await RunScheduledMatchScanAsync();
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    /// <summary>
    /// Scans the current document (and, for a search refresh, the lists) and applies the marks
    /// only when the pattern and the document version are still the ones that were scanned
    /// </summary>
    private async Task RunScheduledMatchScanAsync()
    {
        if (_isDisposed)
            return;

        int generation = _matchScanGeneration;
        bool includeLists = _pendingMatchScanIncludesLists;
        _pendingMatchScanIncludesLists = false;

        MainWindowViewModel viewModel = ViewModel;
        ICSharpCode.AvalonEdit.Document.TextDocument document = ConfigurationTextEditor?.Document;

        if (viewModel is null || string.IsNullOrEmpty(viewModel.SearchText))
        {
            InvalidateMarksCache();
            ClearDocumentMatchVisuals();
            viewModel?.SetMatchMarksPatternTimedOut(false);
            return;
        }

        // configuration highlighting follows the data scope. The list strips still refresh,
        // because an environment-only search has a zero configuration badge and a non-zero env badge
        if (!SearchScopeHighlights.Configuration(viewModel.SelectedFilterOptions))
        {
            InvalidateMarksCache();
            ClearDocumentMatchVisuals();

            if (includeLists && generation == _matchScanGeneration)
            {
                bool listOnlyTimedOut = await RefreshTagMatchMarksAsync(() => generation == _matchScanGeneration && !_isDisposed);
                listOnlyTimedOut |= await RefreshEnvMatchMarksAsync(() => generation == _matchScanGeneration && !_isDisposed);

                if (generation == _matchScanGeneration)
                    ViewModel?.SetMatchMarksPatternTimedOut(listOnlyTimedOut);
            }

            return;
        }

        if (document is null)
        {
            InvalidateMarksCache();
            ClearDocumentMatchVisuals();
            return;
        }

        string pattern = GetSearchPattern(viewModel, out System.Text.RegularExpressions.RegexOptions regexOptions);

        if (IsMarksCacheValid(document, pattern, regexOptions))
        {
            ApplyDocumentMatches(document, _marksSpans);

            // a document-only refresh that is already cached must not clear a timeout
            // reported by the list strips, which this pass is not recomputing
            if (!includeLists || generation != _matchScanGeneration)
                return;

            bool cachedListTimedOut = await RefreshTagMatchMarksAsync(() => generation == _matchScanGeneration && !_isDisposed);
            cachedListTimedOut |= await RefreshEnvMatchMarksAsync(() => generation == _matchScanGeneration && !_isDisposed);

            if (generation == _matchScanGeneration)
                ViewModel?.SetMatchMarksPatternTimedOut(cachedListTimedOut);

            return;
        }

        // read the version first: CreateSnapshot is the one thread-safe call, and an edit that
        // lands between the two reads makes the version check below reject the scan.
        // the snapshot is immutable, so its text can be scanned off the UI thread
        ICSharpCode.AvalonEdit.Document.ITextSourceVersion version = document.Version;
        ICSharpCode.AvalonEdit.Document.ITextSource snapshot = document.CreateSnapshot();

        MatchScanResult result = await Task.Run(() => ScanMatches(snapshot.Text, pattern, regexOptions));

        if (_isDisposed || generation != _matchScanGeneration)
            return;

        viewModel = ViewModel;
        document = ConfigurationTextEditor?.Document;

        if (viewModel is null || document is null || string.IsNullOrEmpty(viewModel.SearchText))
        {
            InvalidateMarksCache();
            ClearDocumentMatchVisuals();
            return;
        }

        string currentPattern = GetSearchPattern(viewModel, out System.Text.RegularExpressions.RegexOptions currentOptions);

        // the user kept typing, or the editor swapped in another node's document
        if (!string.Equals(currentPattern, pattern, StringComparison.Ordinal)
            || currentOptions != regexOptions
            || !ReferenceEquals(document.Version, version))
            return;

        bool listTimedOut = false;

        if (result.TimedOut || result.Invalid)
        {
            InvalidateMarksCache();
            ClearDocumentMatchVisuals();
            listTimedOut = result.TimedOut;
        }
        else
        {
            _marksSpans = result.Spans;
            _marksPattern = pattern;
            _marksRegexOptions = regexOptions;
            _marksDocumentVersion = version;
            _marksCacheValid = true;
            ApplyDocumentMatches(document, result.Spans);
        }

        if (includeLists && generation == _matchScanGeneration)
        {
            listTimedOut |= await RefreshTagMatchMarksAsync(() => generation == _matchScanGeneration && !_isDisposed);
            listTimedOut |= await RefreshEnvMatchMarksAsync(() => generation == _matchScanGeneration && !_isDisposed);
        }

        if (generation == _matchScanGeneration)
            ViewModel?.SetMatchMarksPatternTimedOut(listTimedOut);
    }

    /// <summary>
    /// True when <paramref name="document"/>, <paramref name="pattern"/> and <paramref name="regexOptions"/>
    /// are still the inputs the cached spans were computed from
    /// </summary>
    private bool IsMarksCacheValid(ICSharpCode.AvalonEdit.Document.TextDocument document, string pattern, System.Text.RegularExpressions.RegexOptions regexOptions)
    {
        // the document version instance changes on every edit, so reference equality
        // means "no edits since the cached hits were calculated"
        return _marksCacheValid
            && _marksPattern == pattern
            && _marksRegexOptions == regexOptions
            && document.Version is not null
            && ReferenceEquals(document.Version, _marksDocumentVersion);
    }

    /// <summary>
    /// Outcome of a background match. <see cref="Spans"/> is null when the pattern is broken or timed out.
    /// </summary>
    private readonly struct MatchScanResult
    {
        public MatchScanResult(System.Collections.Generic.List<MarkSpan> spans, bool invalid, bool timedOut)
        {
            Spans = spans;
            Invalid = invalid;
            TimedOut = timedOut;
        }

        public System.Collections.Generic.List<MarkSpan> Spans { get; }
        public bool Invalid { get; }
        public bool TimedOut { get; }
    }

    /// <summary>
    /// Scans <paramref name="text"/> off the UI thread. The match collection stays inside this method;
    /// only the small spans are returned.
    /// </summary>
    private static MatchScanResult ScanMatches(string text, string pattern, System.Text.RegularExpressions.RegexOptions regexOptions)
    {
        try
        {
            System.Collections.Generic.List<MarkSpan> spans = new();

            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(text, pattern, regexOptions, TelescopeConstants.Filter.MatchTimeout))
                spans.Add(new MarkSpan(match.Index, match.Length, match.Value));

            return new MatchScanResult(spans, invalid: false, timedOut: false);
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return new MatchScanResult(null, invalid: false, timedOut: true);
        }
        catch (System.ArgumentException)
        {
            return new MatchScanResult(null, invalid: true, timedOut: false);
        }
    }

    /// <summary>
    /// Paints the cached hits into the editor and onto the scrollbar strip
    /// </summary>
    private void ApplyDocumentMatches(ICSharpCode.AvalonEdit.Document.TextDocument document, System.Collections.Generic.IReadOnlyList<MarkSpan> matches)
    {
        MatchMarksCanvas.Children.Clear();

        if (matches is null)
        {
            ClearDocumentMatchVisuals();
            return;
        }

        // the yellow background behind the hits inside the editor;
        // redraw only when the highlighter state actually changed
        if (!ReferenceEquals(_appliedHighlightSpans, matches))
        {
            _appliedHighlightSpans = matches;
            _matchHighlightTransformer?.SetMatches((Brush)FindResource("HighlightBrush"), matches);
            ConfigurationTextEditor.TextArea.TextView.Redraw();
        }

        double usableHeight = Math.Max(1, MatchMarksCanvas.ActualHeight - 3);
        int totalLines = Math.Max(1, document.LineCount);
        Brush markBrush = (Brush)FindResource("HighlightBrush");

        // one mark per row of the strip, however many hits share it: a common term in a
        // large document has thousands of hits, and a visual per hit rebuilt the whole
        // strip (a Rectangle, a ToolTip and a handler each) on every refresh
        HashSet<double> drawnRows = new();

        foreach (MarkSpan match in matches)
        {
            if (drawnRows.Count >= MatchMarkRows.RowCount(usableHeight))
                break;

            int lineNumber = document.GetLineByOffset(match.Index).LineNumber;

            double top = MatchMarkRows.RowTop(lineNumber, totalLines, usableHeight);

            if (!drawnRows.Add(top))
                continue;

            System.Windows.Shapes.Rectangle mark = new()
            {
                Width = 5,
                Height = MatchMarkRows.MarkHeight,
                RadiusX = 1,
                RadiusY = 1,
                Fill = markBrush,
                Cursor = Cursors.Hand,
                ToolTip = match.Value,
                Tag = match
            };

            Canvas.SetTop(mark, top);
            Canvas.SetLeft(mark, 0);

            mark.MouseLeftButtonDown += MatchMark_Click;

            MatchMarksCanvas.Children.Add(mark);
        }
    }

    /// <summary>
    /// Removes the editor highlights and the scrollbar marks without touching the cache
    /// </summary>
    private void ClearDocumentMatchVisuals()
    {
        _appliedHighlightSpans = null;
        _matchHighlightTransformer?.SetMatches(null, null);
        ConfigurationTextEditor?.TextArea.TextView.Redraw();
        MatchMarksCanvas.Children.Clear();
    }

    /// <summary>
    /// Drops the cached document hits
    /// </summary>
    private void InvalidateMarksCache()
    {
        _marksCacheValid = false;
        _marksSpans = null;
        _marksDocumentVersion = null;
        _marksPattern = null;
    }

    /// <summary>
    /// Scrolls the editor to the hit behind the clicked mark and selects it
    /// </summary>
    private void MatchMark_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is MarkSpan match)
        {
            ConfigurationTextEditor.Select(match.Index, match.Length);
            ICSharpCode.AvalonEdit.Document.TextLocation location = ConfigurationTextEditor.Document.GetLocation(match.Index);
            ConfigurationTextEditor.ScrollToLine(location.Line);
            ConfigurationTextEditor.Focus();
        }
    }

    /// <summary>
    /// Refreshes the match marks strip of the Tags list.
    /// Returns true when the pattern exceeded its match timeout.
    /// <paramref name="stillCurrent"/> is checked after the off-thread scan so a stale pass does not paint.
    /// </summary>
    private Task<bool> RefreshTagMatchMarksAsync(Func<bool> stillCurrent = null)
    {
        if (ViewModel == null || !SearchScopeHighlights.Tags(ViewModel.SelectedFilterOptions))
        {
            TagMatchMarksCanvas.Children.Clear();
            return Task.FromResult(false);
        }

        return RefreshListMatchMarksAsync(
            TagMatchMarksCanvas,
            TagsListView,
            ViewModel.SelectedNode?.Tags,
            SearchScopeHighlights.TagKeys(ViewModel.SelectedFilterOptions),
            SearchScopeHighlights.TagValues(ViewModel.SelectedFilterOptions),
            stillCurrent);
    }

    /// <summary>
    /// Refreshes the match marks strip of the Environment Variables list.
    /// Returns true when the pattern exceeded its match timeout.
    /// </summary>
    private Task<bool> RefreshEnvMatchMarksAsync(Func<bool> stillCurrent = null)
    {
        if (ViewModel == null || !SearchScopeHighlights.EnvironmentVariables(ViewModel.SelectedFilterOptions))
        {
            EnvMatchMarksCanvas.Children.Clear();
            return Task.FromResult(false);
        }

        return RefreshListMatchMarksAsync(
            EnvMatchMarksCanvas,
            EnvVarsListView,
            ViewModel.SelectedNode?.EnvironmentVariables,
            SearchScopeHighlights.EnvironmentKeys(ViewModel.SelectedFilterOptions),
            SearchScopeHighlights.EnvironmentValues(ViewModel.SelectedFilterOptions),
            stillCurrent);
    }

    /// <summary>
    /// Draws the match marks for a key/value list(Tags or Environment variables);
    /// the marks are positioned by the item index, clicking a mark scrolls the list to the matching item.
    /// The regex runs off the UI thread. Returns true when the pattern exceeded its match timeout.
    /// </summary>
    private async Task<bool> RefreshListMatchMarksAsync(Canvas canvas, System.Windows.Controls.ListBox list, System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, string>> items, bool includeKeys, bool includeValues, Func<bool> stillCurrent)
    {
        canvas.Children.Clear();

        MainWindowViewModel viewModel = ViewModel;

        if (viewModel is null || items is null || string.IsNullOrEmpty(viewModel.SearchText) || (!includeKeys && !includeValues))
            return false;

        string pattern = GetSearchPattern(viewModel, out System.Text.RegularExpressions.RegexOptions regexOptions);

        // keys and values are concatenated separately, the same way the filter matcher
        // counts them, and only the sides that are in scope are included
        System.Text.StringBuilder text = new();
        var ranges = new System.Collections.Generic.List<(int itemIndex, int start, int end)>();

        int position = 0;
        int itemIndex = 0;

        foreach (var item in items)
        {
            int start = position;

            if (includeKeys)
            {
                text.Append(item.Key ?? string.Empty);
                position += item.Key?.Length ?? 0;
                text.Append('\n');
                position++;
            }

            if (includeValues)
            {
                text.Append(item.Value ?? string.Empty);
                position += item.Value?.Length ?? 0;
                text.Append('\n');
                position++;
            }

            ranges.Add((itemIndex, start, position));
            itemIndex++;
        }

        string haystack = text.ToString();
        MatchScanResult result = await Task.Run(() => ScanMatches(haystack, pattern, regexOptions));

        if (stillCurrent != null && !stillCurrent())
            return false;

        if (_isDisposed || ViewModel is null || string.IsNullOrEmpty(ViewModel.SearchText))
            return false;

        string currentPattern = GetSearchPattern(ViewModel, out System.Text.RegularExpressions.RegexOptions currentOptions);

        if (!string.Equals(currentPattern, pattern, StringComparison.Ordinal) || currentOptions != regexOptions)
            return false;

        if (result.TimedOut)
        {
            ViewModel.SetMatchMarksPatternTimedOut(true);
            return true;
        }

        if (result.Invalid || result.Spans is null)
            return false;

        double usableHeight = Math.Max(1, canvas.ActualHeight - 3);
        int totalItems = Math.Max(1, ranges.Count);
        Brush markBrush = (Brush)FindResource("HighlightBrush");

        // one mark per row of the strip: several hits inside one item share its mark
        HashSet<double> drawnRows = new();

        foreach (MarkSpan match in result.Spans)
        {
            int ownerIndex = 0;

            for (int i = 0; i < ranges.Count; i++)
            {
                if (ranges[i].start <= match.Index)
                    ownerIndex = ranges[i].itemIndex;
                else
                    break;
            }

            double top = MatchMarkRows.RowTop(ownerIndex + 0.5, totalItems, usableHeight);

            if (!drawnRows.Add(top))
                continue;

            System.Windows.Shapes.Rectangle mark = new()
            {
                Width = 5,
                Height = MatchMarkRows.MarkHeight,
                RadiusX = 1,
                RadiusY = 1,
                Fill = markBrush,
                Cursor = Cursors.Hand,
                ToolTip = match.Value,
            };

            Canvas.SetTop(mark, top);
            Canvas.SetLeft(mark, 0);

            int capturedIndex = ownerIndex;
            mark.MouseLeftButtonDown += (sender, args) =>
            {
                if (capturedIndex >= 0 && capturedIndex < list.Items.Count)
                    list.ScrollIntoView(list.Items[capturedIndex]);
            };

            canvas.Children.Add(mark);
        }

        return false;
    }

    #region Event handlers

    private void MainWindowControl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.E && Keyboard.Modifiers == ModifierKeys.Control)
        {
            TelescopeSearchControl.FocusInput();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Toggles the checkbox of the focused row from the keyboard. The checkbox is hidden
    /// until the row is hovered, so there is no way to tab to it.
    /// </summary>
    private void ResourceTreeView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None)
            return;

        if (FindRowContainer(e.OriginalSource as DependencyObject)?.DataContext is not ResourceNode node)
            return;

        if (node.Type == ResourceNodeType.Empty || node.Type == ResourceNodeType.Error)
            return;

        node.IsChecked = node.IsChecked != true;
        e.Handled = true;
    }

    private static TreeViewItem FindRowContainer(DependencyObject source)
    {
        for (DependencyObject current = source; current != null; current = ParentOf(current))
        {
            if (current is TreeViewItem container)
                return container;
        }

        return null;
    }

    private static DependencyObject ParentOf(DependencyObject child)
    {
        return child is Visual || child is System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(child)
            : LogicalTreeHelper.GetParent(child);
    }

    private void ConfigurationTextEditor_TextChanged(object sender, EventArgs e) => RefreshMatchMarks();

    /// <summary>
    /// Recalculates the marks when the editor document is replaced: the document binding
    /// swaps in the full JSON when the selected node's data materializes, and AvalonEdit
    /// does not raise TextChanged on a document swap - without this the marks and the
    /// highlighter stay computed against the pre-materialization document
    /// </summary>
    private void ConfigurationTextEditorTextArea_DocumentChanged(object sender, EventArgs e) => RefreshMatchMarks();

    private void MatchMarksCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RefreshMatchMarks();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "Async event handler")]
    private async void TagMatchMarksCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        try
        {
            await RefreshTagMatchMarksAsync(() => !_isDisposed);
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "Async event handler")]
    private async void EnvMatchMarksCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        try
        {
            await RefreshEnvMatchMarksAsync(() => !_isDisposed);
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    private void FilterOptionsPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            ViewModel?.ToggleFilterOptionsVisibilityCommand.Execute(false);
    }

    /// <summary>
    /// Stops the work that would keep the control alive while it is detached from the
    /// window: the tool window is hidden/re-docked on every auto-hide toggle, so this
    /// runs much more often than Dispose
    /// </summary>
    private void MainWindowControl_Unloaded(object sender, RoutedEventArgs e)
    {
        // a running DispatcherTimer is rooted by the dispatcher and holds this control
        // through its Tick handler - stop it on unload so the control does not stay
        // alive until the next tick when the tool window is closed during a resize
        _resizeTimer.Stop();
        _matchScanTimer.Stop();

        // in-flight loadings keep the tree and the Azure SDK resources alive through
        // their async continuations; they are restarted on the next Loaded if needed
        if (ViewModel?.IsBusy == true)
        {
            _loadingCancelledOnUnload = true;
            ViewModel.CancelLoading();
        }

        ClearSearchHighlights();
    }

    private void MainWindowControl_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isDisposed)
            return;

        _resizeTimer.IsEnabled = true;
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    /// <summary>
    /// Drops the cached search matches and the highlights; the match collection keeps
    /// a copy of the whole document text alive, which can be a large object heap entry
    /// </summary>
    private void ClearSearchHighlights()
    {
        CancelPendingMatchScan();
        InvalidateMarksCache();
        _appliedHighlightSpans = null;
        _matchHighlightTransformer?.SetMatches(null, null);
        MatchMarksCanvas.Children.Clear();
        TagMatchMarksCanvas.Children.Clear();
        EnvMatchMarksCanvas.Children.Clear();
    }

    private void ViewModel_FilterSettingsChanged(object sender, ActiveFilterOptions e)
    {
        try
        {
            FilterSettings filterSettings = new(e);
            UserSettingsService.Instance.SetSetting(filterSettings);
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    private void ViewModel_ContentCacheRetentionChanged(object sender, ContentCacheRetention e)
    {
        try
        {
            ContentCacheRetentionSetting setting = new(e);
            UserSettingsService.Instance.SetSetting(setting);
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    void ResizeTimer_Tick(object sender, EventArgs e)
    {
        _resizeTimer.IsEnabled = false;

        try
        {
            WindowSizeSettings setting = new(new WindowSize { Height = this.ActualHeight, Width = this.ActualWidth });
            UserSettingsService.Instance.SetSetting(setting);
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    private void ContentGridSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        try
        {
            ContentGridWidthSetting setting = new(new ContentGridWidth { TreeColumnWidth = TreeGridColumn.Width.Value, ResourceDataColumnWidth = ResourceDataGridColumn.Width.Value });
            UserSettingsService.Instance.SetSetting(setting);
        }
        catch(Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "Async event handler")]
    private async void ViewModel_CopiedToClipboard(object sender, string e)
    {
        ClipboardPopup.PlacementTarget = e switch
        {
            "name" => CopyNameToClipboardButton,
            "data" => CopyDataToClipboardButton,
            "tree" => CopyNodesToClipboardButton,
            // copied straight from a list item(e.g. an environment variable) - the pane header is a neutral anchor
            _ => CopyNameToClipboardButton
        };
        ClipboardPopup.IsOpen = true;

        await Task.Delay(TelescopeConstants.Clipboard.PopupDefaultDisplayTime);

        if (_isDisposed)
            return;

        ClipboardPopup.IsOpen = false;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "Async event handler")]
    private async void MainWindowControl_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isDisposed)
            return;

        if (_hasLoaded)
        {
            // Loaded fires again when the tool window is shown after auto-hide or a
            // re-dock; do not reload the whole tree unless the previous load was
            // cancelled on unload and left it empty
            if (_loadingCancelledOnUnload && ViewModel?.ResourceNodes.Count == 0)
            {
                _loadingCancelledOnUnload = false;
                await ViewModel.OnLoadedAsync(null);
            }

            await RestoreSearchMarksAsync();

            return;
        }

        _hasLoaded = true;
        _loadingCancelledOnUnload = false;

        await ApplyUISettingAsync();
        ApplyFilterSettings();
        ApplyContentCacheRetentionSetting();
        LoadHighlighting();

        if (ViewModel != null)
            await ViewModel.OnLoadedAsync(null);
    }

    #endregion

    #region Methods

    /// <summary>
    /// Applies user settings to the nodes filter
    /// </summary>
    private void ApplyFilterSettings()
    {
        try
        {
            // set the grid splitter position
            FilterSettings filterSettings = UserSettingsService.Instance.GetSetting<FilterSettings>();
            if (filterSettings is not null)
            {
                ViewModel.SelectedFilterOptions = filterSettings.OriginalValue.FilterByOptions;
                ViewModel.IsCaseSensitive = filterSettings.OriginalValue.IsCaseSensitive;
            }
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    /// <summary>
    /// Applies the user setting of the content cache retention
    /// </summary>
    private void ApplyContentCacheRetentionSetting()
    {
        try
        {
            ContentCacheRetentionSetting setting = UserSettingsService.Instance.GetSetting<ContentCacheRetentionSetting>();
            if (setting is not null)
                ViewModel.SelectedContentCacheRetention = setting.OriginalValue;
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    /// <summary>
    /// Loads XSHD markup for highlighting
    /// </summary>
    private void LoadHighlighting()
    {
        try
        {
            if (ViewModel is null)
                return;

            using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Cats.Telescope.VsExtension.Resources.json.xshd");
            using var reader = new System.Xml.XmlTextReader(stream);
            ViewModel.HighlightingDefinition =
                ICSharpCode.AvalonEdit.Highlighting.Xshd.HighlightingLoader.Load(reader,
                ICSharpCode.AvalonEdit.Highlighting.HighlightingManager.Instance);
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    /// <summary>
    /// Applies user settings to the window like the grid splitter position etc.
    /// </summary>
    private async Task ApplyUISettingAsync()
    {
        if (_isDisposed)
            return;

        try
        {
            // set the grid splitter position
            ContentGridWidthSetting gridSettings = UserSettingsService.Instance.GetSetting<ContentGridWidthSetting>();
            if (gridSettings is not null)
                TreeGridColumn.Width = new GridLength(gridSettings.OriginalValue.TreeColumnWidth);

            // set the window size
            WindowSizeSettings windowSizeSettings = UserSettingsService.Instance.GetSetting<WindowSizeSettings>();
            if (windowSizeSettings is not null)
            {
                SizeChanged -= MainWindowControl_SizeChanged;

                await ViewModel.ToolWindowPane.SetThisWindowSizeAsync((int)windowSizeSettings.OriginalValue.Width, (int)windowSizeSettings.OriginalValue.Height);

                if (!_isDisposed)
                    SizeChanged += MainWindowControl_SizeChanged;
            }
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }

    #endregion

    /// <summary>
    /// Repaints the match marks and the editor highlights that the unload dropped.
    /// The tool window is unloaded and loaded again on every auto-hide toggle and re-dock,
    /// and nothing else asks for the scan: neither the search text nor the selection changed.
    /// </summary>
    private async Task RestoreSearchMarksAsync()
    {
        if (_isDisposed)
            return;

        try
        {
            // a cache miss waits out the debounce and rescans; an empty search only clears
            RefreshMatchMarks();
            await RefreshTagMatchMarksAsync(() => !_isDisposed);
            await RefreshEnvMatchMarksAsync(() => !_isDisposed);
        }
        catch (Exception ex)
        {
            ex.LogAsync().Forget();
        }
    }
}