using System.Globalization;
using System.Text;
using DrainagePipeRouting.Core.Geometry;

namespace DrainagePipeRouting.Core.Dxf;

public enum DxfEntityType
{
    LwPolyline,
    Line,
    Circle,
    Insert,
    Other,
}

public sealed class DxfEntity
{
    public DxfEntityType Type { get; set; }
    public string RawType { get; set; } = string.Empty;
    public string Layer { get; set; } = string.Empty;
    public List<PointD> Vertices { get; } = new();
    public bool Closed { get; set; }
    public PointD P1 { get; set; }
    public PointD P2 { get; set; }
    public double Radius { get; set; }
    public string BlockName { get; set; } = string.Empty;
    public override string ToString() => $"{Type}@{Layer}";
}

/// <summary>只解析 ENTITIES 段中关注的最小 DXF 子集（LWPOLYLINE / LINE / CIRCLE / INSERT）。</summary>
public static class DxfParser
{
    public static List<DxfEntity> ParseEntities(string path)
    {
        var lines = new List<string>();
        using (var reader = new StreamReader(path, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true))
        {
            string? line;
            while ((line = reader.ReadLine()) != null) lines.Add(line.TrimEnd('\r'));
        }

        var entities = new List<DxfEntity>();
        string section = string.Empty;
        bool inEntities = false;
        DxfEntity? cur = null;
        double? p1x = null, p1y = null, p2x = null, p2y = null;

        void Flush()
        {
            if (cur == null) return;
            if (cur.Type == DxfEntityType.Line)
            {
                cur.P1 = new PointD(p1x ?? 0, p1y ?? 0);
                cur.P2 = new PointD(p2x ?? 0, p2y ?? 0);
            }
            else if (cur.Type is DxfEntityType.Circle or DxfEntityType.Insert)
            {
                cur.P1 = new PointD(p1x ?? 0, p1y ?? 0);
            }
            entities.Add(cur);
            cur = null;
            p1x = p1y = p2x = p2y = null;
        }

        for (int i = 0; i + 1 < lines.Count; i += 2)
        {
            if (!int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int code))
                continue;
            string val = lines[i + 1].Trim();

            if (code == 0 && val == "SECTION")
            {
                if (i + 3 < lines.Count && int.TryParse(lines[i + 2].Trim(), out int c2) && c2 == 2)
                    section = lines[i + 3].Trim();
                inEntities = section.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase);
                i += 2;
                continue;
            }
            if (code == 0 && val == "ENDSEC")
            {
                Flush();
                section = string.Empty;
                inEntities = false;
                continue;
            }
            if (!inEntities) continue;

            if (code == 0)
            {
                Flush();
                cur = new DxfEntity
                {
                    RawType = val,
                    Type = val switch
                    {
                        "LWPOLYLINE" => DxfEntityType.LwPolyline,
                        "LINE" => DxfEntityType.Line,
                        "CIRCLE" => DxfEntityType.Circle,
                        "INSERT" => DxfEntityType.Insert,
                        _ => DxfEntityType.Other,
                    }
                };
                continue;
            }
            if (cur == null) continue;

            switch (code)
            {
                case 8:
                    cur.Layer = val;
                    break;
                case 70 when cur.Type == DxfEntityType.LwPolyline:
                    if (int.TryParse(val, out int flags)) cur.Closed = (flags & 1) == 1;
                    break;
                case 10:
                    if (cur.Type == DxfEntityType.LwPolyline) cur.Vertices.Add(new PointD(ParseDouble(val), 0));
                    else if (cur.Type == DxfEntityType.Line) p1x = ParseDouble(val);
                    else if (cur.Type is DxfEntityType.Circle or DxfEntityType.Insert) p1x = ParseDouble(val);
                    break;
                case 20:
                    if (cur.Type == DxfEntityType.LwPolyline && cur.Vertices.Count > 0)
                    {
                        var last = cur.Vertices[^1];
                        cur.Vertices[^1] = new PointD(last.X, ParseDouble(val));
                    }
                    else if (cur.Type == DxfEntityType.Line) p1y = ParseDouble(val);
                    else if (cur.Type is DxfEntityType.Circle or DxfEntityType.Insert) p1y = ParseDouble(val);
                    break;
                case 11 when cur.Type == DxfEntityType.Line:
                    p2x = ParseDouble(val);
                    break;
                case 21 when cur.Type == DxfEntityType.Line:
                    p2y = ParseDouble(val);
                    break;
                case 40 when cur.Type == DxfEntityType.Circle:
                    cur.Radius = ParseDouble(val);
                    break;
                case 2 when cur.Type == DxfEntityType.Insert:
                    cur.BlockName = val;
                    break;
            }
        }
        Flush();
        return entities;
    }

    private static double ParseDouble(string s) =>
        double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
}
