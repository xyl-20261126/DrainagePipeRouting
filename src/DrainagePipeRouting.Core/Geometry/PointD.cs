using System.Globalization;

namespace DrainagePipeRouting.Core.Geometry;

public readonly struct PointD : IEquatable<PointD>
{
    public double X { get; }
    public double Y { get; }

    public PointD(double x, double y)
    {
        X = x;
        Y = y;
    }

    public static PointD operator +(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);
    public static PointD operator -(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);
    public static PointD operator *(PointD a, double k) => new(a.X * k, a.Y * k);
    public static PointD operator /(PointD a, double k) => new(a.X / k, a.Y / k);

    public double Length => Math.Sqrt(X * X + Y * Y);

    public static double Dist(PointD a, PointD b) => Math.Sqrt(Dist2(a, b));

    public static double Dist2(PointD a, PointD b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    public static double Dot(PointD a, PointD b) => a.X * b.X + a.Y * b.Y;
    public static double Cross(PointD a, PointD b) => a.X * b.Y - a.Y * b.X;

    public PointD Lerp(PointD to, double t) => new(X + (to.X - X) * t, Y + (to.Y - Y) * t);

    public bool Equals(PointD other) => Math.Abs(X - other.X) < 1e-9 && Math.Abs(Y - other.Y) < 1e-9;
    public override bool Equals(object? obj) => obj is PointD p && Equals(p);
    public override int GetHashCode() => HashCode.Combine(Math.Round(X, 6), Math.Round(Y, 6));
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"({X:F2},{Y:F2})");
}

public readonly record struct Bounds(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public PointD Center => new((MinX + MaxX) / 2, (MinY + MaxY) / 2);

    public bool OverlapsOrTouches(Bounds o, double eps = 1e-6) =>
        MinX <= o.MaxX + eps && MaxX >= o.MinX - eps && MinY <= o.MaxY + eps && MaxY >= o.MinY - eps;
}
