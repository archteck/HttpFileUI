using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using HttpFileUI.Core.Services.Syntax;

namespace HttpFileUI.Views;

/// <summary>
/// Colours a <see cref="TextEditor"/> from the spans of <see cref="SyntaxHighlighter"/>. The whole text is tokenized
/// again when the document changes (cheap for .http files and responses), and the brushes come from the
/// Syntax*Brush resources of the current light or dark theme.
/// </summary>
internal sealed class SyntaxColorizer : DocumentColorizingTransformer
{
    private readonly TextEditor _editor;
    private readonly Dictionary<SyntaxKind, IBrush?> _brushes = [];
    private IReadOnlyList<SyntaxSpan> _spans = [];
    private int[] _maxEnd = [];
    private ITextSourceVersion? _version;
    private TextDocument? _document;
    private SyntaxLanguage _language;

    private SyntaxColorizer(TextEditor editor, SyntaxLanguage language)
    {
        _editor = editor;
        _language = language;
        editor.ActualThemeVariantChanged += (_, _) =>
        {
            _brushes.Clear();
            editor.TextArea.TextView.Redraw();
        };
    }

    public static SyntaxColorizer Attach(TextEditor editor, SyntaxLanguage language)
    {
        ArgumentNullException.ThrowIfNull(editor);
        var colorizer = new SyntaxColorizer(editor, language);
        editor.TextArea.TextView.LineTransformers.Add(colorizer);
        return colorizer;
    }

    public SyntaxLanguage Language
    {
        get => _language;
        set
        {
            if (_language == value)
            {
                return;
            }

            _language = value;
            _version = null;
            _editor.TextArea.TextView.Redraw();
        }
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        Refresh(CurrentContext.Document);
        if (_spans.Count == 0)
        {
            return;
        }

        var lineStart = line.Offset;
        var lineEnd = line.EndOffset;

        // The first span that starts at or after the line, then back over earlier spans that still reach into it.
        var lo = 0;
        var hi = _spans.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_spans[mid].Start < lineStart)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        var first = lo;
        while (first > 0 && _maxEnd[first - 1] > lineStart)
        {
            first--;
        }

        for (var i = first; i < _spans.Count && _spans[i].Start < lineEnd; i++)
        {
            var span = _spans[i];
            var start = Math.Max(span.Start, lineStart);
            var end = Math.Min(span.End, lineEnd);
            if (end <= start || Brush(span.Kind) is not { } brush)
            {
                continue;
            }

            var bold = span.Kind is SyntaxKind.Method or SyntaxKind.Separator;
            ChangeLinePart(start, end, element =>
            {
                element.TextRunProperties.SetForegroundBrush(brush);
                if (bold)
                {
                    var typeface = element.TextRunProperties.Typeface;
                    element.TextRunProperties.SetTypeface(new Typeface(typeface.FontFamily, typeface.Style, FontWeight.SemiBold));
                }
            });
        }
    }

    private void Refresh(TextDocument document)
    {
        var version = document.Version;
        if (ReferenceEquals(document, _document) && _version is not null && version is not null
            && _version.BelongsToSameDocumentAs(version) && _version.CompareAge(version) == 0)
        {
            return;
        }

        _document = document;
        _version = version;
        _spans = SyntaxHighlighter.Highlight(document.Text, _language);
        _maxEnd = new int[_spans.Count];
        var max = 0;
        for (var i = 0; i < _spans.Count; i++)
        {
            max = Math.Max(max, _spans[i].End);
            _maxEnd[i] = max;
        }
    }

    private IBrush? Brush(SyntaxKind kind)
    {
        if (!_brushes.TryGetValue(kind, out var brush))
        {
            brush = _editor.TryFindResource($"Syntax{kind}Brush", _editor.ActualThemeVariant ?? ThemeVariant.Default, out var value)
                ? value as IBrush
                : null;
            _brushes[kind] = brush;
        }

        return brush;
    }
}
