namespace Yoake.Core.Media;

/// <summary>A source stream index, independent of the displayed ordinal or subtitle track number.</summary>
public sealed record AudioTrackInfo(int Index, string? Codec, int? Channels = null, string? Language = null, string? Title = null)
{
    public override string ToString()
    {
        var fields = new[] { $"Track {Index}", Codec, Channels is { } channels ? channels == 1 ? "1 channel" : $"{channels} channels" : null, Language, Title };
        return string.Join(" · ", fields.Where(field => !string.IsNullOrWhiteSpace(field)));
    }
}
