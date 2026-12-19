using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;

namespace DrainagePipeRouting.Core.Parsing;

/// <summary>
/// 剪力墙禁穿区：
/// 1) 端部：沿长轴从两端向内 200mm、全墙厚；
/// 2) 拐弯：相接/相交的两段剪力墙形成的转角，沿两肢各 200mm。
/// 仅作为"穿越剪力墙"的禁止位置，区域本身是剪力墙的子集。
/// </summary>
public static class ShearForbiddenZones
{
    public const double EndStripLengthMm = 200.0;
    private const double Eps = 1e-3;

    public static List<Polygon> Build(IReadOnlyList<WallRegion> shearWalls)
    {
        var zones = new List<Polygon>();
        foreach (var w in shearWalls)
        {
            var b = w.Polygon.Bounds;
            var lengthX = b.Width;
            var lengthY = b.Height;
            if (lengthX >= lengthY)
            {
                if (lengthX <= 2 * EndStripLengthMm + Eps)
                {
                    zones.Add(Polygon.Rectangle(b.MinX, b.MinY, b.MaxX, b.MaxY));
                }
                else
                {
                    zones.Add(Polygon.Rectangle(b.MinX, b.MinY, b.MinX + EndStripLengthMm, b.MaxY));
                    zones.Add(Polygon.Rectangle(b.MaxX - EndStripLengthMm, b.MinY, b.MaxX, b.MaxY));
                }
            }
            else
            {
                if (lengthY <= 2 * EndStripLengthMm + Eps)
                {
                    zones.Add(Polygon.Rectangle(b.MinX, b.MinY, b.MaxX, b.MaxY));
                }
                else
                {
                    zones.Add(Polygon.Rectangle(b.MinX, b.MinY, b.MaxX, b.MinY + EndStripLengthMm));
                    zones.Add(Polygon.Rectangle(b.MinX, b.MaxY - EndStripLengthMm, b.MaxX, b.MaxY));
                }
            }
        }

        // 拐弯：两段剪力墙矩形相接/相交
        for (int i = 0; i < shearWalls.Count; i++)
        {
            for (int j = i + 1; j < shearWalls.Count; j++)
            {
                var a = shearWalls[i].Polygon.Bounds;
                var b = shearWalls[j].Polygon.Bounds;
                if (!a.OverlapsOrTouches(b, Eps)) continue;

                double ox0 = Math.Max(a.MinX, b.MinX), ox1 = Math.Min(a.MaxX, b.MaxX);
                double oy0 = Math.Max(a.MinY, b.MinY), oy1 = Math.Min(a.MaxY, b.MaxY);
                double cx = (ox0 + ox1) / 2, cy = (oy0 + oy1) / 2;

                AddCornerStrip(zones, a, cx, cy);
                AddCornerStrip(zones, b, cx, cy);
            }
        }
        return zones;
    }

    private static void AddCornerStrip(List<Polygon> zones, Bounds b, double cx, double cy)
    {
        if (b.Width >= b.Height)
        {
            double axis = Math.Clamp(cx, b.MinX, b.MaxX);
            double x0 = Math.Max(b.MinX, axis - EndStripLengthMm);
            double x1 = Math.Min(b.MaxX, axis + EndStripLengthMm);
            if (x1 - x0 > Eps) zones.Add(Polygon.Rectangle(x0, b.MinY, x1, b.MaxY));
        }
        else
        {
            double axis = Math.Clamp(cy, b.MinY, b.MaxY);
            double y0 = Math.Max(b.MinY, axis - EndStripLengthMm);
            double y1 = Math.Min(b.MaxY, axis + EndStripLengthMm);
            if (y1 - y0 > Eps) zones.Add(Polygon.Rectangle(b.MinX, y0, b.MaxX, y1));
        }
    }
}
