using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using System.Text;
using Yoake.Core.Commands;
using Yoake.Core.Media;
using Yoake.UI.ViewModels;
using Yoake.Native;

namespace Yoake.UI;

public sealed class MotionTrackingWindow : Window
{
    private readonly MainWindowViewModel _model;
    private readonly MotionTrackingSession _session;
    private readonly TrackingPreview _preview;
    private readonly Slider _frames;
    private readonly Slider _patternSlider, _searchSlider, _thresholdSlider;
    private readonly TextBlock _status = new(), _frameRangeBadge = new(), _referenceBadge = new(), _marksBadge = new();
    private readonly TextBlock _frameReadout = new(), _timelineMin = new(), _timelineMax = new(), _channelStatus = new();
    private readonly NumericUpDown _patternWidth, _searchWidth, _threshold, _noiseThreshold;
    private readonly Control _marks;
    private readonly ToggleButton[] _modelButtons;
    private readonly ToggleButton[] _viewableButtons;
    private readonly ToggleButton[] _cleanupButtons;
    private readonly ToggleButton _normalize, _trail;
    private readonly Button _play;
    private readonly TrackingGraph _graph;
    private readonly ToggleButton _subtitle, _clip;
    private readonly CheckBox[] _applyOptions;
    private bool _updating;

    public MotionTrackingWindow(MainWindowViewModel model)
    {
        _model = model;
        _session = model.MotionTracking ?? throw new InvalidOperationException("No tracking session.");
        Name = "MotionTrackingWindow";
        Title = "Motion Track";
        Width = 960;
        Height = 720;
        MinWidth = 760;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var names = new NameScope();
        NameScope.SetNameScope(this, names);

        Border Card(Control child, string bgKey = "PanelBrush", Thickness? padding = null, double radius = 5)
        {
            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(radius),
                Padding = padding ?? new Thickness(10, 8),
                Child = child
            };
            border.Bind(Border.BackgroundProperty, this.GetResourceObservable(bgKey));
            border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("DividerBrush"));
            return border;
        }

        Border Badge(TextBlock text, string bgKey = "PanelBrush")
        {
            text.FontSize = 11;
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("InactiveTabTextBrush"));
            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = text
            };
            border.Bind(Border.BackgroundProperty, this.GetResourceObservable(bgKey));
            border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("DividerBrush"));
            return border;
        }

        Border HorizontalDivider()
        {
            var line = new Border { Height = 1, Margin = new Thickness(0, 2) };
            line.Bind(Border.BackgroundProperty, this.GetResourceObservable("DividerBrush"));
            return line;
        }

        Border VerticalDivider()
        {
            var line = new Border { Width = 1, Height = 18, Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center };
            line.Bind(Border.BackgroundProperty, this.GetResourceObservable("DividerBrush"));
            return line;
        }

        TextBlock SectionTitle(string title)
        {
            var tb = new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeight.SemiBold };
            tb.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("InactiveTabTextBrush"));
            return tb;
        }

        TextBlock MutedText(TextBlock? existing = null, string? text = null)
        {
            var tb = existing ?? new TextBlock();
            if (text is not null) tb.Text = text;
            tb.FontSize = 11;
            tb.VerticalAlignment = VerticalAlignment.Center;
            tb.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("InactiveTabTextBrush"));
            return tb;
        }

        Button Action(string label, string id, bool accent = false, double minWidth = 0)
        {
            var button = new Button
            {
                Name = "MotionTrack_" + id,
                Content = label,
                Command = model.Actions["motion-track/" + id],
                Padding = new Thickness(8, 4),
                MinWidth = minWidth,
                MinHeight = 26
            };
            if (accent) button.Classes.Add("accent");
            ToolTip.SetTip(button, label);
            Avalonia.Automation.AutomationProperties.SetName(button, label);
            names.Register(button.Name!, button);
            return button;
        }

        Grid SegmentedStrip(ToggleButton[] buttons)
        {
            var grid = new Grid { ColumnSpacing = 3 };
            for (var i = 0; i < buttons.Length; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                buttons[i].HorizontalAlignment = HorizontalAlignment.Stretch;
                buttons[i].HorizontalContentAlignment = HorizontalAlignment.Center;
                buttons[i].Padding = new Thickness(4, 3);
                buttons[i].MinHeight = 26;
                buttons[i].FontSize = 11.5;
                Grid.SetColumn(buttons[i], i);
                grid.Children.Add(buttons[i]);
            }
            return grid;
        }

        var root = new Grid { RowDefinitions = new("Auto,*,Auto") };

        // Row 0: Header Command Bar
        var headerGrid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        var titleLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleLeft.Children.Add(new TextBlock { Text = "Motion Track", FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        titleLeft.Children.Add(Badge(_frameRangeBadge));
        titleLeft.Children.Add(Badge(_referenceBadge));
        titleLeft.Children.Add(Badge(_marksBadge));
        headerGrid.Children.Add(titleLeft);

        _subtitle = new ToggleButton { Content = "Subtitle", IsChecked = true, Padding = new Thickness(10, 3), MinHeight = 26 };
        _clip = new ToggleButton { Content = @"\clip", Padding = new Thickness(10, 3), MinHeight = 26 };
        _subtitle.Click += (_, _) => { if (!_updating) model.Actions["motion-track/channel"].Execute(false); Refresh(); };
        _clip.Click += (_, _) => { if (!_updating) model.Actions["motion-track/channel"].Execute(true); Refresh(); };
        var channelStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        channelStrip.Children.Add(_subtitle);
        channelStrip.Children.Add(_clip);
        Grid.SetColumn(channelStrip, 1);
        headerGrid.Children.Add(channelStrip);

        var headerBar = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8),
            Child = headerGrid
        };
        headerBar.Bind(Border.BackgroundProperty, this.GetResourceObservable("CommandBarBrush"));
        headerBar.Bind(Border.BorderBrushProperty, this.GetResourceObservable("DividerBrush"));
        Grid.SetRow(headerBar, 0);
        root.Children.Add(headerBar);

        // Row 1: Studio Split Workspace (Left: Footage + Timeline + Transport + Graph | Right: Inspector)
        var workspace = new Grid
        {
            ColumnDefinitions = new("*,292"),
            ColumnSpacing = 10,
            Margin = new Thickness(12, 10)
        };

        var leftCol = new Grid { RowDefinitions = new("*,Auto,Auto,92"), RowSpacing = 8 };

        // Left Row 0: Clipped Video Preview
        _preview = new TrackingPreview(_session, region => model.Actions["motion-track/pattern"].Execute(region))
        {
            Name = "MotionTrackPreview",
            ClipToBounds = true,
            Focusable = true
        };
        names.Register(_preview.Name!, _preview);
        var previewFrame = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            ClipToBounds = true,
            Child = _preview
        };
        previewFrame.Bind(Border.BorderBrushProperty, this.GetResourceObservable("DividerBrush"));
        Grid.SetRow(previewFrame, 0);
        leftCol.Children.Add(previewFrame);

        // Left Row 1: Frame Timeline directly under footage
        _frames = new Slider
        {
            Name = "MotionTrackTimeline",
            Minimum = _session.FirstFrame,
            Maximum = _session.LastFrame,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center
        };
        names.Register(_frames.Name!, _frames);
        _frames.PropertyChanged += (_, e) =>
        {
            if (!_updating && e.Property == Slider.ValueProperty)
                model.Actions["motion-track/frame"].Execute((int)Math.Round(_frames.Value));
        };
        _marks = new HandoffBar(_session) { IsHitTestVisible = false, ClipToBounds = true };

        var timelineHeader = new Grid { ColumnDefinitions = new("*,Auto") };
        timelineHeader.Children.Add(new TextBlock { Text = "Frame Timeline", FontSize = 11.5, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center });
        _frameReadout.FontSize = 11.5;
        _frameReadout.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_frameReadout, 1);
        timelineHeader.Children.Add(_frameReadout);

        var sliderTrack = new Grid { Height = 26 };
        sliderTrack.Children.Add(_frames);
        sliderTrack.Children.Add(_marks);

        var timelineRow = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8 };
        timelineRow.Children.Add(MutedText(_timelineMin));
        Grid.SetColumn(sliderTrack, 1);
        timelineRow.Children.Add(sliderTrack);
        var maxLabel = MutedText(_timelineMax);
        Grid.SetColumn(maxLabel, 2);
        timelineRow.Children.Add(maxLabel);

        var timelineStack = new StackPanel { Spacing = 4 };
        timelineStack.Children.Add(timelineHeader);
        timelineStack.Children.Add(timelineRow);
        var timelineCard = Card(timelineStack, padding: new Thickness(10, 7));
        Grid.SetRow(timelineCard, 1);
        leftCol.Children.Add(timelineCard);

        // Left Row 2: Tracking & Transport Controls
        var transport = new StackPanel
        {
            Name = "MotionTrackTransport",
            Orientation = Orientation.Horizontal,
            Spacing = 5
        };
        names.Register(transport.Name!, transport);

        transport.Children.Add(Action("Track Motion", "both", accent: true));
        _play = new Button { Name = "MotionTrackPlay", Content = "Play", Padding = new Thickness(9, 4), MinWidth = 60, MinHeight = 26 };
        names.Register(_play.Name!, _play);
        _play.Click += (_, _) => model.Actions[_session.Busy ? "motion-track/stop" : "motion-track/play"].Execute(null);
        transport.Children.Add(_play);
        transport.Children.Add(VerticalDivider());
        foreach (var (label, id) in new[]
        {
            ("Track to Start", "backward"),
            ("Prev", "backward-frame"),
            ("Next", "forward-frame"),
            ("Track to End", "forward")
        })
        {
            transport.Children.Add(Action(label, id));
        }

        var handoffRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        handoffRow.Children.Add(Action("Mark Handoff Frame", "mark"));
        handoffRow.Children.Add(Action("Clear Mark", "clear-mark"));

        var transportStack = new StackPanel { Spacing = 6 };
        transportStack.Children.Add(transport);
        transportStack.Children.Add(handoffRow);
        var transportCard = Card(transportStack, padding: new Thickness(9, 7));
        Grid.SetRow(transportCard, 2);
        leftCol.Children.Add(transportCard);

        // Left Row 3: Multi-lane Clickable Tracking Graph
        _graph = new TrackingGraph(_session, frame => model.Actions["motion-track/frame"].Execute(frame))
        {
            Name = "MotionTrackGraph",
            ClipToBounds = true
        };
        names.Register(_graph.Name!, _graph);
        var graphBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Child = _graph
        };
        graphBorder.Bind(Border.BackgroundProperty, this.GetResourceObservable("SubtitleEditorBackgroundBrush"));
        graphBorder.Bind(Border.BorderBrushProperty, this.GetResourceObservable("DividerBrush"));
        Grid.SetRow(graphBorder, 3);
        leftCol.Children.Add(graphBorder);

        Grid.SetColumn(leftCol, 0);
        workspace.Children.Add(leftCol);

        // Right Column: Studio Inspector
        var inspectorStack = new StackPanel { Spacing = 9 };

        // Output Model segmented strip
        inspectorStack.Children.Add(SectionTitle("OUTPUT MODEL"));
        var modelLabels = new[] { "Position", "+ Rot", "+ Size", "Full" };
        _modelButtons = new ToggleButton[modelLabels.Length];
        for (var i = 0; i < modelLabels.Length; i++)
        {
            var idx = i;
            var btn = new ToggleButton { Content = modelLabels[i], IsChecked = i == 0 };
            btn.Click += (_, _) =>
            {
                if (!_updating) model.Actions["motion-track/model"].Execute((MotionModel)idx);
                Refresh();
            };
            _modelButtons[i] = btn;
        }
        inspectorStack.Children.Add(SegmentedStrip(_modelButtons));
        inspectorStack.Children.Add(HorizontalDivider());

        // Square Size, Search Area, Confidence Floor (Slider + NumericUpDown synced)
        var maxPattern = Math.Min(TrackingRegion.MaxPatternSize, Math.Min(_session.Width, _session.Height));

        void ApplyRegionSizes(int widthValue, int searchValue)
        {
            var w = Math.Clamp(widthValue, TrackingRegion.MinPatternSize, maxPattern);
            var search = Math.Clamp(Math.Max(w, searchValue), w, TrackingRegion.MaxSearchSize);
            var point = _session.CurrentPoint;
            var region = _session.Region with
            {
                X = Math.Clamp(point?.X ?? _session.Region.X, w / 2d, _session.Width - w / 2d),
                Y = Math.Clamp(point?.Y ?? _session.Region.Y, w / 2d, _session.Height - w / 2d),
                Width = w,
                Height = w,
                SearchWidth = search,
                SearchHeight = search,
                Rotation = point?.Rotation ?? _session.Region.Rotation
            };
            if (_session.HasMarker) model.Actions["motion-track/pattern"].Execute(region);
            else _session.SetPendingRegion(region);
        }

        (_patternSlider, _patternWidth) = SliderNumberSection(
            "Square Size", _session.Region.Width, TrackingRegion.MinPatternSize, maxPattern, 2, "0", inspectorStack);
        (_searchSlider, _searchWidth) = SliderNumberSection(
            "Search Area", _session.Region.SearchWidth, TrackingRegion.MinPatternSize, TrackingRegion.MaxSearchSize, 4, "0", inspectorStack);
        (_thresholdSlider, _threshold) = SliderNumberSection(
            "Confidence Floor", 0.75, 0, 1, 0.05, "0.00", inspectorStack);

        _patternWidth.ValueChanged += (_, _) =>
        {
            if (_updating || _session.Busy) return;
            ApplyRegionSizes((int)(_patternWidth.Value ?? 32), (int)(_searchWidth.Value ?? 96));
        };
        _patternSlider.PropertyChanged += (_, e) =>
        {
            if (_updating || _session.Busy || e.Property != Slider.ValueProperty) return;
            ApplyRegionSizes((int)Math.Round(_patternSlider.Value), (int)(_searchWidth.Value ?? 96));
        };
        _searchWidth.ValueChanged += (_, _) =>
        {
            if (_updating || _session.Busy) return;
            ApplyRegionSizes((int)(_patternWidth.Value ?? 32), (int)(_searchWidth.Value ?? 96));
        };
        _searchSlider.PropertyChanged += (_, e) =>
        {
            if (_updating || _session.Busy || e.Property != Slider.ValueProperty) return;
            ApplyRegionSizes((int)(_patternWidth.Value ?? 32), (int)Math.Round(_searchSlider.Value));
        };
        _threshold.ValueChanged += (_, _) =>
        {
            if (!_updating && !_session.Busy && _threshold.Value is { } value)
            {
                _session.Threshold = (double)value;
                _updating = true;
                _thresholdSlider.Value = (double)value;
                _updating = false;
            }
        };
        _thresholdSlider.PropertyChanged += (_, e) =>
        {
            if (!_updating && !_session.Busy && e.Property == Slider.ValueProperty)
            {
                var v = Math.Round(_thresholdSlider.Value, 2);
                _session.Threshold = v;
                _updating = true;
                _threshold.Value = (decimal)v;
                _updating = false;
            }
        };

        inspectorStack.Children.Add(HorizontalDivider());

        // Preview & Matching
        inspectorStack.Children.Add(SectionTitle("PREVIEW & MATCHING"));
        var fastBtn = new ToggleButton { Content = "Fast", IsChecked = true };
        var viewableBtn = new ToggleButton { Content = "Viewable", IsChecked = false };
        fastBtn.Click += (_, _) => { if (!_updating) model.Actions["motion-track/viewable"].Execute(false); Refresh(); };
        viewableBtn.Click += (_, _) => { if (!_updating) model.Actions["motion-track/viewable"].Execute(true); Refresh(); };
        _viewableButtons = [fastBtn, viewableBtn];
        inspectorStack.Children.Add(SegmentedStrip(_viewableButtons));

        _normalize = new ToggleButton { Content = "Normalize", IsChecked = true, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(6, 4), MinHeight = 26 };
        _trail = new ToggleButton { Content = "Show Trail", IsChecked = true, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(6, 4), MinHeight = 26 };
        _normalize.IsCheckedChanged += (_, _) => { if (!_updating && !_session.Busy) _session.Normalize = _normalize.IsChecked == true; };
        _trail.IsCheckedChanged += (_, _) => { _preview.ShowTrail = _trail.IsChecked == true; _preview.InvalidateVisual(); };
        var togglePair = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 5 };
        togglePair.Children.Add(_normalize);
        Grid.SetColumn(_trail, 1);
        togglePair.Children.Add(_trail);
        inspectorStack.Children.Add(togglePair);

        inspectorStack.Children.Add(HorizontalDivider());

        // Noise Cleanup
        inspectorStack.Children.Add(SectionTitle("NOISE CLEANUP"));
        var cleanupLabels = new[] { "None", "Jitter", "Spikes", "Linear" };
        _cleanupButtons = new ToggleButton[cleanupLabels.Length];
        for (var i = 0; i < cleanupLabels.Length; i++)
        {
            var idx = i;
            var btn = new ToggleButton { Content = cleanupLabels[i], IsChecked = i == 0 };
            btn.Click += (_, _) =>
            {
                if (!_updating) _session.Cleanup = (MotionCleanup)idx;
                Refresh();
            };
            _cleanupButtons[i] = btn;
        }
        inspectorStack.Children.Add(SegmentedStrip(_cleanupButtons));

        _noiseThreshold = new NumericUpDown
        {
            Value = 0.5m,
            Minimum = 0,
            Maximum = 25,
            Increment = 0.25m,
            FormatString = "0.00",
            Width = 96,
            Padding = new Thickness(4, 2)
        };
        _noiseThreshold.ValueChanged += (_, _) =>
        {
            if (!_updating && _noiseThreshold.Value is { } value) _session.NoiseThreshold = (double)value;
        };
        var noiseRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        noiseRow.Children.Add(MutedText(text: "Noise threshold (px)"));
        Grid.SetColumn(_noiseThreshold, 1);
        noiseRow.Children.Add(_noiseThreshold);
        inspectorStack.Children.Add(Card(noiseRow, bgKey: "SubtitleEditorBackgroundBrush", padding: new Thickness(8, 5), radius: 4));

        var inspectorCard = Card(new ScrollViewer { Content = inspectorStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, padding: new Thickness(10));
        Grid.SetColumn(inspectorCard, 1);
        workspace.Children.Add(inspectorCard);

        Grid.SetRow(workspace, 1);
        root.Children.Add(workspace);

        // Row 2: Footer Status & Action Bar
        var footerStack = new StackPanel { Spacing = 6 };
        var statusGrid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        MutedText(_channelStatus);
        MutedText(_status);
        _status.TextWrapping = TextWrapping.Wrap;
        statusGrid.Children.Add(_channelStatus);
        Grid.SetColumn(_status, 1);
        statusGrid.Children.Add(_status);
        footerStack.Children.Add(statusGrid);

        _applyOptions =
        [
            new CheckBox { Content = "X", IsChecked = true },
            new CheckBox { Content = "Y", IsChecked = true },
            new CheckBox { Content = "Size", IsChecked = true },
            new CheckBox { Content = "Rotation", IsChecked = true },
            new CheckBox { Content = "Optimize position", IsChecked = false }
        ];

        var copy = new Button { Content = "Copy Data", MinHeight = 26, Padding = new Thickness(8, 4) };
        copy.Click += async (_, _) =>
        {
            try
            {
                var clipboard = Clipboard ?? throw new InvalidOperationException("Clipboard is unavailable.");
                var data = new DataTransfer();
                data.Add(DataTransferItem.CreateText(_session.ExportData()));
                await clipboard.SetDataAsync(data);
                await clipboard.FlushAsync();
            }
            catch (Exception e) { _status.Text = e.Message; }
        };

        var save = new Button { Content = "Save Data", MinHeight = 26, Padding = new Thickness(8, 4) };
        save.Click += async (_, _) =>
        {
            try
            {
                var text = _session.ExportData();
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save Motion Data",
                    SuggestedFileName = "motion.txt",
                    DefaultExtension = "txt"
                });
                if (file is not null)
                {
                    await using var stream = await file.OpenWriteAsync();
                    if (stream.CanSeek) stream.SetLength(0);
                    await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                    await writer.WriteAsync(text);
                }
            }
            catch (Exception e) { _status.Text = e.Message; }
        };

        var advanced = new Button { Content = "Advanced…", MinHeight = 26, Padding = new Thickness(8, 4) };
        advanced.Click += async (_, _) =>
        {
            var panel = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
            var choices = _applyOptions.Select(o => new CheckBox { Content = o.Content, IsChecked = o.IsChecked }).ToArray();
            foreach (var option in choices) panel.Children.Add(option);
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
            var popup = new Window
            {
                Title = "Advanced Apply",
                Width = 300,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = panel
            };
            var confirm = new Button { Content = "Apply", IsDefault = true, MinWidth = 72 };
            confirm.Classes.Add("accent");
            confirm.Click += (_, _) => popup.Close(true);
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 72 };
            cancel.Click += (_, _) => popup.Close(false);
            btnRow.Children.Add(confirm);
            btnRow.Children.Add(cancel);
            panel.Children.Add(btnRow);
            if (await popup.ShowDialog<bool>(this))
            {
                for (int i = 0; i < choices.Length; i++) _applyOptions[i].IsChecked = choices[i].IsChecked;
                model.Actions["motion-track/options"].Execute(new MotionApplyOptions(
                    choices[0].IsChecked == true,
                    choices[1].IsChecked == true,
                    choices[2].IsChecked == true,
                    choices[3].IsChecked == true,
                    choices[4].IsChecked == true));
                model.Actions["motion-track/apply"].Execute(null);
            }
        };

        var leftActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        leftActions.Children.Add(copy);
        leftActions.Children.Add(save);
        leftActions.Children.Add(Action("Clear", "clear"));
        leftActions.Children.Add(Action("New Session", "new-session"));
        leftActions.Children.Add(Action("Revert", "revert"));
        leftActions.Children.Add(advanced);

        var apply = Action("Apply", "apply", accent: true, minWidth: 74);
        apply.IsDefault = true;
        var minimize = new Button { Content = "Minimize", MinHeight = 26, Padding = new Thickness(8, 4) };
        minimize.Click += (_, _) => { _session.Stop(); WindowState = WindowState.Minimized; };
        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 68, MinHeight = 26, Padding = new Thickness(8, 4) };
        close.Click += (_, _) => Close();

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        rightActions.Children.Add(apply);
        rightActions.Children.Add(minimize);
        rightActions.Children.Add(close);

        var actionsRow = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8 };
        actionsRow.Children.Add(leftActions);
        Grid.SetColumn(rightActions, 2);
        actionsRow.Children.Add(rightActions);
        footerStack.Children.Add(actionsRow);

        var footerBar = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 8),
            Child = footerStack
        };
        footerBar.Bind(Border.BackgroundProperty, this.GetResourceObservable("CommandBarBrush"));
        footerBar.Bind(Border.BorderBrushProperty, this.GetResourceObservable("DividerBrush"));
        Grid.SetRow(footerBar, 2);
        root.Children.Add(footerBar);

        Content = root;

        _session.PropertyChanged += (_, _) =>
        {
            advanced.IsEnabled = _session.CanApply;
            copy.IsEnabled = save.IsEnabled = !_session.Busy && _session.Points.Count > 0;
        };
        advanced.IsEnabled = _session.CanApply;
        copy.IsEnabled = save.IsEnabled = false;

        names.Complete();
        _session.PropertyChanged += SessionChanged;
        model.MotionApplied += Applied;
        model.Registry.CommandFailed += CommandFailed;
        Closed += (_, _) =>
        {
            _session.Stop();
            _session.PropertyChanged -= SessionChanged;
            model.MotionApplied -= Applied;
            model.Registry.CommandFailed -= CommandFailed;
        };
        Refresh();
    }

    private static (Slider Slider, NumericUpDown Number) SliderNumberSection(
        string title, double value, double minimum, double maximum, double step, string format, Panel parent)
    {
        var section = new StackPanel { Spacing = 3 };
        var header = new Grid { ColumnDefinitions = new("*,Auto") };
        header.Children.Add(new TextBlock { Text = title, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        var number = new NumericUpDown
        {
            Value = (decimal)value,
            Minimum = (decimal)minimum,
            Maximum = (decimal)maximum,
            Increment = (decimal)step,
            FormatString = format,
            Width = 86,
            Padding = new Thickness(4, 1)
        };
        Grid.SetColumn(number, 1);
        header.Children.Add(number);
        section.Children.Add(header);

        var slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = value,
            TickFrequency = step,
            IsSnapToTickEnabled = true
        };
        section.Children.Add(slider);
        parent.Children.Add(section);
        return (slider, number);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Source is TextBox or NumericUpDown) { base.OnKeyDown(e); return; }
        if (e.KeyModifiers == Avalonia.Input.KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.Left:
                    if (!_session.Busy && _session.CurrentFrame > _session.FirstFrame)
                        _model.Actions["motion-track/frame"].Execute(_session.CurrentFrame - 1);
                    e.Handled = true; return;
                case Key.Right:
                    if (!_session.Busy && _session.CurrentFrame < _session.LastFrame)
                        _model.Actions["motion-track/frame"].Execute(_session.CurrentFrame + 1);
                    e.Handled = true; return;
                case Key.Space:
                    _model.Actions[_session.Busy ? "motion-track/stop" : "motion-track/play"].Execute(null);
                    e.Handled = true; return;
                case Key.Delete or Key.Back:
                    if (!_session.Busy && _session.HasMarker)
                        _model.Actions["motion-track/delete-marker"].Execute(null);
                    e.Handled = true; return;
                case Key.OemPlus or Key.Add:
                    _preview.ZoomAtCenter(1.15); e.Handled = true; return;
                case Key.OemMinus or Key.Subtract:
                    _preview.ZoomAtCenter(1.0 / 1.15); e.Handled = true; return;
                case Key.D1 or Key.NumPad1:
                    _preview.SetNativeZoom(); e.Handled = true; return;
            }
        }
        base.OnKeyDown(e);
    }

    private void SessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Refresh();

    private void CommandFailed(object? sender, CommandFailureEventArgs e)
    {
        if (e.CommandId.StartsWith("motion-track/", StringComparison.Ordinal)) _status.Text = e.Exception.Message;
    }

    private void Applied(object? sender, EventArgs args) => Close();

    private void Refresh()
    {
        _updating = true;
        try
        {
            _frames.Minimum = _session.FirstFrame;
            _frames.Maximum = _session.LastFrame;
            _frames.Value = _session.CurrentFrame;
            _frames.IsEnabled = !_session.Busy;

            _frameRangeBadge.Text = $"Frames {_session.FirstFrame}–{_session.LastFrame}";
            _referenceBadge.Text = $"Ref: {_session.MainVideoReference}";
            _marksBadge.Text = $"Marks: {(_session.HandoffMarks.Count == 0 ? "none" : string.Join(", ", _session.HandoffMarks))}";
            _frameReadout.Text = $"Frame {_session.CurrentFrame} / {_session.LastFrame}";
            _timelineMin.Text = _session.FirstFrame.ToString();
            _timelineMax.Text = _session.LastFrame.ToString();

            _channelStatus.Text = _session.ChannelStatus;
            _status.Text = _session.Status;

            _patternWidth.Value = _session.Region.Width;
            _patternSlider.Value = Math.Clamp(_session.Region.Width, _patternSlider.Minimum, _patternSlider.Maximum);
            _searchWidth.Value = _session.Region.SearchWidth;
            _searchSlider.Value = Math.Clamp(_session.Region.SearchWidth, _searchSlider.Minimum, _searchSlider.Maximum);
            _threshold.Value = (decimal)_session.Threshold;
            _thresholdSlider.Value = Math.Clamp(_session.Threshold, _thresholdSlider.Minimum, _thresholdSlider.Maximum);

            _subtitle.IsChecked = !_session.TrackClip;
            _clip.IsChecked = _session.TrackClip;

            var modelIndex = (int)_session.Model;
            for (var i = 0; i < _modelButtons.Length; i++)
            {
                _modelButtons[i].IsChecked = i == modelIndex;
                _modelButtons[i].IsEnabled = !_session.Busy;
            }
            var viewableIndex = _session.Viewable ? 1 : 0;
            for (var i = 0; i < _viewableButtons.Length; i++)
            {
                _viewableButtons[i].IsChecked = i == viewableIndex;
                _viewableButtons[i].IsEnabled = !_session.Busy;
            }
            var cleanupIndex = (int)_session.Cleanup;
            for (var i = 0; i < _cleanupButtons.Length; i++)
            {
                _cleanupButtons[i].IsChecked = i == cleanupIndex;
                _cleanupButtons[i].IsEnabled = !_session.Busy;
            }

            _play.Content = _session.Busy ? "Stop" : "Play";
            var tip = _session.Busy ? "Stop current operation" : "Play selected frame range";
            ToolTip.SetTip(_play, tip);
            Avalonia.Automation.AutomationProperties.SetName(_play, tip);

            foreach (var control in new Control[]
            {
                _patternWidth, _patternSlider, _searchWidth, _searchSlider,
                _threshold, _thresholdSlider, _subtitle, _clip, _normalize, _noiseThreshold
            })
            {
                control.IsEnabled = !_session.Busy;
            }
            foreach (var option in _applyOptions) option.IsEnabled = !_session.Busy;
            _clip.IsEnabled = !_session.Busy && _session.ClipAvailable;

            _preview.InvalidateVisual();
            _graph.InvalidateVisual();
            _marks.InvalidateVisual();
        }
        finally { _updating = false; }
    }

    private sealed class HandoffBar(MotionTrackingSession session) : Control
    {
        public override void Render(DrawingContext context)
        {
            var accent = this.TryFindResource("VisualToolPrimaryBrush", ActualThemeVariant, out var r) && r is IBrush b ? b : Brushes.Orange;
            foreach (var mark in session.HandoffMarks)
            {
                var x = 12 + (Bounds.Width - 24) * (mark - session.FirstFrame) / Math.Max(1, session.LastFrame - session.FirstFrame);
                context.DrawLine(new Pen(accent, 2), new Point(x, 2), new Point(x, 10));
            }
        }
    }

    private sealed class TrackingGraph(MotionTrackingSession session, Action<int> seekFrame) : Control
    {
        private bool _scrubbing;
        private int FrameAtX(double x)
        {
            var span = Math.Max(1, Bounds.Width - 52);
            var t = Math.Clamp((x - 48) / span, 0, 1);
            return Math.Clamp(session.FirstFrame + (int)Math.Round(t * (session.LastFrame - session.FirstFrame)), session.FirstFrame, session.LastFrame);
        }
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (session.Busy || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _scrubbing = true; e.Pointer.Capture(this);
            seekFrame(FrameAtX(e.GetPosition(this).X));
            e.Handled = true;
        }
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!_scrubbing || session.Busy) return;
            seekFrame(FrameAtX(e.GetPosition(this).X));
            e.Handled = true;
        }
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!_scrubbing) return;
            _scrubbing = false; e.Pointer.Capture(null); e.Handled = true;
        }
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _scrubbing = false; }

        public override void Render(DrawingContext context)
        {
            var points = session.Points; var w = Bounds.Width; var h = Bounds.Height; if (w < 60 || h < 20) return;
            var bg = this.TryFindResource("SubtitleEditorBackgroundBrush", ActualThemeVariant, out var b) && b is IBrush brush ? brush : Brushes.Black;
            var fg = this.TryFindResource("IconForegroundBrush", ActualThemeVariant, out var f) && f is IBrush foreground ? foreground : Brushes.White;
            var muted = this.TryFindResource("InactiveTabTextBrush", ActualThemeVariant, out var m) && m is IBrush mutedBrush ? mutedBrush : fg;
            var divider = this.TryFindResource("DividerBrush", ActualThemeVariant, out var dv) && dv is IBrush divBrush ? divBrush : Brushes.Gray;
            var orange = this.TryFindResource("VisualToolPrimaryBrush", ActualThemeVariant, out var o) && o is IBrush primary ? primary : Brushes.Orange;
            var blue = this.TryFindResource("VisualToolDetailBrush", ActualThemeVariant, out var d) && d is IBrush detail ? detail : Brushes.DeepSkyBlue;
            var green = this.TryFindResource("IconTimingStartBrush", ActualThemeVariant, out var g) && g is IBrush ok ? ok : blue;

            context.DrawRectangle(bg, null, new Rect(Bounds.Size));
            if (points.Count == 0)
            {
                var hint = new FormattedText("Place and track a marker to plot data", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, muted);
                context.DrawText(hint, new Point(48, (h - hint.Height) / 2));
            }
            var rows = new (string Name, Func<TrackingPoint, double> Read, IBrush Color)[]
            {
                ("X", p => p.X, orange),
                ("Y", p => p.Y, blue),
                ("Scale", p => p.Scale, orange),
                ("Rot", p => p.Rotation, blue),
                ("Conf", p => p.Confidence, green)
            };
            var lane = h / rows.Length;
            double X(int frame) => 48 + (w - 52) * (frame - session.FirstFrame) / Math.Max(1, session.LastFrame - session.FirstFrame);
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i]; var y = i * lane;
                var label = new FormattedText(row.Name, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 10, muted);
                context.DrawText(label, new Point(6, y + 2));
                context.DrawLine(new Pen(divider, 0.5), new Point(45, y + lane), new Point(w, y + lane));
                if (points.Count < 2) continue;
                var min = points.Min(row.Read); var max = points.Max(row.Read);
                double Y(TrackingPoint p) => y + lane - 3 - (lane - 6) * (max - min < 1e-9 ? .5 : (row.Read(p) - min) / (max - min));
                for (int j = 1; j < points.Count; j++)
                    if (points[j].Frame == points[j - 1].Frame + 1)
                        context.DrawLine(new Pen(row.Color, 1.3), new Point(X(points[j - 1].Frame), Y(points[j - 1])), new Point(X(points[j].Frame), Y(points[j])));
            }
            foreach (var mark in session.HandoffMarks)
            {
                var mx = X(mark);
                context.DrawLine(new Pen(orange, 1.2, DashStyle.Dash), new Point(mx, 0), new Point(mx, h));
            }
            var current = X(session.CurrentFrame);
            context.DrawLine(new Pen(fg, 1.1), new Point(current, 0), new Point(current, h));
        }
    }

    // Matches Aegisub Toshi-ban's MotionTrackPreviewPanel: strictly clipped to the
    // preview viewport, click-to-place + drag-to-move, right-edge accent handle for
    // size/rotation, wheel zoom around cursor, middle-drag pan, double-click fit.
    private sealed class TrackingPreview(MotionTrackingSession session, Action<TrackingRegion> commit) : Control
    {
        private static readonly IBrush FallbackCanvasBackground = new SolidColorBrush(Color.FromRgb(21, 23, 27));
        private enum DragMode { None, Move, Handle, Pan }
        public bool ShowTrail { get; set; } = true;
        private DragMode _mode = DragMode.None;
        private Point _lastScreenPos;
        private Point _lastImagePos;
        private TrackingRegion? _drag;
        private bool _fitMode = true;
        private double _scale = 1.0;
        private Vector _offset;

        private void EnsureFitTransform()
        {
            if (!_fitMode || Bounds.Width <= 0 || Bounds.Height <= 0 || session.Width <= 0 || session.Height <= 0) return;
            var fitHeight = Math.Min(Bounds.Height, Bounds.Width / Math.Max(0.01, session.AspectRatio));
            var fitWidth = fitHeight * session.AspectRatio;
            _scale = fitWidth / session.Width;
            _offset = new Vector((Bounds.Width - fitWidth) / 2.0, (Bounds.Height - fitHeight) / 2.0);
        }

        private Rect ImageRect
        {
            get
            {
                EnsureFitTransform();
                var w = session.Width * _scale;
                var h = session.Height * _scale * (session.Width / Math.Max(1d, session.Height) / Math.Max(0.01, session.AspectRatio));
                return new(_offset.X, _offset.Y, w, h);
            }
        }

        public void ZoomAt(Point screenPos, double factor)
        {
            if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
            EnsureFitTransform();
            var before = ScreenToImage(screenPos);
            var nextScale = Math.Clamp(_scale * factor, 0.05, 16.0);
            _scale = nextScale;
            var yScale = _scale * (session.Width / Math.Max(1d, session.Height) / Math.Max(0.01, session.AspectRatio));
            _offset = new Vector(screenPos.X - before.X * _scale, screenPos.Y - before.Y * yScale);
            _fitMode = false;
            InvalidateVisual();
        }

        public void ZoomAtCenter(double factor) => ZoomAt(new Point(Bounds.Width / 2.0, Bounds.Height / 2.0), factor);

        public void SetNativeZoom()
        {
            if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
            _scale = 1.0;
            var h = session.Height * (session.Width / Math.Max(1d, session.Height) / Math.Max(0.01, session.AspectRatio));
            _offset = new Vector((Bounds.Width - session.Width) / 2.0, (Bounds.Height - h) / 2.0);
            _fitMode = false;
            InvalidateVisual();
        }

        public void ResetView()
        {
            _fitMode = true;
            InvalidateVisual();
        }

        private Point ScreenToImage(Point point)
        {
            var rect = ImageRect;
            return new((point.X - rect.X) * session.Width / Math.Max(1, rect.Width),
                (point.Y - rect.Y) * session.Height / Math.Max(1, rect.Height));
        }

        private Point ImageToScreen(double x, double y, Rect rect)
            => new(rect.X + x * rect.Width / Math.Max(1, session.Width), rect.Y + y * rect.Height / Math.Max(1, session.Height));

        private static Point RotateOffset(double dx, double dy, double degrees)
        {
            var rad = degrees * Math.PI / 180.0;
            var c = Math.Cos(rad); var s = Math.Sin(rad);
            return new(dx * c - dy * s, dx * s + dy * c);
        }

        private Point HandleScreenPoint(TrackingRegion region, double scale, Rect rect)
        {
            var half = region.Width * scale / 2d;
            var offset = RotateOffset(half, 0, region.Rotation);
            return ImageToScreen(region.X + offset.X, region.Y + offset.Y, rect);
        }

        private TrackingRegion ActiveRegion(out double scale)
        {
            var current = session.CurrentPoint;
            if (_drag is { } dragged) { scale = 1.0; return dragged; }
            scale = current?.Scale ?? 1.0;
            return session.Region with
            {
                X = current?.X ?? session.Region.X,
                Y = current?.Y ?? session.Region.Y,
                Rotation = current?.Rotation ?? session.Region.Rotation
            };
        }

        private IBrush StateBrush(TrackingPoint? current, IBrush detail, IBrush primary, IBrush warning) => current?.State switch
        {
            MotionTrackState.Lost or MotionTrackState.Untracked => warning,
            MotionTrackState.WeakTracked => primary,
            MotionTrackState.Predicted => Brushes.MediumPurple,
            _ => detail
        };

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var viewport = new Rect(Bounds.Size);
            if (viewport.Width <= 0 || viewport.Height <= 0) return;

            var bg = this.TryFindResource("SubtitleEditorBackgroundBrush", ActualThemeVariant, out var bgObj) && bgObj is IBrush bgBrush ? bgBrush : FallbackCanvasBackground;
            var primary = this.TryFindResource("VisualToolPrimaryBrush", ActualThemeVariant, out var pObj) && pObj is IBrush pBrush ? pBrush : Brushes.Orange;
            var detail = this.TryFindResource("VisualToolDetailBrush", ActualThemeVariant, out var dObj) && dObj is IBrush dBrush ? dBrush : Brushes.DeepSkyBlue;
            var warning = this.TryFindResource("VisualToolWarningBrush", ActualThemeVariant, out var wObj) && wObj is IBrush wBrush ? wBrush : Brushes.Red;
            var fg = this.TryFindResource("IconForegroundBrush", ActualThemeVariant, out var fObj) && fObj is IBrush fBrush ? fBrush : Brushes.White;

            using (context.PushClip(viewport))
            {
                context.FillRectangle(bg, viewport);
                var rect = ImageRect;
                if (session.Preview is { } image) context.DrawImage(image, new Rect(image.Size), rect);
                if (!session.HasMarker && _drag is null) return;

                var current = session.CurrentPoint;
                var region = ActiveRegion(out var scale);

                Point? last = null;
                foreach (var p in ShowTrail ? session.MarkerPoints : Array.Empty<TrackingPoint>())
                {
                    var next = ImageToScreen(p.X, p.Y, rect);
                    if (last is { } a) context.DrawLine(new Pen(primary, 1.4), a, next);
                    last = next;
                }

                var center = ImageToScreen(region.X, region.Y, rect);
                var search = new Rect(
                    ImageToScreen(region.X - region.SearchWidth / 2d, region.Y - region.SearchHeight / 2d, rect),
                    ImageToScreen(region.X + region.SearchWidth / 2d, region.Y + region.SearchHeight / 2d, rect));
                context.DrawRectangle(null, new Pen(primary, 1.5, DashStyle.Dash), search);

                // Rotated pattern square + right-edge accent handle matching Aegisub Toshi-ban.
                var halfW = region.Width * scale / 2d;
                var halfH = region.Height * scale / 2d;
                var c0 = RotateOffset(-halfW, -halfH, region.Rotation);
                var c1 = RotateOffset(halfW, -halfH, region.Rotation);
                var c2 = RotateOffset(halfW, halfH, region.Rotation);
                var c3 = RotateOffset(-halfW, halfH, region.Rotation);
                var p0 = ImageToScreen(region.X + c0.X, region.Y + c0.Y, rect);
                var p1 = ImageToScreen(region.X + c1.X, region.Y + c1.Y, rect);
                var p2 = ImageToScreen(region.X + c2.X, region.Y + c2.Y, rect);
                var p3 = ImageToScreen(region.X + c3.X, region.Y + c3.Y, rect);
                var markerBrush = StateBrush(current, detail, primary, warning);
                var pen = new Pen(markerBrush, 2);
                context.DrawLine(pen, p0, p1);
                context.DrawLine(pen, p1, p2);
                context.DrawLine(pen, p2, p3);
                context.DrawLine(pen, p3, p0);

                var handle = HandleScreenPoint(region, scale, rect);
                context.DrawLine(new Pen(primary, 1.8), center, handle);
                context.DrawEllipse(markerBrush, new Pen(fg, 1), center, 4, 4);
                context.DrawEllipse(primary, new Pen(bg, 1.4), handle, 6, 6);
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.Delta.Y == 0) return;
            ZoomAt(e.GetPosition(this), e.Delta.Y > 0 ? 1.15 : 1.0 / 1.15);
            e.Handled = true;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var pos = e.GetPosition(this);
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsMiddleButtonPressed)
            {
                EnsureFitTransform();
                _fitMode = false;
                _mode = DragMode.Pan;
                _lastScreenPos = pos;
                e.Pointer.Capture(this); e.Handled = true; return;
            }
            if (e.ClickCount == 2 && props.IsLeftButtonPressed)
            {
                ResetView(); e.Handled = true; return;
            }
            var visibleImage = ImageRect.Intersect(new Rect(Bounds.Size));
            if (session.Busy || !props.IsLeftButtonPressed || !visibleImage.Contains(pos)) return;

            var imgPos = ScreenToImage(pos);
            _lastScreenPos = pos;
            _lastImagePos = imgPos;

            if (session.HasMarker)
            {
                var rect = ImageRect;
                var active = ActiveRegion(out var scale);
                var handle = HandleScreenPoint(active, scale, rect);
                var maxPattern = Math.Min(TrackingRegion.MaxPatternSize, Math.Min(session.Width, session.Height));
                if (double.Hypot(pos.X - handle.X, pos.Y - handle.Y) <= 10)
                {
                    _mode = DragMode.Handle;
                    var sz = Math.Clamp((int)Math.Round(active.Width * scale), TrackingRegion.MinPatternSize, maxPattern);
                    _drag = active with { Width = sz, Height = sz };
                    e.Pointer.Capture(this); e.Handled = true; return;
                }
                var local = RotateOffset(imgPos.X - active.X, imgPos.Y - active.Y, -active.Rotation);
                var halfW = active.Width * scale / 2d;
                var halfH = active.Height * scale / 2d;
                if (Math.Abs(local.X) <= halfW && Math.Abs(local.Y) <= halfH)
                {
                    _mode = DragMode.Move;
                    _drag = active;
                    e.Pointer.Capture(this); e.Handled = true; return;
                }
            }

            // Click outside marker (or no marker yet): place square of current size at click and drag to move.
            var w = Math.Clamp(session.Region.Width, TrackingRegion.MinPatternSize, Math.Min(TrackingRegion.MaxPatternSize, Math.Min(session.Width, session.Height)));
            var placed = session.Region with
            {
                X = Math.Clamp(imgPos.X, w / 2d, session.Width - w / 2d),
                Y = Math.Clamp(imgPos.Y, w / 2d, session.Height - w / 2d),
                Width = w, Height = w,
                SearchWidth = Math.Max(w, session.Region.SearchWidth),
                SearchHeight = Math.Max(w, session.Region.SearchHeight),
                Rotation = 0
            };
            _drag = placed;
            _mode = DragMode.Move;
            e.Pointer.Capture(this); InvalidateVisual(); e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_mode == DragMode.None) return;
            var pos = e.GetPosition(this);
            if (_mode == DragMode.Pan)
            {
                _offset += pos - _lastScreenPos;
                _lastScreenPos = pos;
                InvalidateVisual(); return;
            }
            if (_drag is not { } current) return;
            var imgPos = ScreenToImage(pos);
            var maxPattern = Math.Min(TrackingRegion.MaxPatternSize, Math.Min(session.Width, session.Height));
            if (_mode == DragMode.Move)
            {
                var dx = imgPos.X - _lastImagePos.X;
                var dy = imgPos.Y - _lastImagePos.Y;
                _lastImagePos = imgPos;
                _drag = current with
                {
                    X = Math.Clamp(current.X + dx, current.Width / 2d, session.Width - current.Width / 2d),
                    Y = Math.Clamp(current.Y + dy, current.Height / 2d, session.Height - current.Height / 2d)
                };
                InvalidateVisual(); return;
            }
            if (_mode == DragMode.Handle)
            {
                var dx = imgPos.X - current.X;
                var dy = imgPos.Y - current.Y;
                var radius = double.Hypot(dx, dy);
                var newSize = Math.Clamp((int)Math.Round(radius * 2.0), TrackingRegion.MinPatternSize, maxPattern);
                var angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                _drag = current with
                {
                    X = Math.Clamp(current.X, newSize / 2d, session.Width - newSize / 2d),
                    Y = Math.Clamp(current.Y, newSize / 2d, session.Height - newSize / 2d),
                    Width = newSize, Height = newSize,
                    SearchWidth = Math.Max(newSize, current.SearchWidth),
                    SearchHeight = Math.Max(newSize, current.SearchHeight),
                    Rotation = angle
                };
                InvalidateVisual();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_mode == DragMode.None) return;
            var mode = _mode;
            var region = _drag;
            _mode = DragMode.None;
            _drag = null;
            e.Pointer.Capture(null);
            if (mode == DragMode.Pan) { e.Handled = true; return; }
            if (region is { } committed)
            {
                commit(committed);
                InvalidateVisual();
            }
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _mode = DragMode.None; _drag = null; InvalidateVisual(); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _mode != DragMode.None) { _mode = DragMode.None; _drag = null; InvalidateVisual(); e.Handled = true; return; }
            base.OnKeyDown(e);
        }
    }
}
