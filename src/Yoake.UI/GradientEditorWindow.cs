using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Subtitles;
using Yoake.UI.Controls;
using Yoake.UI.Services;

namespace Yoake.UI;

internal sealed class GradientEditorWindow : AssColorDialog
{
    private sealed record SurfaceChoice(AssGradientSurface Surface, int Index, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record Paint(AssGradientFormat? Format, string Value);

    private readonly GradientEditorRequest _request;
    private readonly Dictionary<AssGradientTarget, Paint> _paints = [];
    private readonly Dictionary<string, string> _widths = new(StringComparer.Ordinal);
    private readonly ListBox _surfaces = new() { Name = "GradientTarget", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _formats = new() { Name = "GradientFormat", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _alpha = new() { Name = "GradientAlpha", Content = "Alpha" };
    private readonly TextBox _arguments = new() { Name = "GradientArguments", Watermark = "Gradient arguments" };
    private readonly TextBox _globalWidth = new() { Name = "GradientGlobalSlide", Watermark = "Inherit" };
    private readonly TextBox _targetWidth = new() { Name = "GradientTargetSlide", Watermark = "Inherit" };
    private readonly Button _paint = new() { Content = "Choose color…" };
    private readonly ContentControl _inline = new();
    private readonly ComboBox _mode = new(){Name="ColorCenterMode",ItemsSource=new[]{"Add ASS color code","Solid color","Gradient"}};
    private bool RawMode=>_mode.SelectedIndex==0;
    private bool SolidMode=>_mode.SelectedIndex==1;
    private bool _writingInline;
    private readonly StackPanel _slideControls=new(){Spacing=4};
    private readonly StackPanel _formatControls=new(){Spacing=4};
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StylePreviewControl _preview = new() { Name = "GradientPreview", LiveUpdates = true };
    private AssTextEdit _base;
    private string? _previewText;
    private (int Start, int End)? _rawValueRange;
    private bool _rawChanged;
    private bool _loading;

    private AssGradientTarget Target
    {
        get
        {
            var surface = (SurfaceChoice)_surfaces.SelectedItem!;
            return new(surface.Surface, surface.Index, surface.Surface == AssGradientSurface.PositionedAlpha || _alpha.IsChecked == true);
        }
    }
    private AssGradientFormat Format => _formats.SelectedItem is AssGradientFormat selected ? selected : AssGradientFormat.Mangetsu;

    public GradientEditorWindow(GradientEditorRequest request) : base(request.InitialColor,request.RecentColorsPath,embedded:true)
    {
        _request = request;
        _base = request.Source;
        Title = "Color Control Center";
        Name = "GradientEditor";
        var rawPicker=(Control)Content!;
        Content=null;
        SizeToContent=SizeToContent.Manual;
        CanResize=true;
        Width = 780;
        Height = 620;
        MinWidth = 640;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AppBackgroundBrush"));
        var surfaces = new List<SurfaceChoice>
        {
            new(AssGradientSurface.Text, 1, "Primary fill"), new(AssGradientSurface.Text, 2, "Secondary karaoke fill"),
            new(AssGradientSurface.Text, 4, "Shadow / box fill"), new(AssGradientSurface.Text, 5, "Underline / strikeout"),
            new(AssGradientSurface.WaitingOutline, 1, "Waiting karaoke outline"), new(AssGradientSurface.PositionedAlpha, 1, "Positioned alpha mask")
        };
        surfaces.AddRange(Enumerable.Range(1, 10).Select(index => new SurfaceChoice(AssGradientSurface.Border, index, $"Outline {index}")));
        surfaces.AddRange(Enumerable.Range(1, 10).Select(index => new SurfaceChoice(AssGradientSurface.BoxBorder, index, $"Box border {index}")));
        _surfaces.ItemsSource = surfaces;
        _surfaces.SelectedIndex = 0;

        var advanced=new Grid{ColumnDefinitions=new("156,*"),ColumnSpacing=10};
        var sidebar=new DockPanel{LastChildFill=true};
        var targetCaption=new TextBlock{Text="Target",Margin=new Thickness(0,0,0,4)};
        DockPanel.SetDock(targetCaption,Dock.Top);sidebar.Children.Add(targetCaption);
        sidebar.Children.Add(_surfaces);advanced.Children.Add(sidebar);
        var controls=new StackPanel{Spacing=6};
        var component=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,Children={_alpha}};
        controls.Children.Add(component);
        _formatControls.Children.Add(new TextBlock{Text="Gradient format"});_formatControls.Children.Add(_formats);
        controls.Children.Add(_formatControls);
        controls.Children.Add(_inline);
        controls.Children.Add(_paint);
        controls.Children.Add(new TextBlock{Text="Exact arguments"});
        controls.Children.Add(_arguments);
        _slideControls.Children.Add(new TextBlock{Text="Initial gradient slide width"});
        _slideControls.Children.Add(_globalWidth);
        _slideControls.Children.Add(new TextBlock{Text="Target slide width"});
        _slideControls.Children.Add(_targetWidth);
        controls.Children.Add(_slideControls);
        var clear=new Button{Content="Clear gradient",HorizontalAlignment=HorizontalAlignment.Left};
        _slideControls.Children.Add(clear);
        _preview.Height=105;
        controls.Children.Add(_preview);
        var scroll=new ScrollViewer{Content=controls,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        Grid.SetColumn(scroll,1);advanced.Children.Add(scroll);
        var apply = new Button { Name = "GradientApply", Content = "Apply", MinWidth = 70 };
        var ok = new Button { Name = "GradientOk", Content = "OK", MinWidth = 70, IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 70, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8,
            Children = { apply, ok, cancel } };
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(_status);
        footer.Children.Add(buttons);
        var root = new Grid { Margin = new Thickness(8), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 6 };
        _mode.SelectedIndex=request.StartWithRawColor?0:2;
        root.Children.Add(_mode);
        var body=new Grid();
        body.Children.Add(rawPicker);body.Children.Add(advanced);
        Grid.SetRow(body,1);root.Children.Add(body);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        var names = new NameScope();
        NameScope.SetNameScope(this, names);
        foreach (var control in new Control[] { _mode, _surfaces, _formats, _alpha, _arguments, _globalWidth, _targetWidth, _preview, apply, ok })
            names.Register(control.Name!, control);
        names.Complete();
        Content = root;

        void SwitchMode()
        {
            rawPicker.IsVisible=RawMode;advanced.IsVisible=!RawMode;
            ok.Content=RawMode?"Insert":"OK";
            if(RawMode)
            {
                Width=650;Height=465;
                if (_rawChanged) PreviewRawColor();
                else _request.RestorePreview?.Invoke();
                _status.Text="Insert the exact ASS RGB value at the caret.";
            }
            else{Width=780;Height=620;SelectTarget();}
        }
        _mode.SelectionChanged+=(_,_)=>SwitchMode();
        _surfaces.SelectionChanged += (_, _) => SelectTarget();
        _alpha.IsCheckedChanged += (_, _) => SelectTarget();
        _formats.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            _loading=true;
            try
            {
                var pending=_paints.GetValueOrDefault(Target);var existing=Existing(Target);
                _arguments.Text=pending is {Format:{ } pf}&&pf==Format?pending.Value:existing is { } e&&e.Format==Format?e.Arguments:"";
            }
            finally{_loading=false;}
            RebuildInline();RefreshPreview();
        };
        // PropertyChanged is synchronous; a deferred TextChanged must not
        // rebuild the live stop control while it still owns pointer capture.
        _arguments.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty&&!_loading&&!_writingInline){SavePaint();RebuildInline();}};
        _globalWidth.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty&&!_loading)SaveWidth("grds",_globalWidth.Text??"");};
        _targetWidth.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty&&!_loading)SaveWidth(AssGradientEditing.SlideName(Target),_targetWidth.Text??"");};
        _paint.Click += async (_, _) =>
        {
            try { await EditStopsAsync(); }
            catch (Exception error) { _status.Text = error.Message; }
        };
        clear.Click += (_, _) => _arguments.Text = "()";
        ColorChanged += _ => { if (RawMode) { _rawChanged = true; PreviewRawColor(); } };
        apply.Click += (_, _) => { if (RawMode) CommitRawColor(); else Commit(); };
        ok.Click += (_, _) =>
        {
            if (RawMode ? CommitRawColor() : Commit()) Close();
        };
        cancel.Click += (_, _) => Close();
        Closed += (_, _) => { _preview.Dispose(); _request.RestorePreview?.Invoke(); };
        SwitchMode();
    }

    private AssGradientValue? Existing(AssGradientTarget target) => AssGradientEditing.ReadInline(_base.Text, _base.SelectionStart, target);

    private AssTextEdit RawColorEdit() => AssTransformColors.InsertValue(_base.Text,
        _rawValueRange?.Start ?? _base.SelectionStart, _rawValueRange?.End ?? _base.SelectionEnd, SelectedColor);

    private void PreviewRawColor()
    {
        try { _request.PreviewEdit?.Invoke(RawColorEdit()); _status.Text = ""; }
        catch (ArgumentException error) { _status.Text = error.Message; }
    }

    private bool CommitRawColor()
    {
        if (!IsColorValid) return false;
        try
        {
            var edit = RawColorEdit();
            if (!_request.Apply(edit)) { _status.Text = "The subtitle changed. Reopen Color Control Center."; return false; }
            _base = edit;
            _rawValueRange = (edit.SelectionEnd - SelectedColor.RgbOverride.Length, edit.SelectionEnd);
            _paints.Clear();
            _widths.Clear();
            _previewText = null;
            RememberColor();
            return true;
        }
        catch (ArgumentException error) { _status.Text = error.Message; return false; }
    }

    private void SelectTarget()
    {
        if (_loading || RawMode || _surfaces.SelectedItem is not SurfaceChoice surface) return;
        _loading = true;
        try
        {
            _formatControls.IsVisible=_slideControls.IsVisible=!SolidMode;
            _alpha.IsEnabled = surface.Surface is not (AssGradientSurface.WaitingOutline or AssGradientSurface.PositionedAlpha);
            if (!_alpha.IsEnabled) _alpha.IsChecked = surface.Surface == AssGradientSurface.PositionedAlpha;
            var target = Target;
            var formats = Enum.GetValues<AssGradientFormat>().Where(target.Supports).ToArray();
            var existing = Existing(target);
            var pending = _paints.GetValueOrDefault(target);
            _formats.ItemsSource = formats;
            _formats.SelectedItem = pending?.Format ?? existing?.Format ?? formats[0];
            var initial=_request.ResolveColor?.Invoke(target)??_request.InitialColor;
            _arguments.Text=SolidMode
                ? pending is {Format:null}?pending.Value:target.Alpha?initial.AlphaOverride:initial.RgbOverride
                : pending is {Format:not null}?pending.Value:existing?.Arguments??"";
            _arguments.IsEnabled=!SolidMode||target.Surface!=AssGradientSurface.PositionedAlpha;
            var width = AssGradientEditing.SlideName(target);
            _globalWidth.Text = _widths.GetValueOrDefault("grds") ?? AssGradientEditing.ReadSlide(_base.Text, "grds");
            _targetWidth.Text = _widths.GetValueOrDefault(width) ?? AssGradientEditing.ReadSlide(_base.Text, width);
        }
        finally { _loading = false; }
        RebuildInline();RefreshPreview();
    }

    private void SavePaint()
    {
        var value = _arguments.Text?.Trim() ?? "";
        var existing = Existing(Target);
        if(SolidMode)
        {
            if(value.Length>0)_paints[Target]=new(null,value);
            else _paints.Remove(Target);
        }
        else if (value.Length == 0 || existing is not null && value == existing.Arguments && Format == existing.Format)
            _paints.Remove(Target);
        else _paints[Target] = new(Format, value);
        RefreshPreview();
    }

    private void SaveWidth(string name, string value)
    {
        if (value.Trim() == AssGradientEditing.ReadSlide(_base.Text, name)) _widths.Remove(name);
        else _widths[name] = value;
        RefreshPreview();
    }

    private AssTextEdit Build()
    {
        var edit = _base;
        foreach (var (target, paint) in _paints)
        {
            if(paint.Format is {} format)
                edit=AssGradientEditing.Apply(edit.Text,edit.SelectionStart,edit.SelectionEnd,target,format,paint.Value);
            else
            {
                if(!AssColor.TryParse(paint.Value,out var color))throw new ArgumentException("Enter a valid ASS color or alpha value.");
                if(target.Alpha)color=color with{Transparency=color.Red};
                edit=AssGradientEditing.ApplySolid(edit.Text,edit.SelectionStart,edit.SelectionEnd,target,color);
            }
        }
        foreach (var (name, width) in _widths) edit = AssGradientEditing.SetSlide(edit, name, width);
        return edit;
    }

    private void RefreshPreview()
    {
        _paint.Content="Choose color…";
        _paint.IsVisible=SolidMode;
        _paint.IsEnabled=Target.Surface!=AssGradientSurface.PositionedAlpha;
        try
        {
            var edit = Build();
            _status.Text = "";
            _request.PreviewEdit?.Invoke(edit);
            if (edit.Text == _previewText) return;
            _previewText = edit.Text;
            _preview.Update(_request.Preview(edit.Text), _request.PreviewTime);
        }
        catch (ArgumentException error) { _status.Text = error.Message; }
    }

    private bool Commit()
    {
        try
        {
            var edit = Build();
            if (edit.Text != _base.Text && !_request.Apply(edit))
            { _status.Text = "The subtitle changed. Reopen the gradient editor."; return false; }
            _base = edit;
            _rawValueRange = null;
            _rawChanged = false;
            _paints.Clear();
            _widths.Clear();
            SelectTarget();
            return true;
        }
        catch (ArgumentException error) { _status.Text = error.Message; return false; }
    }

    private static string DefaultArguments(AssGradientFormat format, bool alpha)
    {
        var paints = alpha ? "&H00&,&H80&" : "&H00C8FF&,&HFF8C40&";
        return format switch
        {
            AssGradientFormat.VSFilterMod => "(" + paints + "," + paints + ")",
            AssGradientFormat.Positioned => "(0,0,640,360,0," + paints + ")",
            _ => "(0," + paints + ")"
        };
    }

    private void RebuildInline()
    {
        _inline.Content=null;
        if(RawMode||SolidMode||Format==AssGradientFormat.Positioned)return;
        var target=Target;var format=Format;var corners=format==AssGradientFormat.VSFilterMod;
        var initial=_request.ResolveColor?.Invoke(target)??_request.InitialColor;
        var value=_arguments.Text?.Trim();
        if(string.IsNullOrWhiteSpace(value)||value=="()")
            value=corners?"("+string.Join(',',Enumerable.Repeat(target.Alpha?initial.AlphaOverride:initial.RgbOverride,4))+")":DefaultArguments(format,target.Alpha);
        string Dummy(string args)
        {
            var fields=args.Trim('(', ')').Split(',');
            var start=corners?0:1;
            return "("+string.Join(',',fields.Select((field,i)=>i<start||field.Trim().EndsWith('%')?field:"&HFFFFFF&"))+")";
        }
        var alphaTarget = target with { Alpha = true };
        var alphaPaint = _paints.GetValueOrDefault(alphaTarget);
        var existingAlpha = Existing(alphaTarget);
        var alphaValue = target.Alpha ? value : alphaPaint?.Format == format ? alphaPaint.Value :
            existingAlpha?.Format == format ? existingAlpha.Arguments : null;
        var originalPaint = _paints.GetValueOrDefault(target);
        var originalArguments = _arguments.Text;
        _inline.Content=StyleGradientPicker.CreateEditor(this,initial,target.Alpha?Dummy(value):value,
            alphaValue is "()" ? null : alphaValue,corners,_request.RecentColorsPath,changed:result=>
            {
                if(_loading||RawMode||SolidMode||Target!=target||Format!=format)return;
                _writingInline=true;
                try
                {
                    if (result is null)
                    {
                        RestorePaint(target, originalPaint);
                        RestorePaint(alphaTarget, alphaPaint);
                        _arguments.Text = originalArguments;
                        RefreshPreview();
                    }
                    else
                    {
                        _arguments.Text=(target.Alpha?result.Alpha:result.Color)??"()";
                        if(!target.Alpha&&target.Surface!=AssGradientSurface.WaitingOutline)
                        {
                            if (result.Alpha is { } alpha) _paints[alphaTarget] = new(format, alpha);
                            else if (result.Color is null && alphaValue is not null) _paints[alphaTarget] = new(format, "()");
                            else RestorePaint(alphaTarget, alphaPaint);
                        }
                        SavePaint();
                    }
                }
                finally{_writingInline=false;}
            },alphaOnly:target.Alpha);
    }

    private void RestorePaint(AssGradientTarget target, Paint? paint)
    {
        if (paint is null) _paints.Remove(target);
        else _paints[target] = paint;
    }

    private async Task EditStopsAsync()
    {
        if(!SolidMode)return;
        var target=Target;
        var initial=_request.ResolveColor?.Invoke(target)??_request.InitialColor;
        if(AssColor.TryParse(_arguments.Text,out var parsed))
            initial=target.Alpha?initial with{Transparency=parsed.Red}:parsed with{Transparency=initial.Transparency};
        var alphaTarget = target with { Alpha = true };
        var originalPaint = _paints.GetValueOrDefault(target);
        var originalAlpha = _paints.GetValueOrDefault(alphaTarget);
        var originalArguments = _arguments.Text;
        void SetArguments(string? text)
        {
            _writingInline = true;
            try { _arguments.Text = text; }
            finally { _writingInline = false; }
        }
        void Update(AssColor color)
        {
            SetArguments(target.Alpha ? color.AlphaOverride : color.RgbOverride);
            if (!target.Alpha && target.Surface != AssGradientSurface.WaitingOutline)
            {
                if (color.Transparency != initial.Transparency) _paints[alphaTarget] = new(null, color.AlphaOverride);
                else RestorePaint(alphaTarget, originalAlpha);
            }
            SavePaint();
        }
        var picker=new AssColorDialog(initial,_request.RecentColorsPath,previewColor:Update);
        if (await (NavigationHost is {} host?picker.ShowForNavigationAsync(this,host):picker.ShowDialog<AssColor?>(this)) is not null)
            return;
        RestorePaint(target, originalPaint);
        RestorePaint(alphaTarget, originalAlpha);
        SetArguments(originalArguments);
        RefreshPreview();
    }
}
