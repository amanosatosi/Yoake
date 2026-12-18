using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Yoake.UI.Services;

namespace Yoake.UI.Controls;

public sealed class AutomationProgressWindow : Window, IAutomationProgressSession
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly ProgressBar _bar = new() { Name = "AutomationProgressBar", Minimum = 0, Maximum = 100, IsIndeterminate = false, Height = 20 };
    private readonly TextBlock _heading = new() { Name = "AutomationProgressHeading", FontSize = 16,
        FontWeight = Avalonia.Media.FontWeight.Bold, TextAlignment = Avalonia.Media.TextAlignment.Center,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _task = new() { Name = "AutomationProgressTask", IsVisible = false,
        TextAlignment = Avalonia.Media.TextAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBox _output = new() { Name = "AutomationProgressOutput", IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 240, IsVisible = false };
    private readonly Button _button = new() { Name = "AutomationProgressAction", Content = "Cancel", MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly object _pendingGate = new();
    private double? _percent; private string? _pendingTask, _pendingTitle;
    private bool _posted, _completed; private int _outputLength;
    public CancellationToken CancellationToken => _cancellation.Token;
    public string DialogTitle
    {
        get { lock (_pendingGate) return _pendingTitle ?? Title ?? "Automation"; }
    }
    public AutomationProgressWindow(string title)
    {
        Name = "AutomationProgress"; Title = title; _heading.Text = title;
        Width = 320; MinWidth = 300; SizeToContent = SizeToContent.Height;
        WindowDecorations = Avalonia.Controls.WindowDecorations.BorderOnly; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(8), Spacing = 7 };
        panel.Children.Add(_heading); panel.Children.Add(_bar); panel.Children.Add(_task);
        panel.Children.Add(_button); panel.Children.Add(_output); Content = panel;
        _button.Click += (_, _) => { if (_completed) Close(); else Cancel(); };
        Closing += (_, e) => { if (!_completed) { e.Cancel = true; Cancel(); } };
        Closed += (_, _) => _cancellation.Dispose();
    }
    private void Cancel() { if (!_cancellation.IsCancellationRequested) _cancellation.Cancel(); _task.Text = "Cancelling…"; _task.IsVisible = true; _button.IsEnabled = false; }
    public void Report(double? percent, string? task, string? title)
    {
        lock (_pendingGate)
        {
            if (percent.HasValue) _percent = percent;
            if (task is not null) _pendingTask = task;
            if (title is not null) _pendingTitle = title;
            if (_posted) return; _posted = true;
        }
        Dispatcher.UIThread.Post(() =>
        {
            lock (_pendingGate)
            {
                if (!_completed)
                {
                    if (_percent is { } value) { _bar.IsIndeterminate = false; _bar.Value = Math.Clamp(value, 0, 100); }
                    if (_pendingTask is { } text) { _task.Text = text; _task.IsVisible = text.Length > 0; }
                    if (_pendingTitle is { } heading) { Title = heading; _heading.Text = heading; }
                }
                _posted = false;
            }
        });
    }
    public void Log(string message, int level)
    {
        if (level > 3) return;
        Dispatcher.UIThread.Post(() => Append(message));
    }
    private void Append(string message)
    {
        // Bound displayed output; the centralized log retains the full message.
        const int limit = 128 * 1024;
        if (message.Length == 0 || _outputLength >= limit) return;
        if (!_output.IsVisible) { Width = 600; _output.IsVisible = true; }
        var text = message[..Math.Min(message.Length, limit - _outputLength)];
        _output.Text = (_output.Text ?? "") + text; _outputLength += text.Length;
        _output.CaretIndex = _output.Text.Length;
    }
    public void Complete(Exception? failure)
    {
        Dispatcher.UIThread.VerifyAccess(); _completed = true;
        if (failure is not null && failure is not OperationCanceledException) Append(failure + "\n");
        if (_outputLength == 0) { Close(); return; }
        _bar.IsIndeterminate = false; _bar.Value = 100;
        _task.Text = failure is OperationCanceledException ? "Cancelled — changes discarded" : failure is null ? "Complete" : "Failed — changes discarded";
        _task.IsVisible = true; _button.Content = "Close"; _button.IsEnabled = true;
    }
}
