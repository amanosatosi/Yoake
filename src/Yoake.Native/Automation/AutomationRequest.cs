using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Yoake.Native.Automation;

// A small value view lets the baseline JSON path and native binary path share
// exactly the same host operation, coercion, provenance and undo code.
internal readonly struct AutomationArgument
{
    private readonly JsonElement _json;
    private readonly object? _value;
    private readonly bool _binary;

    private AutomationArgument(JsonElement value) { _json = value; _value = null; _binary = false; }
    internal AutomationArgument(object? value) { _json = default; _value = value; _binary = true; }
    public static implicit operator AutomationArgument(JsonElement value) => new(value);

    public JsonValueKind ValueKind => !_binary ? _json.ValueKind : _value switch
    {
        null => JsonValueKind.Null,
        bool b => b ? JsonValueKind.True : JsonValueKind.False,
        double => JsonValueKind.Number,
        string => JsonValueKind.String,
        Dictionary<string, AutomationArgument> => JsonValueKind.Object,
        _ => throw new InvalidOperationException("Invalid Automation argument.")
    };

    public string? GetString() => !_binary ? _json.GetString() : _value is null ? null : (string)_value;
    public double GetDouble() => !_binary ? _json.GetDouble() : (double)_value!;
    public int GetInt32() => !_binary ? _json.GetInt32() : checked((int)ExactInteger(GetDouble()));
    public long GetInt64() => !_binary ? _json.GetInt64() : checked((long)ExactInteger(GetDouble()));
    public bool GetBoolean() => !_binary ? _json.GetBoolean() : (bool)_value!;
    private static double ExactInteger(double value) => Math.Truncate(value) == value ? value : throw new FormatException("Expected an integer.");

    public bool TryGetProperty(string key, out AutomationArgument value)
    {
        if (_binary) return ((Dictionary<string, AutomationArgument>)_value!).TryGetValue(key, out value);
        if (_json.TryGetProperty(key, out var json)) { value = json; return true; }
        value = default; return false;
    }
    public AutomationArgument GetProperty(string key) => TryGetProperty(key, out var value) ? value : throw new KeyNotFoundException(key);

    public IEnumerable<(string Name, AutomationArgument Value)> EnumerateObject()
    {
        if (_binary)
        {
            foreach (var pair in (Dictionary<string, AutomationArgument>)_value!) yield return (pair.Key, pair.Value);
        }
        else
        {
            foreach (var pair in _json.EnumerateObject()) yield return (pair.Name, pair.Value);
        }
    }

    public override string ToString() => !_binary ? _json.ToString() : _value switch
    {
        null => "",
        double number => number.ToString("G14", CultureInfo.InvariantCulture),
        string text => text,
        bool boolean => boolean.ToString(),
        _ => throw new ArgumentException("Expected a scalar Automation argument.")
    };
}

// Private luabins 0.3 request tuple: operation string, argument table. Decode
// directly to values; do not round-trip through JSON. The native encoder and
// decoder use the shipping Windows x64 little-endian wire format.
internal static class AutomationRequest
{
    public static (string Operation, AutomationArgument Arguments) Decode(ReadOnlySpan<byte> bytes)
    {
        var reader = new Reader(bytes);
        if (reader.Byte() != 2) throw new ArgumentException("Invalid Automation request tuple.");
        var op = reader.Value(0);
        var args = reader.Value(0);
        if (op.ValueKind != JsonValueKind.String || args.ValueKind != JsonValueKind.Object || !reader.Done)
            throw new ArgumentException("Invalid Automation request.");
        return (op.GetString()!, args);
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _rest = bytes;
        private static readonly UTF8Encoding Utf8 = new(false, true);
        public bool Done => _rest.IsEmpty;
        private ReadOnlySpan<byte> Take(int length)
        {
            if (length < 0 || length > _rest.Length) throw new ArgumentException("Truncated Automation request.");
            var result = _rest[..length]; _rest = _rest[length..]; return result;
        }
        public byte Byte() => Take(1)[0];
        private int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        private double Number()
        {
            var n = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(Take(8)));
            return double.IsFinite(n) ? n : throw new ArgumentException("Non-finite host argument.");
        }
        public AutomationArgument Value(int depth)
        {
            if (depth > 250) throw new ArgumentException("Automation request nesting is too deep.");
            return Byte() switch
            {
                (byte)'-' => new AutomationArgument((object?)null),
                (byte)'0' => new AutomationArgument(false),
                (byte)'1' => new AutomationArgument(true),
                (byte)'N' => new AutomationArgument(Number()),
                (byte)'S' => new AutomationArgument(Utf8.GetString(Take(Int32()))),
                (byte)'T' => new AutomationArgument(Table(depth + 1)),
                _ => throw new ArgumentException("Unsupported Automation request type.")
            };
        }
        private Dictionary<string, AutomationArgument> Table(int depth)
        {
            int array = Int32(), hash = Int32();
            if (array < 0 || hash < 0 || (long)array + hash > _rest.Length / 2)
                throw new ArgumentException("Invalid Automation request table size.");
            var result = new Dictionary<string, AutomationArgument>(array + hash, StringComparer.Ordinal);
            for (int i = 0; i < array + hash; i++)
            {
                var key = Value(depth);
                if (key.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
                    throw new ArgumentException("Unsupported host table key.");
                result[key.ToString()] = Value(depth);
            }
            return result;
        }
    }
}
