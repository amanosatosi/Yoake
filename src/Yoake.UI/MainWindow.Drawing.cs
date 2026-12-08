using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Yoake.UI.Controls;
using Yoake.UI.Help;
using Yoake.UI.ViewModels;

namespace Yoake.UI;

public partial class MainWindow
{
    private DrawingWorkspace? _drawingWorkspace;
    private MainWindowViewModel? _drawingModel;
    private Canvas? _drawingResizeHost;
    private double _drawingWidth;
    private double _drawingHeight;

    private void AttachDrawingWorkspace(MainWindowViewModel model)
    {
        _drawingModel = model;
        model.DrawingCommand = ExecuteDrawingCommand;
        model.HasDrawingDraft = id => _drawingWorkspace?.HasDraft(id) == true;
        model.DrawingDocumentClosed = id => _drawingWorkspace?.CloseDocument(id);
        model.PropertyChanged += DrawingContextChanged;
        model.Registry.NotifyStateChanged();
        if (model.DrawingWorkspaceVisible) Dispatcher.UIThread.Post(() =>
        {
            if (_drawingModel == model && _drawingWorkspace is null) ShowDrawingWorkspace(focus: false);
        });
    }

    private void DetachDrawingWorkspace()
    {
        if (_drawingModel is not { } model) return;
        model.PropertyChanged -= DrawingContextChanged;
        model.DrawingCommand = null;
        model.HasDrawingDraft = null;
        model.DrawingDocumentClosed = null;
        _drawingWorkspace?.HidePreview();
        if (_drawingResizeHost is not null)
        {
            DrawingOverlayLayer.SizeChanged -= DrawingHostSizeChanged;
            DrawingOverlayLayer.Children.Remove(_drawingResizeHost);
        }
        _drawingWorkspace = null;
        _drawingResizeHost = null;
        _drawingModel = null;
    }

    private void DrawingContextChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_drawingWorkspace is not { IsVisible: true } workspace ||
            args.PropertyName is not (nameof(MainWindowViewModel.ActiveDocumentId) or nameof(MainWindowViewModel.SelectedEvent) or
                nameof(MainWindowViewModel.EventEditorText) or nameof(MainWindowViewModel.EditorDraft))) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_drawingWorkspace == workspace && DrawingOverlayLayer.IsVisible) workspace.Rebind();
        });
    }

    private ValueTask ExecuteDrawingCommand(string command)
    {
        if (command != "workspace")
            return DrawingOverlayLayer.IsVisible && _drawingWorkspace is { } workspace
                ? workspace.Run(command) : ValueTask.CompletedTask;
        if (_drawingModel is null) return ValueTask.CompletedTask;
        if (DrawingOverlayLayer.IsVisible)
        {
            _drawingWorkspace?.HidePreview();
            DrawingOverlayLayer.IsVisible = false;
            SubtitleText.Focus();
        }
        else ShowDrawingWorkspace(focus: true);
        _drawingModel.SaveDrawingWorkspace(DrawingOverlayLayer.IsVisible);
        return ValueTask.CompletedTask;
    }

    private void ShowDrawingWorkspace(bool focus)
    {
        if (_drawingModel is not { } model) return;
        if (_drawingWorkspace is null)
        {
            _drawingWorkspace = new DrawingWorkspace(model);
            _drawingResizeHost = new Canvas { Name = "DrawingOverlayBounds" };
            _drawingResizeHost.Children.Add(_drawingWorkspace);
            ResizeEdge(horizontal: false);
            ResizeEdge(horizontal: true);
            DrawingOverlayLayer.Children.Add(_drawingResizeHost);
            DrawingOverlayLayer.SizeChanged += DrawingHostSizeChanged;
            (_drawingWidth, _drawingHeight) = model.DrawingWorkspaceSize;
        }
        DrawingOverlayLayer.IsVisible = true;
        _drawingWorkspace.Rebind();
        ArrangeDrawingWorkspace();
        if (focus) _ = _drawingWorkspace.Run("node");
    }

    private void DrawingHostSizeChanged(object? sender, SizeChangedEventArgs args) => ArrangeDrawingWorkspace();

    private void ArrangeDrawingWorkspace()
    {
        if (_drawingWorkspace is not { } workspace || _drawingResizeHost is not { } host) return;
        const double inset = 6;
        var width = Math.Max(0, DrawingOverlayLayer.Bounds.Width - inset * 2);
        var height = Math.Max(0, DrawingOverlayLayer.Bounds.Height - inset * 2);
        host.Width = workspace.Width = Math.Clamp(_drawingWidth, 0, width);
        host.Height = workspace.Height = Math.Clamp(_drawingHeight, 0, height);
        Canvas.SetLeft(host, width - host.Width + inset);
        Canvas.SetTop(host, height - host.Height + inset);
        if (host.Children[1] is Control top) top.Width = host.Width;
        if (host.Children[2] is Control left) left.Height = host.Height;
    }

    private void ResizeEdge(bool horizontal)
    {
        var edge = new Border { Background = Brushes.Transparent, Width = horizontal ? 5 : 0, Height = horizontal ? 0 : 5,
            Cursor = new Cursor(horizontal ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth) };
        ContextHelp.SetTopic(edge, "drawing/resize");
        Point start = default;
        double size = 0;
        IPointer? active = null;
        edge.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(edge).Properties.IsLeftButtonPressed || _drawingResizeHost is null) return;
            start = args.GetPosition(DrawingOverlayLayer);
            size = horizontal ? _drawingResizeHost.Width : _drawingResizeHost.Height;
            active = args.Pointer;
            active.Capture(edge);
            args.Handled = true;
        };
        edge.PointerMoved += (_, args) =>
        {
            if (args.Pointer != active) return;
            var delta = args.GetPosition(DrawingOverlayLayer) - start;
            var max = (horizontal ? DrawingOverlayLayer.Bounds.Width : DrawingOverlayLayer.Bounds.Height) - 12;
            var min = Math.Min(horizontal ? 280 : 190, Math.Max(0, max));
            var resized = Math.Clamp(size - (horizontal ? delta.X : delta.Y), min, Math.Max(min, max));
            if (horizontal) _drawingWidth = resized; else _drawingHeight = resized;
            ArrangeDrawingWorkspace();
            args.Handled = true;
        };
        void FinishResize()
        {
            if (active is null) return;
            var pointer = active;
            active = null;
            if (pointer.Captured == edge) pointer.Capture(null);
            _drawingModel?.SaveDrawingWorkspace(true, _drawingWidth, _drawingHeight);
        }
        edge.PointerReleased += (_, args) =>
        {
            if (args.Pointer != active) return;
            FinishResize();
            args.Handled = true;
        };
        edge.PointerCaptureLost += (_, _) => FinishResize();
        _drawingResizeHost!.Children.Add(edge);
    }
}
