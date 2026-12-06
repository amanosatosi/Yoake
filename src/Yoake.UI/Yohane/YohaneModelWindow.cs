using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Yoake.Core.Yohane;
using Yoake.UI.ViewModels;

namespace Yoake.UI.Yohane;

internal sealed class YohaneModelWindow : YohaneDialog
{
    private readonly TextBox _directory;
    private readonly StackPanel _manual = new() { Spacing = 6, IsVisible = false };
    private const string DownloadLink = YohaneModel.Repository + "/tree/" + YohaneModel.Revision;

    public YohaneModelWindow(MainWindowViewModel model, YohaneModel files, string? issue, CancellationToken parent) : base(model, parent)
    {
        Name = "YohaneModelSetup";
        Title = "Yohane model setup";
        Width = 630;
        SizeToContent = SizeToContent.Height;
        Topic(this, "yohane/model");
        _directory = Topic(new TextBox { Text = model.YohaneModelDirectory, Name = "YohaneModelDirectory" }, "yohane/model/directory");
        string DirectoryPath() => model.SaveYohaneLocation(_directory.Text ?? throw new ArgumentException("Choose a local model folder."));
        Status.Text = issue ?? "Check whether the selected folder contains the supported model.";

        var browse = Action("yohane/model/browse", "Browse…", async token =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose Yohane model folder", AllowMultiple = false });
            token.ThrowIfCancellationRequested();
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            _directory.Text = model.SaveYohaneLocation(path);
            Status.Text = "Folder changed. Select Check Again to validate its files.";
        });
        var directory = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(browse, 1);
        directory.Children.Add(_directory);
        directory.Children.Add(browse);

        var download = Action("yohane/model/download", "Download now", async token =>
        {
            var path = DirectoryPath();
            if (!await ApproveAsync(this, "Download the Yohane model",
                $"Download the 1.26 GB NextFire karaoke model from Hugging Face to:\n{path}\n\n" +
                $"Weights license: {YohaneModel.License} (noncommercial use). This download contains the model and its tokenizer files.",
                "Download model")) return;
            token.ThrowIfCancellationRequested();
            var progress = new Progress<YohaneDownloadProgress>(value =>
            {
                if (!Busy || Finished) return;
                Progress.IsIndeterminate = value.Validating;
                Progress.Value = value.Received / (double)value.Total;
                Status.Text = value.Validating ? $"Verifying {value.File}…" :
                    $"{value.File}  ·  {Progress.Value:P1}  ·  {value.BytesPerSecond / (1024 * 1024):F1} MiB/s";
            });
            await Task.Run(() => files.DownloadAsync(path, progress, token), token);
            Status.Text = "Model installed and verified. Close this window to continue.";
        });
        var manual = Action("yohane/model/manual", "Manual download", _ =>
        {
            _manual.IsVisible = true;
            return Task.CompletedTask;
        }, () => !Busy, background: false);
        var check = Action("yohane/model/check", "Check Again", async token =>
        {
            var path = DirectoryPath();
            Status.Text = "Checking the local files and checksums…";
            var problem = await Task.Run(() => files.CheckAsync(path, token), token);
            Status.Text = problem ?? "All model files verified. Close this window to continue.";
        });
        _manual.Children.Add(Text(DownloadLink));
        _manual.Children.Add(Text("Download the following files from the official repository. Put them directly in the model directory above."));
        _manual.Children.Add(Text(string.Join("  ·  ", YohaneModel.Files.Select(file => file.Name))));
        _manual.Children.Add(Row(
            Action("yohane/model/copy", "Copy the link", async _ =>
            {
                if (Clipboard is not { } clipboard) throw new InvalidOperationException("The clipboard is unavailable.");
                await clipboard.SetTextAsync(DownloadLink);
                Status.Text = "Model repository link copied.";
            }),
            Action("yohane/model/folder", "Go to the folder", async _ =>
            {
                var path = Directory.CreateDirectory(DirectoryPath());
                if (!await Launcher.LaunchDirectoryInfoAsync(path))
                    throw new IOException("The system file manager could not open " + path.FullName);
            })));
        var close = new Button { Content = "Cancel", IsCancel = true };
        close.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(12), Spacing = 9,
            Children =
            {
                Text("NextFire Japanese karaoke aligner · 1.26 GB · CC BY-NC-SA 4.0"),
                Text("Model directory"), directory, Row(download, manual, check), _manual, Progress, Status, ErrorDetails,
                Row(CancelButton(), close)
            }
        };
    }

    protected override void OnOperationStateChanged() => _directory.IsReadOnly = Busy;
}
