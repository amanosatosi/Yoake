using System.Globalization;
using System.Text;

namespace Yoake.Core.Subtitles.Drawing;

public enum DrawingFormat { Legacy, Modern, Clip, InverseClip }
public enum ContourOperation { Add, Hole, Knockout }
public enum VectorSegmentKind { Line, Cubic, Quadratic, Arc, Spline, ExtendSpline, CloseSpline }

public readonly record struct VectorPoint(double X, double Y)
{
    public static VectorPoint operator +(VectorPoint a, VectorPoint b) => new(a.X + b.X, a.Y + b.Y);
    public static VectorPoint operator -(VectorPoint a, VectorPoint b) => new(a.X - b.X, a.Y - b.Y);
    public static VectorPoint operator *(VectorPoint a, double factor) => new(a.X * factor, a.Y * factor);
    public static VectorPoint Mix(VectorPoint a, VectorPoint b, double fraction) => a + (b - a) * fraction;
}

public readonly record struct VectorArc(double RadiusX, double RadiusY, double Rotation, bool LargeArc, bool Sweep);

public sealed class VectorSegment(VectorSegmentKind kind, params VectorPoint[] points)
{
    public VectorSegmentKind Kind { get; } = kind;
    public VectorPoint[] Points { get; } = points;
    public VectorArc Arc { get; set; }
    public VectorSegment Copy() => new(Kind, [.. Points]) { Arc = Arc };
}

public sealed class VectorContour(VectorPoint start, ContourOperation operation = ContourOperation.Add, bool closePrevious = true)
{
    public VectorPoint Start { get; set; } = start;
    public ContourOperation Operation { get; set; } = operation;
    // Mangetsu closes the previous contour on m / prefixed m. n keeps
    // that outline open when the operation has not changed.
    public bool ClosePrevious { get; set; } = closePrevious;
    public List<VectorSegment> Segments { get; } = [];
    public VectorPoint Pen => Segments.LastOrDefault(segment => segment.Points.Length > 0)?.Points[^1] ?? Start;
    public VectorContour Copy()
    {
        var copy = new VectorContour(Start, Operation, ClosePrevious);
        copy.Segments.AddRange(Segments.Select(segment => segment.Copy()));
        return copy;
    }
}

public sealed class DrawingComponent
{
    public string Name { get; set; } = "";
    public bool Hidden { get; set; }
    public bool Locked { get; set; }
    // The override block stores component paint and transforms as ASS. Keep
    // opaque tags and their order for effects this editor does not interpret.
    public string Overrides { get; set; } = "";
    public List<VectorContour> Contours { get; } = [];
    internal string? OriginalPath { get; set; }
    internal string? OriginalGeometry { get; set; }

    public DrawingComponent Copy()
    {
        var copy = new DrawingComponent { Name = Name, Hidden = Hidden, Locked = Locked,
            Overrides = Overrides, OriginalPath = OriginalPath, OriginalGeometry = OriginalGeometry };
        copy.Contours.AddRange(Contours.Select(contour => contour.Copy()));
        return copy;
    }
}

public sealed class VectorDrawing(DrawingFormat format, int scale = 1)
{
    public DrawingFormat Format { get; set; } = format;
    public int Scale { get; set; } = scale;
    public List<DrawingComponent> Components { get; } = [];
    public bool IsClip => Format is DrawingFormat.Clip or DrawingFormat.InverseClip;
    public double ScriptScale => Format == DrawingFormat.Modern ? 1 : Math.ScaleB(1, 1 - Scale);
    public VectorDrawing Copy()
    {
        var copy = new VectorDrawing(Format, Scale);
        copy.Components.AddRange(Components.Select(component => component.Copy()));
        return copy;
    }
}

public sealed class DrawingSyntaxException(int position, string message)
    : FormatException($"Column {position + 1}: {message}")
{
    public int Position { get; } = position;
}

public static class VectorDrawingSource
{
    public static VectorDrawing Parse(string source, DrawingFormat format, int scale = 1)
    {
        if (scale < 1 || scale > 30) throw new ArgumentOutOfRangeException(nameof(scale));
        var drawing = new VectorDrawing(format, scale);
        var position = 0;
        do
        {
            var component = new DrawingComponent();
            var start = position;
            while (position < source.Length && source[position] == '{')
            {
                var end = source.IndexOf('}', position + 1);
                if (format != DrawingFormat.Modern || end < 0)
                    throw new DrawingSyntaxException(position, format == DrawingFormat.Modern
                        ? "Close the paint override block." : "Paint blocks require a modern drawing group.");
                position = end + 1;
            }
            component.Overrides = source[start..position];
            if (AssSyntax.Tags(component.Overrides).Any(tag =>
                tag.Name is "draw" or "p" && int.TryParse(component.Overrides.AsSpan(tag.ValueStart, tag.End - tag.ValueStart),
                    CultureInfo.InvariantCulture, out var mode) && (tag.Name == "draw" ? mode == 0 : mode > 0)))
                throw new DrawingSyntaxException(start, "Change drawing format outside the component source.");
            var next = source.IndexOf('{', position);
            if (next < 0) next = source.Length;
            component.OriginalPath = source[position..next];
            ParsePath(source.AsSpan(position, next - position), position, format, component.Contours);
            component.OriginalGeometry = SerializePath(component);
            drawing.Components.Add(component);
            position = next;
        } while (position < source.Length);
        return drawing;
    }

    public static string Serialize(VectorDrawing drawing)
    {
        var output = new StringBuilder();
        for (var i = 0; i < drawing.Components.Count; i++)
        {
            var component = drawing.Components[i];
            var geometry = SerializePath(component);
            output.Append(i > 0 && component.Overrides.Length == 0 ? "{}" : component.Overrides);
            var original = component.OriginalPath;
            if (geometry == component.OriginalGeometry) output.Append(original);
            else if (original is not null && original.AsSpan().Trim().Length > 0)
            {
                output.Append(original.AsSpan(0, original.Length - original.AsSpan().TrimStart().Length));
                output.Append(geometry);
                output.Append(original.AsSpan(original.AsSpan().TrimEnd().Length));
            }
            else output.Append(geometry);
        }
        return output.ToString();
    }

    private static void ParsePath(ReadOnlySpan<char> path, int offset, DrawingFormat format, List<VectorContour> contours)
    {
        var lexer = new PathLexer(path, offset);
        VectorContour? current = null;
        var activeSpline = false;
        while (lexer.NextCommand(out var command, out var operation))
        {
            if (operation != ContourOperation.Add && format != DrawingFormat.Modern)
                throw lexer.Error("Holes and knockouts require a modern drawing.");
            if (command is 'm' or 'n')
            {
                do
                {
                    current = new(lexer.Point(), operation, command == 'm');
                    contours.Add(current);
                } while (lexer.HasNumber);
                activeSpline = false;
                continue;
            }
            if (current is null || operation != current.Operation)
                throw lexer.Error("Start this operation with its own move command.");
            if (format == DrawingFormat.Legacy && command is 'q' or 'a')
                throw lexer.Error("Quadratic and arc commands require a modern drawing or vector clip.");
            if (command is 'p' or 'c' && !activeSpline)
                throw lexer.Error("Start a B-spline before extending or closing it.");
            if (command == 'c')
            {
                current.Segments.Add(new(VectorSegmentKind.CloseSpline));
                activeSpline = false;
                continue;
            }
            do
            {
                var segment = command switch
                {
                    'l' => new VectorSegment(VectorSegmentKind.Line, lexer.Point()),
                    'b' => new VectorSegment(VectorSegmentKind.Cubic, lexer.Point(), lexer.Point(), lexer.Point()),
                    'q' => new VectorSegment(VectorSegmentKind.Quadratic, lexer.Point(), lexer.Point()),
                    'a' => lexer.Arc(),
                    's' => new VectorSegment(VectorSegmentKind.Spline, lexer.Point(), lexer.Point(), lexer.Point()),
                    'p' => new VectorSegment(VectorSegmentKind.ExtendSpline, lexer.Point()),
                    _ => throw lexer.Error("Unsupported drawing command.")
                };
                current.Segments.Add(segment);
                activeSpline = command is 's' or 'p';
                if (command == 's') command = 'p';
            } while (lexer.HasNumber);
        }
    }

    private static string SerializePath(DrawingComponent component)
    {
        var output = new StringBuilder();
        void Command(ContourOperation operation, char command)
        {
            if (output.Length > 0) output.Append(' ');
            if (operation != ContourOperation.Add) output.Append(operation == ContourOperation.Hole ? 'h' : 'k');
            output.Append(command);
        }
        void Number(double value) => output.Append(' ').Append(value.ToString("0.################", CultureInfo.InvariantCulture));
        void Point(VectorPoint point) { Number(point.X); Number(point.Y); }
        foreach (var contour in component.Contours)
        {
            Command(contour.Operation, contour.ClosePrevious ? 'm' : 'n');
            Point(contour.Start);
            foreach (var segment in contour.Segments)
            {
                Command(contour.Operation, segment.Kind switch
                {
                    VectorSegmentKind.Line => 'l', VectorSegmentKind.Cubic => 'b', VectorSegmentKind.Quadratic => 'q',
                    VectorSegmentKind.Arc => 'a', VectorSegmentKind.Spline => 's', VectorSegmentKind.ExtendSpline => 'p',
                    VectorSegmentKind.CloseSpline => 'c', _ => throw new InvalidOperationException()
                });
                if (segment.Kind == VectorSegmentKind.Arc)
                {
                    Number(segment.Arc.RadiusX); Number(segment.Arc.RadiusY); Number(segment.Arc.Rotation);
                    Number(segment.Arc.LargeArc ? 1 : 0); Number(segment.Arc.Sweep ? 1 : 0);
                }
                foreach (var point in segment.Points) Point(point);
            }
        }
        return output.ToString();
    }

    private ref struct PathLexer
    {
        private readonly ReadOnlySpan<char> _path;
        private readonly int _offset;
        private int _position;
        public PathLexer(ReadOnlySpan<char> path, int offset)
        {
            _path = path;
            _offset = offset;
            _position = 0;
        }
        public DrawingSyntaxException Error(string message) => new(_offset + _position, message);
        private void SkipSpace() { while (_position < _path.Length && char.IsWhiteSpace(_path[_position])) _position++; }
        public bool HasNumber
        {
            get { SkipSpace(); return _position < _path.Length && (char.IsAsciiDigit(_path[_position]) || _path[_position] is '+' or '-' or '.'); }
        }
        public bool NextCommand(out char command, out ContourOperation operation)
        {
            SkipSpace();
            command = '\0';
            operation = ContourOperation.Add;
            if (_position == _path.Length) return false;
            if (_path[_position] is 'h' or 'k')
                operation = _path[_position++] == 'h' ? ContourOperation.Hole : ContourOperation.Knockout;
            if (_position == _path.Length || !"mnlbqaspc".Contains(_path[_position]))
                throw Error("Expected m, n, l, b, q, a, s, p or c.");
            command = _path[_position++];
            return true;
        }
        private double Number()
        {
            SkipSpace();
            var start = _position;
            while (_position < _path.Length && (char.IsAsciiDigit(_path[_position]) || _path[_position] is '+' or '-' or '.' or 'e' or 'E'))
                _position++;
            if (!double.TryParse(_path[start.._position], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
                !double.IsFinite(number) || Math.Abs(number) > 16_000_000)
                throw new DrawingSyntaxException(_offset + start, "Expected a finite drawing coordinate.");
            return number;
        }
        public VectorPoint Point() => new(Number(), Number());
        public VectorSegment Arc()
        {
            var rx = Number(); var ry = Number(); var rotation = Number(); var large = Number(); var sweep = Number();
            if (large is not (0 or 1) || sweep is not (0 or 1)) throw Error("Arc flags must be 0 or 1.");
            return new(VectorSegmentKind.Arc, Point()) { Arc = new(rx, ry, rotation, large == 1, sweep == 1) };
        }
    }
}
