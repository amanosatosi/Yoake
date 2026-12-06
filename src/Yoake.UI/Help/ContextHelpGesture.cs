namespace Yoake.UI.Help;

// Keep the key chord independent of the lifetime of a popup or a pointer press.
internal sealed class ContextHelpGesture
{
    private bool _used;
    public bool IsHeld { get; private set; }
    public bool IsInspecting => IsHeld && !_cancelled;
    private bool _cancelled;

    public bool PressKey()
    {
        if (IsHeld) return false;
        IsHeld = true;
        _used = _cancelled = false;
        return true;
    }

    public void Use() => _used = true;

    public bool ReleaseKey()
    {
        var introduce = IsHeld && !_used;
        Reset();
        return introduce;
    }

    public void Cancel()
    {
        _used = _cancelled = true;
    }

    public void Reset()
    {
        IsHeld = _used = _cancelled = false;
    }
}
