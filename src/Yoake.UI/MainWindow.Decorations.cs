using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Subtitles;
using Yoake.UI.ViewModels;

namespace Yoake.UI;

public partial class MainWindow
{
    private MainWindowViewModel.DecorationEditSession? _decorationSession;
    private bool _decorationKeyHooked;

    private void DecorationContextRequested(object? sender, ContextRequestedEventArgs args)
    {
        if (sender is not Control anchor || _model is not { } model) return;
        args.Handled = true;
        CloseDecorationFlyout();
        var decoration = ReferenceEquals(anchor, SubtitleUnderlineButton) ? "u" : "s";
        try
        {
            if (model.BeginDecorationEdit(decoration) is not { } session) return;
            _decorationSession = session;
            BuildDecorationFlyout(model, session);
            DecorationPopup.PlacementTarget = anchor;
            DecorationPopup.Closed -= DecorationPopupClosed;
            DecorationPopup.Closed += DecorationPopupClosed;
            DecorationPopup.IsOpen = true;
        }
        catch (Exception error)
        {
            CloseDecorationFlyout();
            model.Registry.ReportFailure(MainWindowViewModel.ApplyDecorationCommand, error);
        }
    }

    private void DecorationPopupClosed(object? sender, EventArgs args) => CloseDecorationFlyout();

    private void CloseDecorationFlyout()
    {
        var session = _decorationSession;
        _decorationSession = null;
        DecorationPopup.Closed -= DecorationPopupClosed;
        DecorationPopup.IsOpen = false;
        session?.Dispose();
        DecorationFlyoutContent.Children.Clear();
    }

    private void BuildDecorationFlyout(MainWindowViewModel model, MainWindowViewModel.DecorationEditSession session)
    {
        var panel = DecorationFlyoutContent;
        var changes = new Dictionary<string,string>(StringComparer.Ordinal);
        var invalid = new HashSet<string>(StringComparer.Ordinal);
        var resetters = new List<Action>();
        var prefix = session.Decoration;
        var apply = new Button { Content = "Apply", MinWidth = 54, Padding = new Thickness(6,2) };
        var reset = new Button { Content = "Reset", Padding = new Thickness(6,2) };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(6,2) };
        var status = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        bool ready = false, batching = false;
        string Initial(string suffix) => session.Initial.TryGetValue(prefix+suffix, out var value) ? value : "";
        string Current(string suffix) => changes.TryGetValue(prefix+suffix, out var value) ? value : Initial(suffix);
        bool CurrentSession() => ReferenceEquals(_decorationSession, session);
        void Preview()
        {
            if (!ready || batching || !CurrentSession()) return;
            var valid = invalid.Count == 0;
            try { if (valid) valid = session.Preview(changes); }
            catch (Exception error)
            {
                model.Registry.ReportFailure(MainWindowViewModel.ApplyDecorationCommand, error);
                CloseDecorationFlyout();
                return;
            }
            apply.IsEnabled = valid;
            status.IsVisible = !valid;
            status.Text = invalid.Count != 0 ? "Check the highlighted value format." : "The editing target changed.";
        }
        void Change(string suffix, string value)
        {
            value = value.Trim();
            var key = prefix+suffix;
            if (value == Initial(suffix)) { changes.Remove(key); invalid.Remove(key); }
            else if (AssDecorationEditing.IsValid(suffix,value)) { changes[key]=value; invalid.Remove(key); }
            else invalid.Add(key);
            Preview();
        }
        void Divider()
        {
            var line = new Border { Height = 1, Margin = new Thickness(0,1) };
            line.Bind(Border.BackgroundProperty, this.GetResourceObservable("DividerBrush"));
            panel.Children.Add(line);
        }
        Grid Row(string label)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 5,
                MinHeight = 24, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(row);
            return row;
        }
        void Add(Grid row, Control control, int column)
        {
            Grid.SetColumn(control,column); row.Children.Add(control);
        }
        void Number(string label, string suffix, string watermark, double min, double max, double step, double initialSlider,
            bool alpha = false)
        {
            var row = Row(label);
            string Display(string raw) => alpha && AssColor.TryParse(raw,out var a)
                ? a.Red.ToString(CultureInfo.InvariantCulture) : raw;
            var input = new TextBox { Tag = "DecorationNumber:"+suffix, Width = 82, Height = 24, MinHeight = 24, MaxHeight = 24,
                VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                AcceptsReturn = false, Padding = new Thickness(3,0),
                Watermark = watermark, Text = Display(Initial(suffix)), FontSize = 12 };
            var slider = new Slider { Tag = "DecorationSlider:"+suffix, Width = 72, Height = 24, MinHeight = 24, MaxHeight = 24,
                VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0),
                Minimum = min, Maximum = max, TickFrequency = step };
            // Override only this compact horizontal slider's Fluent geometry.
            // Keep the real Track, Thumb, native keyboard controls and themed
            // normal/hover/pressed/disabled brushes.
            slider.Resources["SliderHorizontalThumbWidth"] = 6d;
            slider.Resources["SliderHorizontalThumbHeight"] = 18d;
            slider.Resources["SliderThumbCornerRadius"] = new CornerRadius(1.5);
            slider.Resources["SliderHorizontalHeight"] = 24d;
            slider.Resources["SliderPreContentMargin"] = new GridLength(3);
            slider.Resources["SliderPostContentMargin"] = new GridLength(3);
            slider.Resources["SliderTrackThemeHeight"] = 2d;
            bool syncing = false;
            void SyncSlider()
            {
                syncing = true;
                var text = input.Text ?? "";
                slider.Value = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)
                    ? Math.Clamp(n,min,max) : initialSlider;
                syncing = false;
            }
            SyncSlider();
            input.TextChanged += (_, _) =>
            {
                if (syncing) return;
                SyncSlider();
                var value = (input.Text ?? "").Trim();
                if (alpha && value.Length != 0)
                    value = byte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var a)
                        ? $"&H{a:X2}&" : value;
                Change(suffix,value);
            };
            slider.ValueChanged += (_, _) =>
            {
                if (syncing) return;
                var n = Math.Round(slider.Value/step)*step;
                input.Text = n.ToString("0.##",CultureInfo.InvariantCulture);
            };
            ToolTip.SetTip(input, suffix == "t" ? "Script units or font-relative percentage; blank restores the style." :
                suffix == "pad" ? "Signed script units, or (left,right); blank restores the style." :
                alpha ? "ASS alpha: 0 opaque, 255 transparent; blank restores the style." : "Blank restores the style.");
            Add(row,slider,1); Add(row,input,2);
            resetters.Add(() => { input.Text = ""; Change(suffix,""); });
        }
        void Choice(string label, string suffix, string[] options, string[] values)
        {
            var row = Row(label);
            var choice = new ComboBox { ItemsSource = options, Width = 150, Height = 24, MinHeight = 24, MaxHeight = 24,
                VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4,0),
                SelectedIndex = Math.Max(0,Array.IndexOf(values,Initial(suffix))) };
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex >= 0) Change(suffix,values[choice.SelectedIndex]);
            };
            Grid.SetColumnSpan(choice,2); Add(row,choice,1);
            resetters.Add(() => { choice.SelectedIndex = 0; Change(suffix,""); });
        }
        void Color(string label, string suffix, string alphaSuffix, AssColor fallback)
        {
            var row = Row(label);
            var swatch = new Border { Width = 25, Height = 15, BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray };
            var picker = new Button { Content = swatch, Padding = new Thickness(4,1), Height = 24, MinHeight = 24,
                VerticalAlignment = VerticalAlignment.Center };
            var inherit = new CheckBox { Content = "Inherit", IsChecked = Initial(suffix).Length == 0,
                MinHeight = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0) };
            bool syncing = false;
            AssColor Effective()
            {
                var c = AssColor.TryParse(Current(suffix),out var rgb) ? rgb : fallback;
                var a = AssColor.TryParse(Current(alphaSuffix),out var opacity) ? opacity.Red : fallback.Transparency;
                return c with { Transparency = a };
            }
            void Refresh()
            {
                var c=Effective();
                swatch.Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(c.Red,c.Green,c.Blue));
                picker.IsEnabled = inherit.IsChecked != true;
            }
            Refresh();
            inherit.IsCheckedChanged += (_, _) =>
            {
                if (syncing) return;
                Change(suffix,inherit.IsChecked == true ? "" : Effective().RgbOverride);
                Refresh();
            };
            picker.Click += async (_, _) =>
            {
                if (!CurrentSession()) return;
                DecorationPopup.IsLightDismissEnabled = false;
                try
                {
                    // The existing authoring color dialog, recent colors and BGR
                    // conversion are shared with the normal four ASS channels.
                    var chosen = await ChooseColorAsync(Effective());
                    if (chosen is not { } c || !CurrentSession()) return;
                    syncing = true; inherit.IsChecked = false; syncing = false;
                    // Alpha has its own independent field; the swatch edits RGB.
                    Change(suffix,c.RgbOverride); Refresh();
                }
                catch (Exception error) { model.Registry.ReportFailure(MainWindowViewModel.ApplyDecorationCommand,error); }
                finally { if (CurrentSession()) DecorationPopup.IsLightDismissEnabled = true; }
            };
            ToolTip.SetTip(picker,"Choose RGB using Yoake's color picker. Alpha is edited separately below.");
            Add(row,inherit,1); Add(row,picker,2);
            resetters.Add(() => { syncing = true; inherit.IsChecked = true; syncing = false; Change(suffix,""); Refresh(); });
        }
        panel.Children.Add(new TextBlock { Text = prefix == "u" ? "Underline" : "Strikeout", FontWeight = FontWeight.SemiBold });
        Divider();
        Choice("Extend to longest line","le",["Inherit","No","Yes"],["","0","1"]);
        Number("Thickness","t","Font metric",0,20,0.5,2);
        Number("Y offset","y","Inherit",-30,30,0.5,0);
        Number("X padding","pad","Inherit",-15,30,0.5,0);
        Divider();
        Color("Fill color","c","a",session.Fill);
        Number("Fill alpha","a","Inherit",0,255,1,session.Fill.Transparency,true);
        Divider();
        Color("Outline color","bc","ba",session.Border);
        Number("Outline width","bord","Inherit",0,20,0.5,2);
        Number("Outline alpha","ba","Inherit",0,255,1,session.Border.Transparency,true);
        Divider();
        Choice("Rendering order","layer",["Inherit","Default","Behind text","In front of text"],["","0","1","2"]);
        panel.Children.Add(status);
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 5 };
        Add(footer,reset,0); Add(footer,cancel,2); Add(footer,apply,3);
        panel.Children.Add(footer);
        reset.Click += (_, _) =>
        {
            batching = true;
            foreach (var action in resetters) action();
            batching = false; Preview();
        };
        cancel.Click += (_, _) => CloseDecorationFlyout();
        apply.Click += async (_, _) =>
        {
            if (!CurrentSession() || invalid.Count != 0) return;
            if (await model.Registry.InvokeAsync(MainWindowViewModel.ApplyDecorationCommand,new(model.ActiveDocumentId),session)
                && session.Accepted && CurrentSession()) CloseDecorationFlyout();
        };
        if (!_decorationKeyHooked) panel.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true; CloseDecorationFlyout();
        };
        _decorationKeyHooked = true;
        ready = true;
        Preview();
    }
}
