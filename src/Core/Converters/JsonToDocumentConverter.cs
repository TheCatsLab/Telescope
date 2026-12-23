using ICSharpCode.AvalonEdit.Document;
using System;
using System.Globalization;
using System.Windows.Data;

namespace Cats.Telescope.VsExtension.Core.Converters
{
    internal class JsonToDocumentConverter : IValueConverter
    {
        // The binding re-evaluates whenever the view model re-raises SelectedNode (after a
        // details load, on a scope change), with the very same text. A new TextDocument per
        // evaluation made AvalonEdit rebuild the line index and reset the caret and the
        // selection each time, so the document is reused for the unchanged text.
        private string _documentText;
        private TextDocument _document;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string text && !string.IsNullOrWhiteSpace(text))
            {
                if (!ReferenceEquals(text, _documentText) || _document is null)
                {
                    _document = new TextDocument(text);
                    _documentText = text;
                }

                return _document;
            }

            return new TextDocument();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
