using DrainagePipeRouting.Core.Geometry;

namespace DrainagePipeRouting.Core.Cost;

public static class HeadingUtil
{
    /// <summary>返回 8 方向编号：0=E,1=NE,2=N,3=NW,4=W,5=SW,6=S,7=SE；超差返回 -1。</summary>
    public static int HeadingOf(PointD delta, double angleToleranceDeg = 0.5)
    {
        if (delta.Length < 1e-9) return -1;
        double ang = Math.Atan2(delta.Y, delta.X) * 180.0 / Math.PI;
        if (ang < 0) ang += 360.0;
        int idx = (int)Math.Round(ang / 45.0) % 8;
        double target = idx * 45.0;
        double d = Math.Abs(ang - target);
        if (d > 180) d = 360 - d;
        return d <= angleToleranceDeg ? idx : -1;
    }

    /// <summary>两个方向编号的最小夹角单位数（0..4，每单位 45°）。</summary>
    public static int DiffUnits(int h1, int h2)
    {
        int d = Math.Abs(h1 - h2) % 8;
        return Math.Min(d, 8 - d);
    }

    public static double AngleDeg(int diffUnits) => diffUnits * 45.0;
}
