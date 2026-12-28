using Avalonia.Controls;
using Avalonia.Threading;
using Yoake.UI.Controls;
using Yoake.UI.Services;
using Yoake.UI.ViewModels;

namespace Yoake.UI;

public partial class MainWindow
{
    private string? _lastJapaneseBracket;
    public async Task<string?> ChooseBracketPairAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var dialog = new BracketPickerWindow(_lastJapaneseBracket);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(null); }));
        var choice = await dialog.ShowDialog<string?>(this);
        if (choice is not null and not ("ruby-reading" or "ruby-base")) _lastJapaneseBracket = choice;
        return choice;
    }
    public async Task ShowGradientEditorAsync(GradientEditorRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var dialog = new GradientEditorWindow(request);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }));
        await dialog.ShowForNavigationAsync(this,this);
    }

    public async Task ShowChatStyleEditorAsync(ChatStyleEditorRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var dialog = new ChatStyleEditorWindow(request);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }));
        await dialog.ShowDialog(this);
    }

    private void RefreshJapaneseBrackets()
    {
        var flyout=new Avalonia.Controls.MenuFlyout();
        foreach(var pair in Yoake.Core.Subtitles.AssInlineInsertion.Brackets)
        {
            var command=_model?.Actions["text/insert/brackets/"+pair.Id];
            var item=new MenuItem { Name="JapaneseBracket_"+pair.Id.Replace('-','_'),Header=pair.Left+" "+pair.Right,Command=command,InputGesture=command?.InputGesture };
            if(command is not null)command.PropertyChanged+=(_,args)=>{if(args.PropertyName==nameof(command.InputGesture))item.InputGesture=command.InputGesture;};
            flyout.Items.Add(item);
        }
        this.FindControl<Avalonia.Controls.Button>("JapaneseBracketsButton")!.Flyout=flyout;
    }
    public Task ShowKanjiTimingAsync(MainWindowViewModel model,Guid owner,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(model.ActiveDocumentId!=owner)return Task.CompletedTask;
        var existing=OwnedWindows.OfType<KanjiTimingWindow>().FirstOrDefault();if(existing is not null)existing.Activate();else new KanjiTimingWindow(model).Show(this);return Task.CompletedTask;
    }
    public Task ShowPostprocessAsync(MainWindowViewModel model,Guid owner,CancellationToken token)
    { token.ThrowIfCancellationRequested();if(model.ActiveDocumentId==owner)new PostprocessWindow(model,owner).Show(this);return Task.CompletedTask; }
    public async Task<ulong?> ChooseSubtitleTrackAsync(IReadOnlyList<Yoake.Core.Media.MatroskaSubtitleTrack> tracks,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var dialog=new SubtitleTrackWindow(tracks);
        using var registration=token.Register(()=>Avalonia.Threading.Dispatcher.UIThread.Post(()=>dialog.Close((ulong?)null)));
        return await dialog.ShowDialog<ulong?>(this);
    }
    public async Task<Yoake.Core.Subtitles.FuriganaReading?> ChooseFuriganaAsync(string source,int start,int end,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var dialog=new FuriganaWindow(source,start,end);
        using var registration=token.Register(()=>Avalonia.Threading.Dispatcher.UIThread.Post(()=>dialog.Close((Yoake.Core.Subtitles.FuriganaReading?)null)));
        return await dialog.ShowDialog<Yoake.Core.Subtitles.FuriganaReading?>(this);
    }
    public async Task<int?> ChooseAudioTrackAsync(IReadOnlyList<Yoake.Core.Media.AudioTrackInfo> tracks,int? current,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var dialog=new AudioTrackWindow(tracks,current);
        using var registration=token.Register(()=>Avalonia.Threading.Dispatcher.UIThread.Post(()=>dialog.Close((int?)null)));
        return await dialog.ShowDialog<int?>(this);
    }
    public Task<int?> ChooseSubtitleEncodingAsync()=>new SubtitleEncodingWindow().ShowDialog<int?>(this);
    public Task ShowMangetsuMetadataAsync(MainWindowViewModel model,Guid owner,CancellationToken token)
    { token.ThrowIfCancellationRequested();if(model.ActiveDocumentId==owner)new MangetsuMetadataWindow(model,owner).Show(this);return Task.CompletedTask; }
    public Task ShowAssistantAsync(MainWindowViewModel model,Guid owner,EditorAssistantMode mode,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(model.ActiveDocumentId!=owner)return Task.CompletedTask;
        var existing=OwnedWindows.OfType<EditorAssistantWindow>().FirstOrDefault(w=>w.Mode==mode);
        if(existing is not null)existing.Activate();else new EditorAssistantWindow(model,mode).Show(this);
        return Task.CompletedTask;
    }
    public Task ShowLogAsync(string path)=>new LogWindow(path,error=>_model?.Registry.ReportFailure("app/log",error)).ShowDialog(this);
    public Task ShowOptionsAsync(MainWindowViewModel model)=>new OptionsWindow(model).ShowDialog(this);
}
