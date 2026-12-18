using System.Globalization;
using System.Text;

namespace Yoake.Core.Media;

public enum MotionCleanup { None, TinyJitter, Spikes, Linear }

public static class MotionHandoff
{
    public static int Target(int current, int requested, IEnumerable<int> marks)
        => requested > current ? marks.Where(f => f > current && f < requested).DefaultIfEmpty(requested).Min()
            : marks.Where(f => f < current && f > requested).DefaultIfEmpty(requested).Max();

    // The raw marker may jump to another feature at the shared anchor.
    // Accumulated output must not jump with it.
    public static TrackingPoint Stitch(TrackingPoint raw, TrackingPoint rawAnchor, TrackingPoint accumulated)
        => raw with { X = accumulated.X + raw.X - rawAnchor.X, Y = accumulated.Y + raw.Y - rawAnchor.Y,
            Scale = accumulated.Scale * raw.Scale / rawAnchor.Scale,
            Rotation = accumulated.Rotation + Math.IEEERemainder(raw.Rotation - rawAnchor.Rotation, 360) };

    public static TrackingPoint[] Clean(IReadOnlyList<TrackingPoint> input, IEnumerable<int> marks,
        MotionCleanup mode, double threshold)
    {
        var result = input.ToArray();
        if (result.Length < 2 || mode == MotionCleanup.None) return result;
        var locked = marks.ToHashSet(); locked.Add(result[0].Frame); locked.Add(result[^1].Frame);
        double Distance(TrackingPoint a, TrackingPoint b) => Math.Sqrt(Math.Pow(a.X-b.X,2)+Math.Pow(a.Y-b.Y,2));
        TrackingPoint Between(TrackingPoint a, TrackingPoint b, TrackingPoint p)
        {
            var t = (p.Frame-a.Frame)/(double)(b.Frame-a.Frame);
            return p with { X=a.X+(b.X-a.X)*t, Y=a.Y+(b.Y-a.Y)*t,
                Scale=a.Scale+(b.Scale-a.Scale)*t, Rotation=a.Rotation+Math.IEEERemainder(b.Rotation-a.Rotation,360)*t };
        }
        if (mode == MotionCleanup.Linear)
        {
            int first=0;
            for(int i=1;i<result.Length;i++)
            {
                if(result[i].Frame!=result[i-1].Frame+1){first=i;continue;}
                if(!locked.Contains(result[i].Frame))continue;
                for(int j=first+1;j<i;j++)result[j]=Between(result[first],result[i],result[j]);
                first=i;
            }
        }
        else for(int i=1;i<result.Length-1;i++)
        {
            var p=input[i]; if(locked.Contains(p.Frame)||p.Frame!=input[i-1].Frame+1||input[i+1].Frame!=p.Frame+1)continue;
            var a=mode==MotionCleanup.TinyJitter?result[i-1]:input[i-1]; var b=input[i+1];
            var expected=mode==MotionCleanup.TinyJitter?a:Between(a,b,p);
            bool Change(double x,double y,double z,double e,double limit)=>mode==MotionCleanup.TinyJitter
                ? Math.Abs(x-y)<limit : Math.Abs(x-e)>limit&&Math.Abs(x-y)>limit&&Math.Abs(x-z)>limit;
            if(mode==MotionCleanup.TinyJitter?Distance(p,a)<threshold:Distance(p,expected)>threshold&&Distance(p,a)>threshold&&Distance(p,b)>threshold)
                result[i]=p with {X=expected.X,Y=expected.Y};
            if(Change(p.Scale,a.Scale,b.Scale,expected.Scale,threshold*.01))result[i]=result[i] with {Scale=expected.Scale};
            if(Change(p.Rotation,a.Rotation,b.Rotation,expected.Rotation,threshold))result[i]=result[i] with {Rotation=expected.Rotation};
        }
        return result;
    }

    public static string Export(IReadOnlyList<TrackingPoint> points,int first,int width,int height,double fps)
    {
        if(points.Count==0)throw new InvalidOperationException("No motion data to export.");
        var b=new StringBuilder();
        void Line(string text="")=>b.Append(text).Append("\r\n");
        string F(double n)=>n.ToString("0.000",CultureInfo.InvariantCulture);
        Line("Adobe After Effects 6.0 Keyframe Data");Line();
        Line("\tUnits Per Second\t"+F(fps));Line("\tSource Width\t"+width);Line("\tSource Height\t"+height);
        Line("\tSource Pixel Aspect Ratio\t1");Line("\tComp Pixel Aspect Ratio\t1");Line();
        foreach(var section in new[]{"Anchor Point","Position","Scale","Rotation"})
        {
            Line(section);Line(section=="Rotation"?"\tFrame\tDegrees":section=="Scale"?"\tFrame\tX percent\tY percent\tZ percent":"\tFrame\tX pixels\tY pixels\tZ pixels");
            foreach(var p in points)
                Line("\t"+(p.Frame-first+1)+"\t"+(section=="Rotation"?F(p.Rotation):section=="Scale"?F(p.Scale*100)+"\t"+F(p.Scale*100)+"\t100":F(p.X)+"\t"+F(p.Y)+"\t0"));
            Line();
        }
        Line("End of Keyframe Data");return b.ToString();
    }
}
