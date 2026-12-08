using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Commands;
using Yoake.Core.Yohane;
using Yoake.UI.Commands;
using Yoake.UI.Help;
using Yoake.UI.ViewModels;

namespace Yoake.UI.Yohane;

internal abstract class YohaneDialog : Window
{
    private readonly CommandRegistry _commands = new();
    private readonly MainWindowViewModel _model;
    private readonly CancellationToken _parent;
    private CancellationTokenSource? _operation;
    private bool _closed;
    private bool _closeWhenFinished;
    private readonly TextBox _errorLog = new()
    {
        Name = "YohaneErrorLog", IsReadOnly = true, AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap, MaxHeight = 130
    };
    protected Expander ErrorDetails { get; }
    protected TextBlock Status { get; } = new() { Name = "YohaneStatus", TextWrapping = TextWrapping.Wrap, MaxHeight = 80 };
    protected ProgressBar Progress { get; } = new() { IsVisible = false, Minimum = 0, Maximum = 1 };
    protected bool Busy => _operation is not null;
    protected bool Finished => _closed || _closeWhenFinished;

    protected YohaneDialog(MainWindowViewModel model, CancellationToken parent)
    {
        _model = model;
        _parent = parent;
        var copy = Action("yohane/error/copy", "Copy Error", async _ =>
        {
            if (Clipboard is not { } clipboard) throw new InvalidOperationException("The clipboard is unavailable.");
            await clipboard.SetTextAsync(_errorLog.Text);
        }, background: false);
        ErrorDetails = Topic(new Expander
        {
            Name = "YohaneErrorDetails", Header = "Technical details", IsVisible = false,
            Content = new StackPanel { Spacing = 5, Children = { _errorLog, copy } }
        }, "yohane/error/details");
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Closing += (_, args) =>
        {
            if (!Busy) return;
            args.Cancel = true;
            _closeWhenFinished = true;
            _operation?.Cancel();
        };
        Closed += (_, _) => _closed = true;
    }

    protected Button Action(string id, string label, Func<CancellationToken, Task> run,
        Func<bool>? available = null, bool background = true)
    {
        _commands.Register(new(new(id, label, label, "Automatic K-Timing"),
            async (_, _) =>
            {
                if (background) await RunOperation(id, run);
                else
                {
                    try { await run(_operation?.Token ?? _parent); }
                    catch (Exception error) { Report(id, error); }
                }
            }, _ => (available?.Invoke() ?? true) && (!background || !Busy)));
        var button = new Button { Content = label, Command = new RegistryCommand(_commands, id, () => new()) };
        ContextHelp.SetTopic(button, id);
        return button;
    }

    protected Button CancelButton() => Action("yohane/cancel", "Cancel operation", _ =>
    {
        _operation?.Cancel();
        return Task.CompletedTask;
    }, () => Busy, background: false);

    protected void Refresh() => _commands.NotifyStateChanged();
    protected virtual void OnOperationStateChanged() { }
    protected void CompleteAndClose()
    {
        if (Busy) _closeWhenFinished = true;
        else Close();
    }

    protected static T Topic<T>(T control, string id) where T : Control
    {
        ContextHelp.SetTopic(control, id);
        return control;
    }

    protected static StackPanel Row(params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    protected static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };

    protected static async Task<bool> ApproveAsync(Window owner, string title, string details, string action)
    {
        var dialog = new Window
        {
            Width = 475, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Title = title
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var confirm = Topic(new Button { Content = action }, action == "Download model" ? "yohane/model/download" : "yohane/runtime/install");
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);
        var actions = Row(cancel, confirm);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 10, Children = { Text(details), actions } };
        return await dialog.ShowDialog<bool>(owner);
    }

    protected async Task RunOperation(string id, Func<CancellationToken, Task> run)
    {
        if (Busy || _closed) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_parent);
        _operation = operation;
        try
        {
            ErrorDetails.IsVisible = ErrorDetails.IsExpanded = false;
            _errorLog.Text = null;
            Progress.IsVisible = true;
            Progress.IsIndeterminate = true;
            OnOperationStateChanged();
            Refresh();
            await run(operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            Status.Text = "Canceled.";
        }
        catch (Exception error)
        {
            Report(id, error);
        }
        finally
        {
            _operation = null;
            Progress.IsVisible = false;
            OnOperationStateChanged();
            Refresh();
            if (_closeWhenFinished) Close();
        }
    }

    private void Report(string id, Exception error)
    {
        _model.Registry.ReportFailure(id, error);
        Status.Text = error.Message;
        if (id == "yohane/error/copy") return;
        _errorLog.Text = error is YohaneRuntimeException runtime ? runtime.TechnicalDetails : error.ToString();
        ErrorDetails.IsVisible = true;
    }
}
