namespace Yoake.UI;

/// <summary>
/// Tracks active IME preedit composition and recent preedit-commit transitions so
/// Enter keystrokes that confirm Japanese/Chinese/Korean IME candidates do not
/// prematurely trigger subtitle line navigation (e.g. EditCommitNext or FastActor accept)
/// on Linux (IBus/Fcitx5), macOS (Romaji/Pinyin), or Windows (Weasel/Rime).
/// </summary>
public sealed class ImeCompositionGuard
{
    public const double DefaultCommitGraceMilliseconds = 80.0;
    private readonly double _graceMs;
    private bool _composing;
    private double _lastCompositionEndedMs = double.NegativeInfinity;

    public ImeCompositionGuard(double graceMilliseconds = DefaultCommitGraceMilliseconds)
    {
        _graceMs = Math.Max(0, graceMilliseconds);
    }

    public bool IsComposing => _composing;

    public void ObservePreedit(string? preeditText, double nowMilliseconds)
    {
        var active = !string.IsNullOrEmpty(preeditText);
        if (active)
        {
            _composing = true;
            return;
        }
        if (_composing)
        {
            _composing = false;
            _lastCompositionEndedMs = nowMilliseconds;
        }
    }

    public bool ShouldSuppressEnter(string? currentPreeditText, double nowMilliseconds)
    {
        ObservePreedit(currentPreeditText, nowMilliseconds);
        if (_composing) return true;
        return (nowMilliseconds - _lastCompositionEndedMs) <= _graceMs;
    }

    public void Reset()
    {
        _composing = false;
        _lastCompositionEndedMs = double.NegativeInfinity;
    }
}
