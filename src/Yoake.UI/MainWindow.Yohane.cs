using Yoake.UI.ViewModels;
using Yoake.UI.Yohane;

namespace Yoake.UI;

public partial class MainWindow
{
    public Task ShowAutomaticKaraokeAsync(MainWindowViewModel model, CancellationToken token) =>
        new YohaneWindow(model, token).ShowDialog(this);

    public Task ShowSelectedAutomaticKaraokeAsync(MainWindowViewModel model, CancellationToken token) =>
        new YohaneWindow(model, token, quick: true).ShowDialog(this);
}
