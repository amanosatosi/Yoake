using Avalonia.Input;
using Avalonia.Threading;

namespace Yoake.UI;

public partial class MainWindow
{
    private bool _menuLeftAltHeld, _menuRightAltHeld, _menuAltUsed;
    private long _menuAltReleaseGeneration;

    private void TrackMenuAltDown(KeyEventArgs args)
    {
        if (args.Key is Key.LeftAlt or Key.RightAlt)
        {
            // Repeated modifier key-down must not turn a used chord back
            // into a standalone menu tap.
            if (!_menuLeftAltHeld && !_menuRightAltHeld) _menuAltUsed = false;
            if (args.Key == Key.LeftAlt) _menuLeftAltHeld = true;
            else _menuRightAltHeld = true;
            _menuAltUsed |= _menuRightAltHeld ||
                (args.KeyModifiers & ~KeyModifiers.Alt) != KeyModifiers.None ||
                (_model?.FastActorEnabled == true && _model.FastActorMode == "Nanashi" &&
                 LineActor.IsKeyboardFocusWithin);
            return;
        }

        if (_menuLeftAltHeld || _menuRightAltHeld || args.KeyModifiers.HasFlag(KeyModifiers.Alt))
            _menuAltUsed = true;
    }

    private void TrackMenuAltUp(KeyEventArgs args)
    {
        if (args.Key is not (Key.LeftAlt or Key.RightAlt)) return;

        if (args.Key == Key.LeftAlt) _menuLeftAltHeld = false;
        else _menuRightAltHeld = false;
        if (_menuAltUsed || args.Key == Key.RightAlt || _menuLeftAltHeld || _menuRightAltHeld ||
            (args.KeyModifiers & ~KeyModifiers.Alt) != KeyModifiers.None)
        {
            // Do not mark the routed event handled: Nanashi and alignment
            // commit on modifier release, and the framework must clear its
            // own access-key state. Only prevent automatic Menu.Open().
            EditorMenu.SuppressAltReleaseOpen = true;
            var generation = ++_menuAltReleaseGeneration;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation == _menuAltReleaseGeneration)
                    EditorMenu.SuppressAltReleaseOpen = false;
            }, DispatcherPriority.Input);
        }

        if (!_menuLeftAltHeld && !_menuRightAltHeld) _menuAltUsed = false;
    }

    private void CancelMenuAltTap()
    {
        // A shortcut can activate a dialog or another native window before
        // Alt is released. Ignore a late release when the editor regains focus.
        _menuAltUsed |= _menuLeftAltHeld || _menuRightAltHeld;
        _menuLeftAltHeld = _menuRightAltHeld = false;
    }
}
