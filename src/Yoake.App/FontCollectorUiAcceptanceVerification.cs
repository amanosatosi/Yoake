using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using Microsoft.Win32;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Fonts;
using Yoake.Core.Hotkeys;
using Yoake.Core.Logging;
using Yoake.Core.Subtitles;
using Yoake.Native;
using Yoake.UI;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal sealed class FontCollectorUiAcceptanceVerification(IClassicDesktopStyleApplicationLifetime desktop,MainWindow window,MainWindowViewModel model,StartupOptions options)
{
    private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    private bool _ready,_ticking;private int _stage;private FontCollectorWindow? _dialog;private IDisposable? _collectionFont,_italicFont;
    private SubtitleEditor? _editor;private object? _draft,_selection;private string _source="",_history="",_path="",_destination="";private ResolvedFontFile[] _files=[];private string _folder="",_zip="";
    private object? _waveform,_times,_keys;private string? _audio,_video;private int _frame;
    private string _catalogReport = "";
    private T In<T>(string name)where T:Control=>_dialog!.FindControl<T>(name)??throw new InvalidOperationException("Missing font collection control: "+name);
    public void Start(){window.LayoutUpdated+=(sender,args)=>_ready=window.IsVisible&&window.Bounds.Width>0;_timer.Tick+=Tick;_timer.Start();}
    private async void Tick(object? sender,EventArgs args)
    {
        if(!_ready||_ticking)return;_ticking=true;options.MarkStartupVerified();
        try
        {
            switch(_stage++)
            {
                case 0:
                    Require(window.TryGetPlatformHandle() is not null,"Font collection requires the real native application.");
                    var fonts=Path.Combine(options.VerificationMedia!,"fonts");
                    await VerifyAttachedFaceAsync(fonts);
                    if (OperatingSystem.IsWindows()) await VerifyWindowsDiscoveryAsync(fonts);
                    _collectionFont=WindowsFontFileResolver.RegisterAcceptanceFont(Path.Combine(fonts,"日本語 collection.ttc"));_italicFont=WindowsFontFileResolver.RegisterAcceptanceFont(Path.Combine(fonts,"Italic fixture.ttf"));
                    _path=Path.Combine(options.ProfileDirectory!,"font-collector.ass");
                    string Style(string name,int bold,int italic)=>$"Style: {name},Yoake CI 日本語,24,&H00FFFFFF,&H0000FFFF,&H00000000,&H64000000,{bold},{italic},0,0,100,100,0,0,1,2,0,2,10,10,10,1\n";
                    File.WriteAllText(_path,"[Script Info]\nPlayResX: 640\nPlayResY: 480\n[V4+ Styles]\nFormat: "+string.Join(',',AssDocument.StyleFormat)+"\n"+Style("Default",0,0)+Style("Bold",-1,0)+Style("Italic",0,-1)+"[Events]\nFormat: "+string.Join(',',AssDocument.EventFormat)+"\nDialogue: 0,0:00:00.00,0:00:01.00,Default,,0,0,0,,regular{\\rBold}bold{\\rItalic}italic{\\fn0}reset{\\fnYoake CI Missing}missing\n[Future]\nkeep: exactly\n");
                    Require(model.OpenSubtitle(_path),"Open controlled font document.");_editor=model.ActiveEditor;_source=_editor!.Document.Serialize();_history=_editor.Undo.NextUndoName??"";
                    Require(await model.OpenMediaAsync(Path.Combine(options.VerificationMedia!,"av.avi")),"Load the existing native media session before font collection.");
                    _waveform=model.WaveformSamples;_times=model.FrameTimes;_keys=model.Keyframes;_audio=model.AudioSourcePath;_video=model.VideoSourcePath;_frame=model.CurrentFrame;
                    model.Draft!.Text+="{\\r}日本語 မြန်မာ 👩‍👩‍👧 é";model.Draft.Start="unfinished";_draft=model.Draft;_selection=model.SelectedEvent;
                    window.FindControl<MenuItem>("ToolsMenu")!.IsSubMenuOpen=true;return;
                case 1:
                    Press(window.FindControl<MenuItem>("FontCollectorMenu")!,Key.Enter);return;
                case 2:
                    _dialog=window.OwnedWindows.OfType<FontCollectorWindow>().Single();Require(_dialog.TryGetPlatformHandle() is not null,"Fonts Collector is a real native window.");Require(In<ComboBox>("FontCollectorMode").SelectedIndex==0,"Default action is a non-destructive check.");
                    foreach(var name in new[]{"FontCollectorMode","FontCollectorFonts","FontCollectorLog","FontCollectorStart","FontCollectorClose"})Within(In<Control>(name),_dialog);
                    Press(In<Button>("FontCollectorStart"),Key.Enter);return;
                case 3:
                    if(model.FontCollectorBusy){_stage--;return;}
                    Require(model.FontReport is {} report&&report.Fonts.Length>=4&&In<ListBox>("FontCollectorFonts").ItemCount==report.Fonts.Length,"Native font scan populates the real report list.");
                    Require(model.FontReport!.Fonts.Count(f=>f.Match==FontMatch.Exact)>=3&&model.FontReport.Fonts.Any(f=>f.Usage.Request.Family=="Yoake CI Missing"&&f.Match!=FontMatch.Exact&&f.Files.Length==0),"Exact private-font resolution succeeds and fallback substitutions cannot be collected as missing requested fonts.");
                    Require(model.FontReport.Fonts.Any(f=>f.FaceIndex==1&&f.Files.Any(p=>p.Path.EndsWith(".ttc",StringComparison.OrdinalIgnoreCase))),"Bold face maps to the actual TTC index and physical file.");
                    Require(model.FontReport.Fonts.Any(f=>f.MissingGlyphs.Any(c=>c>0x7F)),"Japanese/Burmese/supplementary coverage comes from the actual face, not a fake family-name match.");
                    _files=model.FontReport.Fonts.Where(f=>f.Match==FontMatch.Exact).SelectMany(f=>f.Files).DistinctBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToArray();Require(_files.Length==2,"Regular/Bold share one TTC while Italic maps to its separate TTF.");
                    Require(!string.IsNullOrWhiteSpace(In<TextBox>("FontCollectorLog").Text)&&model.FontOutput is null,"Check-only log is readable and writes no collection.");Unchanged();
                    In<ComboBox>("FontCollectorMode").SelectedIndex=1;_destination=Path.Combine(options.ProfileDirectory!,"日本語 collection outputs");In<TextBox>("FontCollectorDestination").Text=_destination;Press(In<Button>("FontCollectorStart"),Key.Enter);return;
                case 4:
                    Require(!model.FontCollectorBusy&&model.FontOutput is null&&In<TextBlock>("FontCollectorStatus").Text!.Contains("permission"),"Copying requires explicit rights acknowledgement and keeps validation visible.");
                    In<CheckBox>("FontCollectorRights").IsChecked=true;var destination=In<TextBox>("FontCollectorDestination");destination.Focus();var presenter=destination.GetVisualDescendants().OfType<TextPresenter>().Single();presenter.PreeditText="にほん";Press(destination,Key.Enter);presenter.PreeditText="";return;
                case 5:
                    Require(!model.FontCollectorBusy&&model.FontOutput is null,"IME Enter cannot start collection.");Press(In<Button>("FontCollectorStart"),Key.Enter);return;
                case 6:
                    if(model.FontCollectorBusy){_stage--;return;}
                    Require(model.FontOutput is {Files:2}&&Directory.Exists(model.FontOutput.Path),"Real button publishes a complete deduplicated font folder.");_folder=model.FontOutput!.Path;await VerifyFolder(_folder);Unchanged();
                    In<ComboBox>("FontCollectorMode").SelectedIndex=3;_zip=Path.Combine(_destination,"日本語 release.zip");In<TextBox>("FontCollectorDestination").Text=_zip;Press(In<Button>("FontCollectorStart"),Key.Enter);return;
                case 7:
                    if(model.FontCollectorBusy){_stage--;return;}
                    Require(model.FontOutput is {Files:2}&&File.Exists(model.FontOutput.Path),"Actual ZIP mode publishes a valid archive.");await VerifyZip(model.FontOutput!.Path);Unchanged();
                    In<ComboBox>("FontCollectorMode").SelectedIndex=2;Press(In<Button>("FontCollectorStart"),Key.Enter);return;
                case 8:
                    if(model.FontCollectorBusy){_stage--;return;}
                    Require(model.FontOutput is {Files:2}&&Path.GetDirectoryName(model.FontOutput.Path)==Path.GetDirectoryName(_path),"Script-folder mode publishes its predictable fonts batch beside the subtitle.");await VerifyFolder(model.FontOutput!.Path);Unchanged();
                    In<ComboBox>("FontCollectorMode").SelectedIndex=3;In<TextBox>("FontCollectorDestination").Text=Path.Combine(_destination,"canceled.zip");Press(In<Button>("FontCollectorStart"),Key.Enter);Press(In<Button>("FontCollectorCancel"),Key.Enter);return;
                case 9:
                    if(model.FontCollectorBusy){_stage--;return;}
                    Require(model.FontOutput is null&&!File.Exists(Path.Combine(_destination,"canceled.zip"))&&!Directory.EnumerateFileSystemEntries(_destination).Any(p=>Path.GetFileName(p).StartsWith(".yoake-fonts-",StringComparison.Ordinal)),"Real cancellation cannot publish a partial ZIP or leave staging data.");Unchanged();
                    Press(In<Button>("FontCollectorClose"),Key.Enter);return;
                case 10:
                    Require(!window.OwnedWindows.OfType<FontCollectorWindow>().Any(),"Actual Close releases the collector.");Unchanged();
                    await Invoke("settings/hotkeys/set",new HotkeyChange(HotkeyContext.Default,"tool/font_collector",["F9"]));Require(window.FindControl<MenuItem>("FontCollectorMenu")!.InputGesture?.Key==Key.F9,"Fonts menu uses the effective shortcut.");Press(window.FindControl<ListBox>("SubtitleRows")!,Key.F9);return;
                case 11:
                    _dialog=window.OwnedWindows.OfType<FontCollectorWindow>().Single();Require(_dialog.IsVisible,"Remapped keyboard opens the same collector.");Press(In<Button>("FontCollectorClose"),Key.Enter);return;
                case 12:
                    Require(StartupDiagnostics.BindingWarningCount==0&&StartupDiagnostics.FrameworkErrorCount==0,"Fonts Collector must not introduce framework/binding errors.");Unchanged();
                    _timer.Stop();_collectionFont?.Dispose();_italicFont?.Dispose();options.FinishVerification("PASS: real Tools Fonts Collector native menu and remapped grid key; catalog classification and native rendering/lifetime of a script-attached OFL face; actual process-private pinned OFL TTF/TTC Windows resolution, bold TTC face index and file mapping, inline/reset/fn0 variants, Unicode scalar glyph coverage and missing/fallback reporting; readable report/log/progress, non-destructive check default, rights and IME guards; exact whole-font bytes in atomic folder/script-folder/ZIP output; deduplication, Unicode paths and real cancellation cleanup; invalid draft, ASS source, active row and undo retained.\n"+_catalogReport);StartupDiagnostics.Complete();desktop.Shutdown(0);return;
            }
        }
        catch(Exception error){_timer.Stop();_collectionFont?.Dispose();_italicFont?.Dispose();Program.Fatal("Packaged Font Collector at stage "+(_stage-1),error);desktop.Shutdown(1);}
        finally{_ticking=false;}
    }
    [SupportedOSPlatform("windows")]
    private async Task VerifyWindowsDiscoveryAsync(string fonts)
    {
        const string fixtureFamily = "Yoake UI Latin";
        const string registration = "Yoake UI Latin CI fixture (TrueType)";
        var fixture = Path.GetFullPath(Path.Combine(fonts, "UI Latin.ttf"));
        var systemDirectory = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Fonts));
        var catalog = model.FontCatalog;
        Require(!File.Exists(Path.Combine(options.ProfileDirectory!, "font-catalog-cache.json")),
            "Startup leaves installed font analysis lazy.");
        var watch = Stopwatch.StartNew();
        var initial = await catalog.GetFamiliesAsync(null, CancellationToken.None);
        Require(!initial.Any(family => family.Name == fixtureFamily), "The quick catalog starts without the private fixture.");
        var quickElapsed = watch.ElapsedMilliseconds;

        var refreshedElapsed = 0L;
        using (WindowsFontFileResolver.RegisterAcceptanceFont(fixture))
        {
            var direct = await Task.Run(() =>
            {
                using var resolver = new WindowsFontFileResolver();
                return resolver.DiscoverInstalledFonts(includeSupplemental: false);
            });
            Require(!direct.Families.Contains(fixtureFamily, FontQuery.NameComparer) &&
                !direct.Sources.Any(source => FontQuery.NameComparer.Equals(source.Path, fixture)),
                "The process-private test font is absent from DirectWrite's system collection.");

            watch.Restart();
            var refreshed = await catalog.GetCatalogAsync(null, refresh: true, CancellationToken.None);
            refreshedElapsed = watch.ElapsedMilliseconds;
            var family = refreshed.Families.Single(row => row.Name == fixtureFamily);
            Require(family.Faces.Any(face => face.Coverage.Scripts.Contains("Latn") &&
                (FontQuery.NameComparer.Equals(face.File, fixture) || face.SourceBytes is not null)),
                "Supplementary GDI discovery resolves the exact private font and its Latin glyphs.");
            Require(family.Aliases.Contains(fixtureFamily + " Regular", FontQuery.NameComparer),
                "The catalog retains the GDI font's localized OpenType full name.");
            Require(refreshed.Families.SelectMany(row => row.Faces).Any(face => face.File is { } path &&
                FontQuery.NameComparer.Equals(Path.GetDirectoryName(path), systemDirectory)),
                "The catalog also contains physical system-wide Windows fonts.");
            Require((await catalog.GetFamiliesAsync(null, CancellationToken.None)).Any(row => row.Name == fixtureFamily),
                "Refresh replaces the initially cached family view.");
            await VerifyCatalogPreviewAsync(catalog, fixtureFamily);
        }
        Require(!(await catalog.GetCatalogAsync(null, refresh: true, CancellationToken.None)).Families
            .Any(family => family.Name == fixtureFamily), "Removing the private font and refreshing removes its family.");
        Require(!(await catalog.GetFamiliesAsync(null, CancellationToken.None)).Any(family => family.Name == fixtureFamily),
            "Removing the font updates future unfiltered pickers, too.");

        // This registry check uses the disposable hosted runner account.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
        {
            using var fontsKey = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            Require(fontsKey.GetValue(registration) is null, "The registry fixture slot is unused.");
            try
            {
                fontsKey.SetValue(registration, fixture, RegistryValueKind.String);
                var registered = await catalog.GetCatalogAsync(null, refresh: true, CancellationToken.None);
                Require(registered.Families.Any(family => family.Name == fixtureFamily &&
                    family.Faces.Any(face => FontQuery.NameComparer.Equals(face.File, fixture))),
                    "An exact font path registered only for the current Windows user is discovered.");
            }
            finally { fontsKey.DeleteValue(registration, throwOnMissingValue: false); }
            Require(!(await catalog.GetCatalogAsync(null, refresh: true, CancellationToken.None)).Families
                .Any(family => family.Name == fixtureFamily), "Deleting the per-user registration is reflected on refresh.");
        }
        _catalogReport = $"GDI refresh and exact preview verified. Quick discovery {quickElapsed} ms, full catalog refresh {refreshedElapsed} ms.\n";
    }

    private async Task VerifyCatalogPreviewAsync(Yoake.UI.Fonts.FontCatalogService catalog, string family)
    {
        var manager = new Yoake.UI.Fonts.FontManagerWindow(catalog);
        var dialog = manager.ShowDialog(window);
        try
        {
            var list = await WaitForAsync(() => manager.GetVisualDescendants().OfType<ListBox>()
                .FirstOrDefault(control => control.Name == "FontFamilies" && control.Items.OfType<CatalogFamily>().Any(row => row.Name == family)));
            list.SelectedItem = list.Items.OfType<CatalogFamily>().Single(row => row.Name == family);
            var sample = manager.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "FontSample");
            sample.Text = "Wim test 0123";
            await WaitForAsync(() => manager.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(control => control.Name == "FontPreview" && control.DesiredSize.Height > control.Margin.Top + control.Margin.Bottom));
            sample.Text = char.ConvertFromUtf32(0x100000);
            await WaitForAsync(() => manager.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(control => control.Text?.StartsWith("Missing glyphs:", StringComparison.Ordinal) == true));
        }
        finally { manager.Close(); await dialog; }

        static async Task<T> WaitForAsync<T>(Func<T?> result) where T : class
        {
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(8))
            {
                if (result() is { } value) return value;
                await Task.Delay(40);
            }
            throw new InvalidOperationException("The GDI font preview did not reach the expected state.");
        }
    }

    private async Task VerifyAttachedFaceAsync(string fonts)
    {
        await Task.Run(() =>
        {
            using var unicodeFont = File.OpenRead(Path.Combine(fonts, "MUA Office.ttf"));
            using var cmapOnly = File.OpenRead(Path.Combine(fonts, "UI Legacy Trap.ttf"));
            Require(OpenTypeMetadata.ReadCatalog(unicodeFont).Any(face => face.Coverage.Languages.Contains("my")),
                "The real Unicode MUA Office face, using legacy mymr composition and marks, supports Burmese.");
            Require(OpenTypeMetadata.ReadCatalog(cmapOnly).All(face => !face.Coverage.Scripts.Contains("Mymr")),
                "The cmap-only fixture cannot qualify as Myanmar-compatible without shaping tables.");
        });
        var bytes = await File.ReadAllBytesAsync(Path.Combine(fonts, "UI Latin.ttf"));
        var editor = new SubtitleEditor(AssDocument.Parse(
            "[Script Info]\nPlayResX: 640\nPlayResY: 480\n[V4+ Styles]\nFormat: " +
            string.Join(',', AssDocument.StyleFormat) +
            "\nStyle: Default,Yoake UI Latin,40,&H00FFFFFF,&H0000FFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,2,10,10,10,1\n" +
            "[Events]\nFormat: " + string.Join(',', AssDocument.EventFormat) +
            "\nDialogue: 0,0:00:00.00,0:00:01.00,Default,,0,0,0,,Wim test 0123\n"));
        var plain = editor.Document.Serialize();
        editor.ImportAttachments([PreparedAssAttachment.Create(AssAttachmentKind.Font, "fixture.ttf", bytes)], editor.Document.Revision);
        var families = await model.FontCatalog.GetFamiliesAsync(editor.Document, CancellationToken.None);
        var attached = families.Single(family => family.Name == "Yoake UI Latin").Faces.Single(face => face.Attachment is not null);
        Require(attached.Coverage.Scripts.Contains("Latn") && !attached.Coverage.Scripts.Contains("Jpan"),
            "The attached Latin fixture is classified by its face, independently of installed fonts.");
        var source = editor.Document.Serialize();
        await Task.Run(() =>
        {
            using var expected = new MangetsuSubtitleRenderer(plain, 640, 480, bytes);
            using var actual = new MangetsuSubtitleRenderer(source, 640, 480);
            using var noAttachment = new MangetsuSubtitleRenderer(plain, 640, 480);
            static byte[] Render(MangetsuSubtitleRenderer renderer)
            {
                const int width = 640, height = 480;
                var pixels = new byte[width * height * 4];
                renderer.Composite(new(width, height, width * 4, pixels), .5);
                return pixels;
            }
            var reference = Render(expected);
            var fallback = Render(noAttachment);
            Require(reference.Any(channel => channel != 0) && !reference.AsSpan().SequenceEqual(fallback),
                "The controlled ASS attachment produces visible glyphs distinct from fallback.");
            Require(reference.AsSpan().SequenceEqual(Render(actual)), "Mangetsu renders the attached face exactly.");
            actual.UpdateTrack(plain);
            Require(fallback.AsSpan().SequenceEqual(Render(actual)), "Removing the attachment clears the private renderer font.");
            actual.UpdateTrack(source);
            Require(reference.AsSpan().SequenceEqual(Render(actual)), "Restoring the attachment restores its rendering.");
        });
    }

    private void Unchanged()=>Require(ReferenceEquals(_editor,model.ActiveEditor)&&ReferenceEquals(_draft,model.Draft)&&ReferenceEquals(_selection,model.SelectedEvent)&&_editor!.Document.Serialize()==_source&&(_editor.Undo.NextUndoName??"")==_history&&model.Draft!.Start=="unfinished"&&File.ReadAllText(_path)==_source&&ReferenceEquals(_waveform,model.WaveformSamples)&&ReferenceEquals(_times,model.FrameTimes)&&ReferenceEquals(_keys,model.Keyframes)&&_audio==model.AudioSourcePath&&_video==model.VideoSourcePath&&_frame==model.CurrentFrame,"Font collection preserves exact source, original file, invalid draft, selection, undo and independent native media/timeline state.");
    private async Task VerifyFolder(string path)
    {
        await Task.Run(()=>{var files=Directory.GetFiles(path).Where(p=>Path.GetFileName(p)!="FONT-LICENSE-NOTICE.txt").ToArray();Require(files.Length==_files.Length,"Folder contains the complete unique font set.");foreach(var source in _files)Require(files.Any(p=>Path.GetFileName(p).Equals(Path.GetFileName(source.Path),StringComparison.OrdinalIgnoreCase)&&Hash(p)==Hash(source.Path)),"Collected font bytes equal the real resolved file.");});
    }
    private async Task VerifyZip(string path)
    {
        await Task.Run(()=>{using var zip=ZipFile.OpenRead(path);Require(zip.Entries.Count==_files.Length+1&&zip.GetEntry("FONT-LICENSE-NOTICE.txt") is not null,"ZIP contains fonts plus a rights notice.");foreach(var source in _files){var entry=zip.Entries.Single(e=>e.FullName.Equals(Path.GetFileName(source.Path),StringComparison.OrdinalIgnoreCase));using var stream=entry.Open();Require(Convert.ToHexString(SHA256.HashData(stream))==Hash(source.Path),"ZIP retains exact font bytes.");}});
    }
    private static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    private async Task Invoke(string id,object? parameter=null)=>Require(await model.Registry.InvokeAsync(id,new(model.ActiveDocumentId),parameter),"Font collection preparation failed: "+id);
    private static void Press(Control control,Key key)
    {
        if(control is ListBox list)control=list.ContainerFromIndex(Math.Max(0,list.SelectedIndex)) as Control??throw new InvalidOperationException("Realized row receives the font collector shortcut.");
        (TopLevel.GetTopLevel(control) as Window)?.Activate();Require(control.Focus()&&control.IsKeyboardFocusWithin,"Native control owns focus: "+control.Name);control.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=control,Key=key});
    }
    private static void Within(Control control,Window owner)
    {var p=control.TranslatePoint(default,owner);Require(p is {} point&&control.Bounds.Width>0&&control.Bounds.Height>0&&point.X>=-1&&point.Y>=-1&&point.X+control.Bounds.Width<=owner.ClientSize.Width+1&&point.Y+control.Bounds.Height<=owner.ClientSize.Height+1,"Font control fits its native dialog: "+control.Name);}
    private static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
}
