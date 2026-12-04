using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using Yoake.Core.Fonts;

namespace Yoake.UI.Fonts;

internal sealed class FontFacePreview : Control, IDisposable
{
    private sealed class PreviewCollection : FontCollectionBase
    {
        public const string ExactFamily = "Yoake Exact Preview";
        public override Uri Key { get; } = new("fonts:yoake-preview-" + Guid.NewGuid().ToString("N"));
        public GlyphTypeface? Face { get; set; }

        public override bool TryGetGlyphTypeface(string familyName, FontStyle style, FontWeight weight, FontStretch stretch,
            [NotNullWhen(true)] out GlyphTypeface? glyphTypeface)
        {
            if (familyName.Equals(ExactFamily, StringComparison.Ordinal) && Face is { } exact)
            {
                glyphTypeface = exact;
                return true;
            }
            return base.TryGetGlyphTypeface(familyName, style, weight, stretch, out glyphTypeface);
        }
    }

    private sealed record FaceSource(Typeface Typeface, GlyphTypeface Glyph, IFontCollection? Collection);
    private FaceSource? _source;
    private TextLayout? _layout;
    private double _width;
    private string _text = "";
    private string? _language;
    private double _size;
    public string Message { get; private set; } = "";
    public event EventHandler? MessageChanged;

    public async Task<bool> LoadAsync(CatalogFamily family, CatalogFace face, CancellationToken token)
    {
        Clear();
        var source = await Task.Run(() => Open(family, face, token), token);
        if (source is null) return false;
        if (token.IsCancellationRequested)
        {
            source.Collection?.Dispose();
            token.ThrowIfCancellationRequested();
        }
        if (source.Collection is { } collection) FontManager.Current.AddFontCollection(collection);
        _source = source;
        InvalidateMeasure();
        InvalidateVisual();
        return true;
    }

    private static FaceSource? Open(CatalogFamily family, CatalogFace face, CancellationToken token)
    {
        if (face.File is null && face.Attachment is null && face.SourceBytes is null)
        {
            var typeface = new Typeface(family.Name, (FontStyle)face.Style, (FontWeight)face.Weight, (FontStretch)face.Width);
            var system = FontManager.Current.SystemFonts;
            return system.TryGetGlyphTypeface(family.Name, typeface.Style, typeface.Weight, typeface.Stretch, out var glyph) &&
                FontCatalogService.IsExactFamily(glyph, family.Name) && glyph.Style == typeface.Style &&
                glyph.Weight == typeface.Weight && glyph.Stretch == typeface.Stretch &&
                glyph.PlatformTypeface.FontSimulations == FontSimulations.None ? new(typeface, glyph, null) : null;
        }

        using Stream stream = face.File is { } path ? FontCatalogService.OpenFile(path)
            : new MemoryStream(face.SourceBytes ?? face.Attachment!.Decode(token), writable: false);
        using var preview = OpenTypeMetadata.OpenPreviewFace(stream, face.Index, token);
        var collection = new PreviewCollection();
        try
        {
            if (collection.TryAddGlyphTypeface(preview, out var glyph))
            {
                collection.Face = glyph;
                var typeface = new Typeface(new FontFamily(collection.Key + "#" + PreviewCollection.ExactFamily),
                    glyph.Style, glyph.Weight, glyph.Stretch);
                return new(typeface, glyph, collection);
            }
        }
        catch
        {
            ((IDisposable)collection).Dispose();
            throw;
        }
        ((IDisposable)collection).Dispose();
        return null;
    }

    public void SetSample(string text, double size, string? language)
    {
        // Keep edit-driven layout work bounded even when the whole clipboard is pasted.
        _text = string.Concat(text.EnumerateRunes().Take(512).Select(rune => rune.ToString()));
        _size = size;
        _language = language;
        ResetLayout();
    }

    public void ResetLayout()
    {
        _layout?.Dispose();
        _layout = null;
        _width = -1;
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void Clear()
    {
        ResetLayout();
        if (_source?.Collection is { } collection) FontManager.Current.RemoveFontCollection(collection.Key);
        _source = null;
        SetMessage("");
    }

    public void Dispose() => Clear();

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? Math.Max(1, availableSize.Width) : 480;
        if (_width != width) BuildLayout(width);
        return new(Math.Min(width, _layout?.Width ?? 0), _layout?.Height ?? 0);
    }

    private void BuildLayout(double width)
    {
        _layout?.Dispose();
        _layout = null;
        _width = width;
        if (_source is not { } source || string.IsNullOrWhiteSpace(_text)) return;
        var missing = _text.EnumerateRunes().Where(rune => !Rune.IsControl(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format &&
            rune.Value is not (>= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF) &&
            !source.Glyph.CharacterToGlyphMap.ContainsGlyph(rune.Value)).Distinct().Take(9).ToArray();
        if (missing.Length > 0)
        {
            SetMessage("Missing glyphs: " + string.Join(", ", missing.Take(8).Select(rune => $"U+{rune.Value:X4}"))
                + (missing.Length == 9 ? " …" : "") + ". Try another face or edit the sample.");
            return;
        }

        try
        {
            var brush = this.TryFindResource("IconForegroundBrush", ActualThemeVariant, out var value) && value is IBrush foreground
                ? foreground : Brushes.Gray;
            CultureInfo? culture = null;
            if (_language is not null)
                try { culture = CultureInfo.GetCultureInfo(_language); } catch (CultureNotFoundException) { }
            var properties = new GenericTextRunProperties(source.Typeface, _size, foregroundBrush: brush, cultureInfo: culture);
            var layout = new TextLayout(_text, source.Typeface, _size, brush, textWrapping: TextWrapping.Wrap,
                flowDirection: culture?.TextInfo.IsRightToLeft == true ? FlowDirection.RightToLeft : FlowDirection,
                maxWidth: width, textStyleOverrides: [new ValueSpan<TextRunProperties>(0, _text.Length, properties)]);
            if (layout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>()
                .Any(run => !ReferenceEquals(run.GlyphRun.GlyphTypeface, source.Glyph)))
            {
                layout.Dispose();
                SetMessage("The sample needs font fallback. Try another face or edit the sample.");
                return;
            }
            _layout = layout;
            SetMessage("");
        }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error))
        {
            SetMessage("This face could not render the sample.");
        }
    }

    private void SetMessage(string message)
    {
        if (Message == message) return;
        Message = message;
        MessageChanged?.Invoke(this, EventArgs.Empty);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        _layout?.Draw(context, default);
    }
}
