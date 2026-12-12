using Yoake.Core.Settings;

namespace Yoake.Core.Subtitles;

// Resolution-open decisions are independent of decoder, display scaling and
// document mutation. Reference: Aegisub v3.2.2, dialog_video_properties.cpp.
public enum VideoScriptResolutionAction { Keep, Initialize, Ask, Set, Resample }

public static class VideoScriptResolution
{
    public static bool AspectChanged((int Width,int Height) script,(int Width,int Height) video) =>
        Math.Abs((double)script.Width * video.Height / ((double)script.Height * video.Width) - 1) > .01;

    public static VideoScriptResolutionAction Decide(int width,int height,(int Width,int Height) video,
        bool dummy,ScriptResolutionMismatchMode policy)
    {
        if(video.Width<=0||video.Height<=0)return VideoScriptResolutionAction.Keep;
        if(width<=0&&height<=0)return VideoScriptResolutionAction.Initialize;
        if(dummy||policy==ScriptResolutionMismatchMode.Never)return VideoScriptResolutionAction.Keep;
        // Use explicit headers for the multiple exemption. Incomplete headers
        // have no complete explicit coordinate system; infer only for resampling.
        if(width>0&&height>0&&width%video.Width==0&&height%video.Height==0)
            return VideoScriptResolutionAction.Keep;
        return policy switch
        {
            ScriptResolutionMismatchMode.Set=>VideoScriptResolutionAction.Set,
            ScriptResolutionMismatchMode.Resample when !AspectChanged(
                ResampleGeometry.ReadResolution(width.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    height.ToString(System.Globalization.CultureInfo.InvariantCulture)),video)=>VideoScriptResolutionAction.Resample,
            ScriptResolutionMismatchMode.Ask or ScriptResolutionMismatchMode.Resample=>VideoScriptResolutionAction.Ask,
            _=>VideoScriptResolutionAction.Keep
        };
    }
}
