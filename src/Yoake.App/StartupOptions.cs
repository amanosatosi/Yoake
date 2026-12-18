using Yoake.Core.Settings;

namespace Yoake.App;

internal sealed class StartupOptions
{
    public string? VerificationReport { get; private set; }
    public string? VerificationMedia {get;private set;}
    public string? ProfileDirectory { get; private set; }
    public List<string> OpenPaths { get; } = [];
    public bool NewWindow {get;private set;}
    public Yoake.UI.ViewModels.OpenEmbeddedSubtitlesRequest? EmbeddedOpen {get;private set;}
    public string? OpenSubtitlePath => OpenPaths.FirstOrDefault();
    internal ExternalOpenBroker? OpenBroker { get; set; }
    private ApplicationPaths? _paths;
    public ApplicationPaths Paths => _paths ??= ApplicationPaths.ForCurrentProcess(ProfileDirectory);
    public string? DiagnosticsDirectory { get; private set; }
    public bool NonInteractive { get; private set; }
    public bool PreserveFixtureResolution { get; private set; }
    public bool ProfileStartupOnly { get; private set; }
    public bool FullUiAcceptance { get; private set; }
    internal sealed record VerificationPhase(string Name, long Deadline, int Seconds);
    private VerificationPhase? _acceptancePhase;
    public VerificationPhase? AcceptancePhase => Volatile.Read(ref _acceptancePhase);
    public void BeginAcceptancePhase(string name, int seconds) =>
        Volatile.Write(ref _acceptancePhase, new VerificationPhase(name, Environment.TickCount64 + seconds * 1000L, seconds));
    public bool AssistantsAcceptance { get; private set; }
    public bool OptionsAcceptance { get; private set; }
    public bool HotkeyAcceptance { get; private set; }
    public bool TimingAcceptance {get;private set;}
    public bool TimecodeAcceptance {get;private set;}
    public bool AudioDisplayAcceptance {get;private set;}
    public bool SelectionAcceptance {get;private set;}
    public bool AudioClipAcceptance {get;private set;}
    public bool AudioPlaybackAcceptance {get;private set;}
    public bool MediaOwnershipAcceptance {get;private set;}
    public bool VideoNavigationAcceptance {get;private set;}
    public bool VideoAcceptance {get;private set;}
    public bool VideoUtilitiesAcceptance {get;private set;}
    public bool VideoPresentationAcceptance {get;private set;}
    public bool OriginalAndPasteAcceptance {get;private set;}
    public bool RecoveryCapture {get;private set;}
    public bool RecoveryAcceptance {get;private set;}
    public bool AttachmentCapture {get;private set;}
    public bool AttachmentRecovery {get;private set;}
    public bool KaraokeAcceptance {get;private set;}
    public bool KaraokeRecovery {get;private set;}
    public bool ResampleAcceptance {get;private set;}
    public bool FontCollectorAcceptance {get;private set;}
    public bool AudioTimingAcceptance {get;private set;}
    public bool AutomationAppearanceAcceptance { get; private set; }
    public bool AutomationLoadingAcceptance { get; private set; }
    public bool StyleImportAndFoldingAcceptance { get; private set; }
    public bool LivePaintAcceptance { get; private set; }
    public bool IntelligentEditorAcceptance { get; private set; }
    public bool ContextHelpAcceptance { get; private set; }
    public bool YohaneAcceptance { get; private set; }
    public bool DrawingAcceptance { get; private set; }
    private int _verificationFinished;
    private int _startupVerified;
    public bool VerificationFinished => Volatile.Read(ref _verificationFinished) != 0;
    public bool StartupVerified => Volatile.Read(ref _startupVerified) != 0;

    public static StartupOptions Parse(string[] args)
    {
        var options = new StartupOptions { NonInteractive = args.Contains("--verify-ui-options") || args.Contains("--verify-ui-assistants") || args.Contains("--verify-editor") || args.Contains("--verify-ui-startup") || args.Contains("--verify-ui-acceptance") || args.Contains("--verify-ui-hotkeys") || args.Contains("--verify-ui-timing") || args.Contains("--verify-ui-timecodes") || args.Contains("--verify-ui-audio-display") || args.Contains("--verify-ui-selection") || args.Contains("--verify-ui-audio-clip") || args.Contains("--verify-ui-audio-playback") || args.Contains("--verify-ui-audio-timing") || args.Contains("--verify-ui-video") || args.Contains("--verify-ui-video-navigation") || args.Contains("--verify-ui-media-ownership") || args.Contains("--verify-ui-video-utilities") || args.Contains("--verify-ui-video-presentation") || args.Contains("--verify-ui-original-paste") || args.Contains("--verify-ui-recovery") || args.Contains("--verify-ui-recovery-capture") || args.Contains("--verify-ui-attachments-capture") || args.Contains("--verify-ui-attachments-recovery") || args.Contains("--verify-ui-karaoke") || args.Contains("--verify-ui-karaoke-recovery") || args.Contains("--verify-ui-resample") || args.Contains("--verify-ui-font-collector") };
        for (var i = 0; i < args.Length; i++)
        {
            if(args[i]=="--new-window"){options.NewWindow=true;continue;}
            if(args[i]=="--embedded-video")
            {
                if(i+2>=args.Length)throw new ArgumentException("--embedded-video requires a path and track number.");
                var video=Path.GetFullPath(args[++i]);var track=ulong.Parse(args[++i],System.Globalization.CultureInfo.InvariantCulture);
                options.EmbeddedOpen=new(video,track,!args.Contains("--embedded-no-media"));continue;
            }
            if (args[i] == "--open" && i + 1 < args.Length)
            {
                options.OpenPaths.Add(Path.GetFullPath(args[++i]));
                continue;
            }
            if (args[i] is not ("--verify-ui-assistants" or "--verify-ui-options" or "--verify-ui-startup" or "--verify-ui-acceptance" or "--verify-ui-hotkeys" or "--verify-ui-timing" or "--verify-ui-timecodes" or "--verify-ui-audio-display" or "--verify-ui-selection" or "--verify-ui-audio-clip" or "--verify-ui-audio-playback" or "--verify-ui-audio-timing" or "--verify-ui-video" or "--verify-ui-video-navigation" or "--verify-ui-media-ownership" or "--verify-ui-video-utilities" or "--verify-ui-video-presentation" or "--verify-ui-original-paste" or "--verify-ui-recovery" or "--verify-ui-recovery-capture" or "--verify-ui-attachments-capture" or "--verify-ui-attachments-recovery" or "--verify-ui-karaoke" or "--verify-ui-karaoke-recovery" or "--verify-ui-resample" or "--verify-ui-font-collector" or "--verify-ui-automation-appearance" or "--verify-ui-automation-loading" or "--verify-ui-style-import-folds" or "--verify-ui-live-paint" or "--verify-ui-intelligent-editor" or "--verify-ui-context-help" or "--verify-ui-yohane" or "--verify-ui-drawing" or "--profile-directory" or "--diagnostics-directory" or "--verification-media")) continue;
            var flag = args[i];
            if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i])) throw new ArgumentException($"{flag} requires a path.");
            var path = Path.GetFullPath(args[i]);
            switch (flag)
            {
                case "--verify-ui-assistants":options.VerificationReport=path;options.AssistantsAcceptance=true;break;
                case "--verify-ui-options":options.VerificationReport=path;options.OptionsAcceptance=true;break;
                case "--verify-ui-font-collector":options.VerificationReport=path;options.FontCollectorAcceptance=true;break;
                case "--verify-ui-resample":options.VerificationReport=path;options.ResampleAcceptance=true;break;
                case "--verify-ui-karaoke":options.VerificationReport=path;options.KaraokeAcceptance=true;break;
                case "--verify-ui-karaoke-recovery":options.VerificationReport=path;options.KaraokeRecovery=true;break;
                case "--verify-ui-attachments-capture":options.VerificationReport=path;options.AttachmentCapture=true;break;
                case "--verify-ui-attachments-recovery":options.VerificationReport=path;options.AttachmentRecovery=true;break;
                case "--verify-ui-recovery-capture":options.VerificationReport=path;options.RecoveryCapture=true;break;
                case "--verify-ui-recovery":options.VerificationReport=path;options.RecoveryAcceptance=true;break;
                case "--verification-media":options.VerificationMedia=path;break;
                case "--verify-ui-startup": options.VerificationReport = path; options.ProfileStartupOnly = true; break;
                case "--verify-ui-acceptance": options.VerificationReport = path; options.FullUiAcceptance = true; break;
                case "--verify-ui-hotkeys": options.VerificationReport=path; options.HotkeyAcceptance=true; break;
                case "--verify-ui-timing": options.VerificationReport=path;options.TimingAcceptance=true;break;
                case "--verify-ui-timecodes":options.VerificationReport=path;options.TimecodeAcceptance=true;break;
                case "--verify-ui-audio-display":options.VerificationReport=path;options.AudioDisplayAcceptance=true;break;
                case "--verify-ui-selection":options.VerificationReport=path;options.SelectionAcceptance=true;break;
                case "--verify-ui-audio-clip":options.VerificationReport=path;options.AudioClipAcceptance=true;break;
                case "--verify-ui-audio-playback":options.VerificationReport=path;options.AudioPlaybackAcceptance=true;break;
                case "--verify-ui-video-presentation":options.VerificationReport=path;options.VideoPresentationAcceptance=true;break;
                case "--verify-ui-original-paste":options.VerificationReport=path;options.OriginalAndPasteAcceptance=true;break;
                case "--verify-ui-video-utilities":options.VerificationReport=path;options.VideoUtilitiesAcceptance=true;break;
                case "--verify-ui-media-ownership":options.VerificationReport=path;options.MediaOwnershipAcceptance=true;break;
                case "--verify-ui-video-navigation":options.VerificationReport=path;options.VideoNavigationAcceptance=true;break;
                case "--verify-ui-video":options.VerificationReport=path;options.VideoAcceptance=true;break;
                case "--verify-ui-audio-timing":options.VerificationReport=path;options.AudioTimingAcceptance=true;break;
                case "--verify-ui-automation-appearance":
                    options.VerificationReport = path;
                    options.AutomationAppearanceAcceptance = true;
                    options.NonInteractive = true;
                    break;
                case "--verify-ui-automation-loading":
                    options.VerificationReport = path;
                    options.AutomationLoadingAcceptance = true;
                    options.NonInteractive = true;
                    break;
                case "--verify-ui-style-import-folds":
                    options.VerificationReport = path;
                    options.StyleImportAndFoldingAcceptance = true;
                    options.NonInteractive = true;
                    break;
                case "--verify-ui-intelligent-editor":
                    options.VerificationReport = path;
                    options.IntelligentEditorAcceptance = true;
                    options.NonInteractive = true;
                    break;
                case "--verify-ui-context-help":
                    options.VerificationReport = path;
                    options.ContextHelpAcceptance = true;
                    options.NonInteractive = true;
                    break;
                case "--verify-ui-drawing":
                    options.VerificationReport = path;
                    options.DrawingAcceptance = true;
                    options.NonInteractive = true;
                    break;
                case "--verify-ui-yohane":
                    options.VerificationReport = path;
                    options.YohaneAcceptance = true;
                    options.NonInteractive = true;
                    break;
                case "--verify-ui-live-paint":
                    options.VerificationReport = path;
                    options.LivePaintAcceptance = true;
                    options.NonInteractive = true;
                    break;
                case "--profile-directory": options.ProfileDirectory = path; break;
                case "--diagnostics-directory": options.DiagnosticsDirectory = path; break;
            }
        }
        options.PreserveFixtureResolution = options.VerificationReport is not null && options.ProfileDirectory is not null &&
            args.Contains("--verify-preserve-fixture-resolution", StringComparer.Ordinal);
        return options;
    }

    public bool MarkStartupVerified() => Interlocked.Exchange(ref _startupVerified, 1) == 0;

    public void FinishVerification(string report)
    {
        if (VerificationReport is null || Interlocked.Exchange(ref _verificationFinished, 1) != 0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(VerificationReport)!);
        File.WriteAllText(VerificationReport, report);
    }
}
