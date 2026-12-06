using Yoake.UI.ViewModels;
using Yoake.UI.Yohane;

namespace Yoake.UI;

public partial class MainWindow
{
    public Task ShowAutomaticKaraokeAsync(MainWindowViewModel model, CancellationToken token) =>
        new YohaneWindow(model, token).ShowDialog(this);
}
