namespace Yoake.Core.Audio;

/// <summary>Virtual, seekable 150-minute debug audio. No decoded PCM buffer is retained.</summary>
public static class SyntheticAudio
{
    public const int SampleRate=44100;
    public const int DurationSeconds=150*60;
    public const long SampleCount=(long)SampleRate*DurationSeconds;
    public const float NoiseAmplitude=5000f/32768f;
    public const string BlankSource="dummy-audio:silence?sr=44100&bd=16&ch=1&ln=396900000";
    public const string NoiseSource="dummy-audio:noise?sr=44100&bd=16&ch=1&ln=396900000";
    public static bool TryParse(string? source,out bool noise)
    {
        noise=string.Equals(source,NoiseSource,StringComparison.Ordinal);
        return noise||string.Equals(source,BlankSource,StringComparison.Ordinal);
    }
    public static float[] Read(bool noise,long start,int count)
    {
        if(count<0)throw new ArgumentOutOfRangeException(nameof(count));
        start=Math.Clamp(start,0,SampleCount);
        count=(int)Math.Min(count,SampleCount-start);
        var samples=new float[count];
        if(!noise)return samples;
        // Counter-based mixer: overlap is identical regardless of read block size.
        for(var i=0;i<count;i++)
        {
            ulong x=unchecked((ulong)(start+i)+0x9e3779b97f4a7c15UL);
            x=unchecked((x^(x>>30))*0xbf58476d1ce4e5b9UL);
            x=unchecked((x^(x>>27))*0x94d049bb133111ebUL);
            x^=x>>31;
            samples[i]=((int)(x%10001)-5000)/32768f;
        }
        return samples;
    }
}
