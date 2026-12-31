// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;
using XEngine.Vector.Spatial;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>
/// An <see cref="IStableOrigamiIcon"/> that renders a multi-layer vector icon from an embedded,
/// role-tagged SVG source. The geometry lives in <c>Resources/Icons/svg/**.svg</c>; each shape
/// carries a <c>data-role</c> attribute and the icon paints those roles through the theme's
/// style-B duotone map, so one source recolours for Dark/Light without new art:
///
/// <list type="bullet">
///   <item><c>a</c> — primary body: the accent darkened (duotone ground)</item>
///   <item><c>b</c>, <c>xtop</c>, <c>sh</c>, <c>x</c>, <c>s</c> — secondary body / top face /
///   shading / accent solid / dot: the accent lightened</item>
///   <item><c>xl</c> — accent line: lightened stroke</item>
///   <item><c>o</c> — detail line knocked out in the panel colour (stroke)</item>
///   <item><c>k</c> — knockout: filled with the panel colour</item>
/// </list>
///
/// Sources whose root carries <c>data-hue="ink"</c> are monochrome glyphs: every shape paints
/// with the colour the caller passes (toolbar chrome), with knockouts still in the panel colour.
///
/// The geometry is flattened once at parse time into per-layer ring and centre-line lists (grid
/// units) and drawn with vertex colours only — no brush texture, so the fill colour is exact on
/// every backend. Star-shaped fills use the canvas fringe fill and strokes the canvas polyline
/// mesher (both pooled); the tessellated complex fill is reserved for fills that are not
/// star-shaped, because that tessellation allocates and costs time per vertex on every draw.
/// </summary>
public sealed class EditorVectorIcon : IStableOrigamiIcon
{
    private const string ResourcePrefix = "XEngine.Editor.Resources.Icons.svg.";

    private const string DataHueInk = "ink";

    // Keyed by name AND accent: the duotone tones are baked in when the source is parsed, so the
    // same stem requested with another accent is a different icon.
    private static readonly Dictionary<(string Name, Color Accent), EditorVectorIcon?> Cache = new();
    private static readonly Color32 Black = new(0, 0, 0, 255);
    private static readonly Color32 White = new(255, 255, 255, 255);
    private static readonly Color32 DarkPanel = new(50, 50, 50, 255);
    private static readonly Color32 LightPanel = new(211, 211, 211, 255);

    // Geometry flattened once after parsing, one list per paint layer, in document order.
    // Fan fills and strokes are drawn through the canvas's pooled paths; only non-fan fills
    // tessellate at draw time.
    private readonly List<FillPoly> _darkFill = new();
    private readonly List<FillPoly> _lightFill = new();
    private readonly List<StrokePoly> _accentLines = new();
    private readonly List<FillPoly> _knockoutFills = new();
    private readonly List<StrokePoly> _knockoutLines = new();
    private readonly float _viewWidth;
    private readonly float _viewHeight;
    private readonly bool _monochrome;
    private readonly Color _accent;

    private Color32 accentTone() => new(_accent.R, _accent.G, _accent.B, 255);

    public object? PaintDependency => null;

    private EditorVectorIcon(float viewWidth, float viewHeight, bool monochrome, Color accent)
    {
        _viewWidth = viewWidth > 0f ? viewWidth : 16f;
        _viewHeight = viewHeight > 0f ? viewHeight : 16f;
        _monochrome = monochrome;
        _accent = accent;
    }

    /// <summary>Loads an embedded vector icon source by resource-relative name (e.g.
    /// <c>"Types.Material"</c>) tinted with <paramref name="accent"/>, or null when absent.</summary>
    public static IOrigamiIcon? TryLoad(string name, Color accent)
    {
        if (string.IsNullOrEmpty(name)) return null;

        return EditorRasterIcon.TryLoad(name) ?? (IOrigamiIcon?)TryLoadVector(name, accent);
    }

    /// <summary>Read the fallback geometry independently of the primary artwork.</summary>
    internal static EditorVectorIcon? TryLoadVector(string name, Color accent)
    {
        var key = (name, accent);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        EditorVectorIcon? icon = null;
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream(ResourcePrefix + name + ".svg");
            if (stream != null)
                icon = Parse(stream, accent);
        }
        catch
        {
            icon = null;
        }

        Cache[key] = icon;
        return icon;
    }

    /// <summary>Parses a role-tagged SVG document from a stream.</summary>
    public static EditorVectorIcon Parse(Stream stream, Color accent)
    {
        var document = new XmlDocument();
        document.Load(stream);
        if (document.DocumentElement == null
            || !document.DocumentElement.Name.Equals("svg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid SVG document: missing root <svg> element.");

        XmlElement xmlRoot = document.DocumentElement;
        SvgElement root = ParseElement(xmlRoot, 0, SvgPaintContext.Root)
            ?? throw new InvalidOperationException("Invalid SVG document: no drawable elements.");

        float viewWidth = 16f, viewHeight = 16f;
        string? viewBox = xmlRoot.Attributes["viewBox"]?.Value;
        if (!string.IsNullOrEmpty(viewBox))
        {
            string[] parts = viewBox.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 && float.TryParse(parts[2], out var w) && float.TryParse(parts[3], out var h))
            { viewWidth = w; viewHeight = h; }
        }

        string? hue = xmlRoot.Attributes["data-hue"]?.Value;
        var icon = new EditorVectorIcon(viewWidth, viewHeight,
            monochrome: hue != null && hue.Equals(DataHueInk, StringComparison.OrdinalIgnoreCase), accent);
        icon.CollectElement(root);
        return icon;
    }

    /// <summary>Builds one Quill element from an XML element, mirroring SVGParser's factory
    /// (attribute copy + Parse + recursive children) against the public element classes.</summary>
    private static SvgElement? ParseElement(XmlElement xml, int depth, SvgPaintContext inherited)
    {
        if (!Enum.TryParse<SvgElement.TagType>(xml.Name, true, out var tag))
            return null;

        SvgElement element = tag switch
        {
            SvgElement.TagType.path => new SvgPathElement(),
            SvgElement.TagType.circle => new SvgCircleElement(),
            SvgElement.TagType.rect => new SvgRectElement(),
            SvgElement.TagType.line => new SvgLineElement(),
            SvgElement.TagType.polyline => new SvgPolylineElement(),
            SvgElement.TagType.polygon => new SvgPolygonElement(),
            SvgElement.TagType.ellipse => new SvgEllipseElement(),
            _ => new SvgElement(),
        };
        element.depth = depth;
        element.tag = tag;

        foreach (XmlAttribute attribute in xml.Attributes)
            element.Attributes[attribute.Name] = attribute.Value;

        element.Parse(inherited);

        SvgPaintContext childContext = element.GetPaintContext();
        foreach (XmlNode node in xml.ChildNodes)
            if (node.NodeType == XmlNodeType.Element)
            {
                var child = ParseElement((XmlElement)node, depth + 1, childContext);
                if (child != null) element.Children.Add(child);
            }

        return element;
    }

    /// <summary>Route every parsed shape into its paint layer by role. Document (pre-)order is
    /// preserved inside each layer so overlapping shapes layer the way the SVG lists them.</summary>
    private void CollectElement(SvgElement root)
    {
        CollectShape(root);
        if (_viewWidth != 16f || _viewHeight != 16f)
        {
            float factor = 16f / MathF.Max(_viewWidth, _viewHeight);
            RescaleStrokes(_accentLines, factor);
            RescaleStrokes(_knockoutLines, factor);
        }
    }

    private void CollectShape(SvgElement element)
    {
        if (element.tag != SvgElement.TagType.svg)
        {
            string role = element.Attributes.TryGetValue("data-role", out var r) ? r : "";
            switch (role)
            {
                case "a":
                    CollectFill(element, _darkFill);
                    break;
                case "b":
                case "xtop":
                case "sh":
                case "x":
                case "s":
                    CollectFill(element, _lightFill);
                    break;
                case "xl":
                    CollectStroke(element, 1.5f, _accentLines);
                    break;
                case "o":
                    CollectStroke(element, 1f, _knockoutLines);
                    break;
                case "k":
                    CollectFill(element, _knockoutFills);
                    break;
            }
        }

        foreach (SvgElement child in element.Children)
            CollectShape(child);
    }

    private static void RescaleStrokes(List<StrokePoly> strokes, float factor)
    {
        for (int i = 0; i < strokes.Count; i++)
            strokes[i] = strokes[i].WithWidth(strokes[i].Width * factor);
    }

    /// <summary>Draws the icon. Fills are solid fans or cached convex parts plus one anti-aliased
    /// outline stroke per tone, and strokes go through the canvas's pooled polyline mesher, so a
    /// warm draw costs no tessellation; only a fill that is not a simple polygon falls back to the
    /// tessellated complex fill. Colours are vertex colours only — no brush texture, so they are
    /// exact on every backend.</summary>
    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        if (_darkFill.Count == 0 && _lightFill.Count == 0 && _accentLines.Count == 0
            && _knockoutFills.Count == 0 && _knockoutLines.Count == 0) return;
        float width = (float)rect.Size.X, height = (float)rect.Size.Y;
        if (width <= 0f || height <= 0f || !IsFinite(width) || !IsFinite(height)) return;

        bool lightTheme = EditorTheme.IsLight;
        Color32 panel = lightTheme ? LightPanel : DarkPanel;
        var accent = accentTone();
        float alpha = color.A / 255f;
        // Monochrome sources take the caller colour (toolbar ink, or the theme accent for active
        // states) for their fills and their lines; duotone sources keep their own accent and only
        // follow the caller's alpha.
        Color32 dark = _monochrome ? new Color32(color.R, color.G, color.B, color.A) : WithAlpha(Mix(accent, Black, 0.34f), alpha);
        Color32 light = _monochrome ? dark : WithAlpha(Mix(accent, White, 0.42f), alpha);
        panel = WithAlpha(panel, alpha);

        canvas.SaveState();
        canvas.SetSolidity(WindingMode.NonZero);
        canvas.TransformBy(Transform2D.CreateTranslation((float)rect.Min.X, (float)rect.Min.Y));
        canvas.TransformBy(Transform2D.CreateScale(width / _viewWidth, height / _viewHeight));
        // Stroke widths are authored in grid units: scale them with the icon, not with the canvas.
        canvas.SetStrokeScale(MathF.Min(width / _viewWidth, height / _viewHeight));
        canvas.SetStrokeJoint(JointStyle.Round);
        canvas.SetStrokeCap(EndCapStyle.Round);

        FillTone(canvas, _darkFill, dark);
        FillTone(canvas, _lightFill, light);
        StrokeTone(canvas, _accentLines, light);
        FillTone(canvas, _knockoutFills, panel);
        StrokeTone(canvas, _knockoutLines, _monochrome ? dark : panel);

        canvas.RestoreState();
    }

    /// <summary>Paints one fill tone in three steps: every star-shaped fan and every part of a
    /// decomposed ring solid and without a fringe (so shared edges inside a ring and overlapping
    /// rings of the same tone cannot show seams), the rings that are not simple polygons through
    /// the tessellated complex fill, and finally one anti-aliased outline stroke around every ring
    /// for the smooth edge.</summary>
    private static void FillTone(Canvas canvas, List<FillPoly> polygons, Color32 tone)
    {
        if (polygons.Count == 0) return;
        canvas.SetFillColor(tone);

        bool antiAlias = canvas.AntiAlias;
        canvas.SetAntiAlias(false);
        canvas.BeginPath();
        for (int i = 0; i < polygons.Count; i++)
        {
            var fill = polygons[i];
            if (fill.Fan)
            {
                AppendRing(canvas, fill.Ring, close: true);
            }
            else if (fill.Parts != null)
            {
                for (int p = 0; p < fill.Parts.Length; p++)
                    AppendRing(canvas, fill.Parts[p], close: true);
            }
        }
        canvas.Fill();
        canvas.SetAntiAlias(antiAlias);

        for (int i = 0; i < polygons.Count; i++)
        {
            var fill = polygons[i];
            if (fill.Fan || fill.Parts != null) continue;
            canvas.BeginPath();
            AppendRing(canvas, fill.Ring, close: true);
            canvas.FillComplexAA();
        }

        // The outline only supplies the anti-aliased edge. A stroke of up to 1 unit is a
        // hairline whose coverage falls off over 1 unit on each side, so half a unit puts as much
        // coverage outside the ring as a 0.5-unit ramp would: the icon keeps its authored size.
        canvas.SetStrokeColor(tone);
        canvas.SetStrokeWidth(0.5f);
        canvas.BeginPath();
        for (int i = 0; i < polygons.Count; i++)
        {
            var fill = polygons[i];
            if (fill.Fan || fill.Parts != null)
                AppendRing(canvas, fill.Ring, close: true);
        }
        canvas.Stroke();
    }

    /// <summary>Strokes every polyline of the layer in one canvas stroke (pooled mesher).</summary>
    private static void StrokeTone(Canvas canvas, List<StrokePoly> strokes, Color32 tone)
    {
        if (strokes.Count == 0) return;
        canvas.SetStrokeColor(tone);
        canvas.SetStrokeWidth(strokes[0].Width);
        canvas.BeginPath();
        for (int i = 0; i < strokes.Count; i++)
            AppendRing(canvas, strokes[i].Points, strokes[i].Closed);
        canvas.Stroke();
    }

    private static void AppendRing(Canvas canvas, (float x, float y)[] points, bool close)
    {
        canvas.MoveTo(points[0].x, points[0].y);
        for (int i = 1; i < points.Length; i++)
            canvas.LineTo(points[i].x, points[i].y);
        if (close) canvas.ClosePath();
    }

    private static void CollectFill(SvgElement element, List<FillPoly> target)
    {
        foreach (var points in FlattenFill(element))
        {
            if (points.Length < 3) continue;
            if (IsFanFromCentroid(points))
            {
                target.Add(new FillPoly(points, Fan: true, Parts: null));
                continue;
            }

            // Not star-shaped: one entry per simple piece of its cached convex decomposition, or a
            // single tessellated entry when the ring is not a simple polygon.
            var pieces = Decompose(points);
            if (pieces == null)
            {
                target.Add(new FillPoly(points, Fan: false, Parts: null));
                continue;
            }

            for (int i = 0; i < pieces.Count; i++)
                target.Add(new FillPoly(pieces[i].Ring, Fan: false, Parts: pieces[i].Parts));
        }
    }

    /// <summary>Flattens a filled shape into rings (grid units).</summary>
    private static List<(float x, float y)[]> FlattenFill(SvgElement element)
    {
        var target = new List<(float x, float y)[]>();
        switch (element)
        {
            case SvgCircleElement circle:
                target.Add(CirclePolygon(circle.cx, circle.cy, circle.r));
                break;
            case SvgEllipseElement ellipse:
                target.Add(EllipsePolygon(ellipse.cx, ellipse.cy, ellipse.rx, ellipse.ry));
                break;
            case SvgRectElement rect:
                target.Add(RectPolygon(rect));
                break;
            case SvgPolygonElement polygon:
                target.Add(ToSamples(polygon.points));
                break;
            default:
                if (element is SvgPathElement path && path.drawCommands is { Length: > 0 })
                    foreach (var poly in FlattenPath(path.drawCommands))
                        target.Add(poly.points);
                break;
        }

        return target;
    }

    /// <summary>Collects the centre lines of a stroked shape. The canvas mesher builds the
    /// outline with round joins, so a stroke costs its own vertices, not a ring per segment.</summary>
    private static void CollectStroke(SvgElement element, float width, List<StrokePoly> target)
    {
        switch (element)
        {
            case SvgCircleElement circle:
                target.Add(new StrokePoly(CirclePolygon(circle.cx, circle.cy, circle.r), true, width));
                break;
            case SvgEllipseElement ellipse:
                target.Add(new StrokePoly(EllipsePolygon(ellipse.cx, ellipse.cy, ellipse.rx, ellipse.ry), true, width));
                break;
            case SvgRectElement rect:
                target.Add(new StrokePoly(RectPolygon(rect), true, width));
                break;
            case SvgPolygonElement polygon:
                target.Add(new StrokePoly(ToSamples(polygon.points), true, width));
                break;
            case SvgPolylineElement polyline:
                target.Add(new StrokePoly(ToSamples(polyline.points), false, width));
                break;
            case SvgLineElement line:
                target.Add(new StrokePoly([(line.x1, line.y1), (line.x2, line.y2)], false, width));
                break;
            default:
                if (element is SvgPathElement path && path.drawCommands is { Length: > 0 })
                    foreach (var poly in FlattenPath(path.drawCommands))
                        target.Add(new StrokePoly(poly.points, poly.closed, width));
                break;
        }
    }

    /// <summary>
    /// True when the ring can be fanned from its centroid: the centroid lies on the interior side
    /// of every edge (it is in the polygon's kernel), which is exactly the condition for a
    /// centroid fan to cover a simple polygon without gaps or overlaps.
    /// </summary>
    private static bool IsFanFromCentroid((float x, float y)[] points)
    {
        int n = points.Length;
        while (n >= 2 && MathF.Abs(points[0].x - points[n - 1].x) < 1e-5f && MathF.Abs(points[0].y - points[n - 1].y) < 1e-5f)
            n--;
        if (n < 3) return false;

        float cx = 0f, cy = 0f, twiceArea = 0f;
        for (int i = 0; i < n; i++)
        {
            cx += points[i].x; cy += points[i].y;
            int next = (i + 1) % n;
            twiceArea += points[i].x * points[next].y - points[next].x * points[i].y;
        }
        if (MathF.Abs(twiceArea) < 1e-5f) return false;
        cx /= n; cy /= n;

        float winding = twiceArea > 0f ? 1f : -1f;
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            float cross = (points[i].x - cx) * (points[next].y - cy) - (points[i].y - cy) * (points[next].x - cx);
            if (cross * winding < -1e-4f) return false;
        }
        return true;
    }

    private static (float x, float y)[] RectPolygon(SvgRectElement rect)
        => RectPolygon(rect.pos.X, rect.pos.Y, rect.size.X, rect.size.Y, rect.radius.X);

    private static (float x, float y)[] RectPolygon(float x, float y, float w, float h, float radius)
    {
        radius = Math.Clamp(radius, 0f, MathF.Min(w, h) * 0.5f);
        if (radius <= 0.01f)
            return [(x, y), (x + w, y), (x + w, y + h), (x, y + h)];

        var points = new List<(float x, float y)>(24);
        AddCornerArc(points, x + radius, y + radius, radius, 180f, 270f);
        AddCornerArc(points, x + w - radius, y + radius, radius, 270f, 360f);
        AddCornerArc(points, x + w - radius, y + h - radius, radius, 0f, 90f);
        AddCornerArc(points, x + radius, y + h - radius, radius, 90f, 180f);
        return points.ToArray();
    }

    private static void AddCornerArc(List<(float x, float y)> points, float cx, float cy, float radius,
        float startDeg, float endDeg)
    {
        const int steps = 5;
        for (int i = 0; i <= steps; i++)
        {
            float angle = (startDeg + (endDeg - startDeg) * i / steps) * MathF.PI / 180f;
            points.Add((cx + radius * MathF.Cos(angle), cy + radius * MathF.Sin(angle)));
        }
    }

    private static (float x, float y)[] CirclePolygon(float cx, float cy, float r)
    {
        const int segments = 20;
        var points = new (float x, float y)[segments];
        for (int i = 0; i < segments; i++)
        {
            float angle = 2f * MathF.PI * i / segments;
            points[i] = (cx + r * MathF.Cos(angle), cy + r * MathF.Sin(angle));
        }
        return points;
    }

    private static (float x, float y)[] EllipsePolygon(float cx, float cy, float rx, float ry)
    {
        const int segments = 20;
        var points = new (float x, float y)[segments];
        for (int i = 0; i < segments; i++)
        {
            float angle = 2f * MathF.PI * i / segments;
            points[i] = (cx + rx * MathF.Cos(angle), cy + ry * MathF.Sin(angle));
        }
        return points;
    }

    private static (float x, float y)[] ToSamples(Float2[] points)
    {
        var result = new (float x, float y)[points.Length];
        for (int i = 0; i < points.Length; i++)
            result[i] = (points[i].X, points[i].Y);
        return result;
    }

    /// <summary>Diagnostic: how many fills of this icon still take the tessellated complex path at
    /// draw time (rings that are not simple polygons). Zero is the norm.</summary>
    internal int ComplexFillCount
    {
        get
        {
            int count = 0;
            CountComplex(_darkFill, ref count);
            CountComplex(_lightFill, ref count);
            CountComplex(_knockoutFills, ref count);
            return count;
        }
    }

    private static void CountComplex(List<FillPoly> polygons, ref int count)
    {
        for (int i = 0; i < polygons.Count; i++)
            if (!polygons[i].Fan && polygons[i].Parts == null) count++;
    }

    /// <summary>
    /// Convex decomposition of a ring: pinched rings (a vertex visited twice, as in arrow heads)
    /// are split there into simple rings, each simple ring is triangulated by ear clipping and
    /// then greedy-merged with neighbours whose union stays convex so the parts stay few. Returns
    /// null when the ring is not a simple polygon; such rings keep the tessellated path. Runs
    /// once, at parse time.
    /// </summary>
    private static List<Decomposed>? Decompose((float x, float y)[] ring)
    {
        var clean = new List<(float x, float y)>(ring.Length);
        for (int i = 0; i < ring.Length; i++)
        {
            if (clean.Count > 0 && Dist2(ring[i], clean[^1]) < 1e-8f) continue;
            clean.Add(ring[i]);
        }
        while (clean.Count > 1 && Dist2(clean[0], clean[^1]) < 1e-8f) clean.RemoveAt(clean.Count - 1);

        // A vertex visited twice pinches the ring: decompose the two simple rings it bounds.
        for (int i = 0; i < clean.Count; i++)
        {
            for (int j = i + 2; j < clean.Count; j++)
            {
                if (i == 0 && j == clean.Count - 1) break; // the first and the last vertex are neighbours
                if (Dist2(clean[i], clean[j]) >= 1e-8f) continue;

                List<Decomposed>? pieces = new();
                for (int part = 0; part < 2 && pieces != null; part++)
                {
                    var section = new List<(float x, float y)>();
                    if (part == 0)
                    {
                        for (int k = i; k <= j; k++) section.Add(clean[k]);
                    }
                    else
                    {
                        for (int k = j; k < clean.Count; k++) section.Add(clean[k]);
                        for (int k = 0; k <= i; k++) section.Add(clean[k]);
                    }

                    var sub = Decompose(section.ToArray());
                    if (sub == null) pieces = null;
                    else pieces.AddRange(sub);
                }
                return pieces;
            }
        }

        // Collinear points only add degenerate ears; remove them while any remain.
        for (bool removed = true; removed;)
        {
            removed = false;
            for (int i = 0; i < clean.Count && clean.Count > 3; i++)
            {
                var a = clean[(i + clean.Count - 1) % clean.Count];
                var b = clean[i];
                var c = clean[(i + 1) % clean.Count];
                if (MathF.Abs(Cross(a, b, c)) < 1e-6f && (b.x - a.x) * (c.x - b.x) + (b.y - a.y) * (c.y - b.y) > 0f)
                {
                    clean.RemoveAt(i);
                    removed = true;
                }
            }
        }

        int n = clean.Count;
        if (n < 3) return null;
        var points = clean.ToArray();
        float twiceArea = 0f;
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            twiceArea += points[i].x * points[next].y - points[next].x * points[i].y;
        }
        if (MathF.Abs(twiceArea) < 1e-6f) return null;
        if (twiceArea < 0f) Array.Reverse(points); // counter-clockwise from here on: convex corners turn left

        var live = new List<int>(n);
        for (int i = 0; i < n; i++) live.Add(i);
        var parts = new List<List<int>>();
        for (int budget = n * n + 16; live.Count > 3 && budget > 0; budget--)
        {
            int ear = -1;
            for (int i = 0; i < live.Count && ear < 0; i++)
                if (IsEar(points, live, i)) ear = i;
            if (ear < 0) break;
            int count = live.Count;
            parts.Add(new List<int> { live[(ear + count - 1) % count], live[ear], live[(ear + 1) % count] });
            live.RemoveAt(ear);
        }
        if (live.Count != 3) return null;
        parts.Add(new List<int>(live));

        for (bool merged = true; merged;)
        {
            merged = false;
            for (int p = 0; p < parts.Count && !merged; p++)
            {
                for (int q = p + 1; q < parts.Count && !merged; q++)
                {
                    int n1 = parts[p].Count, n2 = parts[q].Count;
                    for (int e = 0; e < n1; e++)
                    {
                        int first = parts[p][e], second = parts[p][(e + 1) % n1];
                        int f = -1;
                        for (int g = 0; g < n2; g++)
                            if (parts[q][g] == second && parts[q][(g + 1) % n2] == first) { f = g; break; }
                        if (f < 0) continue;

                        // Walk p from the shared edge, then q from it, leaving the edge out.
                        var union = new List<int>(n1 + n2 - 2);
                        for (int k = 1; k <= n1; k++) union.Add(parts[p][(e + k) % n1]);
                        for (int k = 2; k < n2; k++) union.Add(parts[q][(f + k) % n2]);
                        if (!IsConvexRing(points, union)) break;
                        parts[p] = union;
                        parts.RemoveAt(q);
                        merged = true;
                        break;
                    }
                }
            }
        }

        var result = new (float x, float y)[parts.Count][];
        for (int p = 0; p < parts.Count; p++)
        {
            result[p] = new (float x, float y)[parts[p].Count];
            for (int k = 0; k < parts[p].Count; k++) result[p][k] = points[parts[p][k]];
        }
        return new List<Decomposed> { new(points, result) };
    }

    private static bool IsEar((float x, float y)[] points, List<int> live, int i)
    {
        int count = live.Count;
        int ia = live[(i + count - 1) % count], ib = live[i], ic = live[(i + 1) % count];
        var a = points[ia]; var b = points[ib]; var c = points[ic];
        if (Cross(a, b, c) <= 1e-6f) return false; // reflex or degenerate corner
        for (int j = 0; j < count; j++)
        {
            int index = live[j];
            if (index == ia || index == ib || index == ic) continue;
            var p = points[index];
            if (Cross(a, b, p) >= -1e-6f && Cross(b, c, p) >= -1e-6f && Cross(c, a, p) >= -1e-6f) return false;
        }
        return true;
    }

    private static bool IsConvexRing((float x, float y)[] points, List<int> ring)
    {
        int n = ring.Count;
        for (int i = 0; i < n; i++)
        {
            if (Cross(points[ring[(i + n - 1) % n]], points[ring[i]], points[ring[(i + 1) % n]]) < -1e-6f)
                return false;
        }
        return true;
    }

    private static float Cross((float x, float y) a, (float x, float y) b, (float x, float y) c)
        => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

    private static float Dist2((float x, float y) a, (float x, float y) b)
        => (a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y);

    /// <summary>One filled ring in grid units. <see cref="Fan"/> rings are star-shaped around their
    /// centroid; the others carry a cached convex decomposition (<see cref="Parts"/>), or null when
    /// the ring is not a simple polygon and has to be tessellated at draw time.</summary>
    private readonly record struct FillPoly((float x, float y)[] Ring, bool Fan, (float x, float y)[][]? Parts);

    /// <summary>A simple ring and its convex parts, as produced by <see cref="Decompose"/>.</summary>
    private readonly record struct Decomposed((float x, float y)[] Ring, (float x, float y)[][] Parts);

    /// <summary>One stroked centre line in grid units; <see cref="Width"/> is its stroke width.</summary>
    private readonly record struct StrokePoly((float x, float y)[] Points, bool Closed, float Width)
    {
        public StrokePoly WithWidth(float width) => new(Points, Closed, width);
    }

    /// <summary>Flattens parsed SVG path draw commands into closed/open polygons (grid units).</summary>
    private static List<((float x, float y)[] points, bool closed)> FlattenPath(DrawCommand[] commands)
    {
        var result = new List<((float x, float y)[], bool)>();
        var current = new List<(float x, float y)>();
        float x = 0, y = 0, startX = 0, startY = 0, lastControlX = 0, lastControlY = 0;
        bool hasSubpath = false;

        void Emit()
        {
            if (current.Count >= 2) result.Add((current.ToArray(), false));
            current.Clear();
        }

        foreach (var cmd in commands)
        {
            float[] p = cmd.param ?? Array.Empty<float>();
            switch (cmd.type)
            {
                case DrawType.MoveTo:
                    Emit();
                    x = cmd.relative ? x + p[0] : p[0];
                    y = cmd.relative ? y + p[1] : p[1];
                    startX = x; startY = y;
                    current.Add((x, y));
                    hasSubpath = true;
                    lastControlX = x; lastControlY = y;
                    break;
                case DrawType.LineTo:
                    x = cmd.relative ? x + p[0] : p[0];
                    y = cmd.relative ? y + p[1] : p[1];
                    current.Add((x, y));
                    lastControlX = x; lastControlY = y;
                    break;
                case DrawType.HorizontalLineTo:
                    x = cmd.relative ? x + p[0] : p[0];
                    current.Add((x, y));
                    lastControlX = x; lastControlY = y;
                    break;
                case DrawType.VerticalLineTo:
                    y = cmd.relative ? y + p[0] : p[0];
                    current.Add((x, y));
                    lastControlX = x; lastControlY = y;
                    break;
                case DrawType.CubicCurveTo:
                    float c1x = cmd.relative ? x + p[0] : p[0], c1y = cmd.relative ? y + p[1] : p[1];
                    float c2x = cmd.relative ? x + p[2] : p[2], c2y = cmd.relative ? y + p[3] : p[3];
                    float ex = cmd.relative ? x + p[4] : p[4], ey = cmd.relative ? y + p[5] : p[5];
                    FlattenCubic(current, x, y, c1x, c1y, c2x, c2y, ex, ey);
                    lastControlX = c2x; lastControlY = c2y;
                    x = ex; y = ey;
                    break;
                case DrawType.SmoothCubicCurveTo:
                    float sc2x = cmd.relative ? x + p[0] : p[0], sc2y = cmd.relative ? y + p[1] : p[1];
                    float sex = cmd.relative ? x + p[2] : p[2], sey = cmd.relative ? y + p[3] : p[3];
                    float sc1x = 2 * x - lastControlX, sc1y = 2 * y - lastControlY;
                    FlattenCubic(current, x, y, sc1x, sc1y, sc2x, sc2y, sex, sey);
                    lastControlX = sc2x; lastControlY = sc2y;
                    x = sex; y = sey;
                    break;
                case DrawType.QuadraticCurveTo:
                    float qx = cmd.relative ? x + p[0] : p[0], qy = cmd.relative ? y + p[1] : p[1];
                    float qex = cmd.relative ? x + p[2] : p[2], qey = cmd.relative ? y + p[3] : p[3];
                    FlattenQuadratic(current, x, y, qx, qy, qex, qey);
                    lastControlX = qx; lastControlY = qy;
                    x = qex; y = qey;
                    break;
                case DrawType.SmoothQuadraticCurveTo:
                    float tqx = 2 * x - lastControlX, tqy = 2 * y - lastControlY;
                    float tqex = cmd.relative ? x + p[0] : p[0], tqey = cmd.relative ? y + p[1] : p[1];
                    FlattenQuadratic(current, x, y, tqx, tqy, tqex, tqey);
                    lastControlX = tqx; lastControlY = tqy;
                    x = tqex; y = tqey;
                    break;
                case DrawType.ArcTo:
                    foreach (var point in FlattenArc(x, y, p))
                        current.Add(point);
                    x = cmd.relative ? x + p[5] : p[5];
                    y = cmd.relative ? y + p[6] : p[6];
                    lastControlX = x; lastControlY = y;
                    break;
                case DrawType.ClosePath:
                    if (hasSubpath && current.Count >= 2)
                        result.Add((current.ToArray(), true));
                    current.Clear();
                    x = startX; y = startY;
                    hasSubpath = false;
                    break;
            }
        }

        Emit();
        return result;
    }

    private static void FlattenCubic(List<(float x, float y)> points, float x0, float y0,
        float x1, float y1, float x2, float y2, float x3, float y3)
    {
        const int steps = 10;
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps, u = 1 - t;
            points.Add((
                u * u * u * x0 + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t * x3,
                u * u * u * y0 + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t * y3));
        }
    }

    private static void FlattenQuadratic(List<(float x, float y)> points, float x0, float y0,
        float x1, float y1, float x2, float y2)
    {
        const int steps = 10;
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps, u = 1 - t;
            points.Add((
                u * u * x0 + 2 * u * t * x1 + t * t * x2,
                u * u * y0 + 2 * u * t * y1 + t * t * y2));
        }
    }

    /// <summary>Converts an SVG elliptical arc to centre form and flattens it.</summary>
    private static IEnumerable<(float x, float y)> FlattenArc(float x0, float y0, float[] p)
    {
        float rx = MathF.Abs(p[0]), ry = MathF.Abs(p[1]);
        float phi = p[2] * MathF.PI / 180f;
        bool largeArc = p[3] != 0, sweep = p[4] != 0;
        float x1 = p[5], y1 = p[6];
        if (rx <= 0.0001f || ry <= 0.0001f)
        {
            yield return (x1, y1);
            yield break;
        }

        float cosPhi = MathF.Cos(phi), sinPhi = MathF.Sin(phi);
        float dx2 = (x0 - x1) / 2f, dy2 = (y0 - y1) / 2f;
        float x1p = cosPhi * dx2 + sinPhi * dy2;
        float y1p = -sinPhi * dx2 + cosPhi * dy2;

        float lambda = x1p * x1p / (rx * rx) + y1p * y1p / (ry * ry);
        if (lambda > 1f)
        {
            float sqrt = MathF.Sqrt(lambda);
            rx *= sqrt; ry *= sqrt;
        }

        float sign = largeArc != sweep ? 1f : -1f;
        float numerator = rx * rx * ry * ry - rx * rx * y1p * y1p - ry * ry * x1p * x1p;
        float denominator = rx * rx * y1p * y1p + ry * ry * x1p * x1p;
        float co = sign * MathF.Sqrt(MathF.Max(0f, numerator / MathF.Max(0.0001f, denominator)));
        float cxp = co * rx * y1p / ry;
        float cyp = -co * ry * x1p / rx;

        float cx = cosPhi * cxp - sinPhi * cyp + (x0 + x1) / 2f;
        float cy = sinPhi * cxp + cosPhi * cyp + (y0 + y1) / 2f;

        float ux = (x0 - cx) * cosPhi + (y0 - cy) * sinPhi;
        float uy = -(x0 - cx) * sinPhi + (y0 - cy) * cosPhi;
        float vx = (x1 - cx) * cosPhi + (y1 - cy) * sinPhi;
        float vy = -(x1 - cx) * sinPhi + (y1 - cy) * cosPhi;
        float theta1 = MathF.Atan2(uy / ry, ux / rx);
        float theta2 = MathF.Atan2(vy / ry, vx / rx);

        if (!sweep && theta2 > theta1) theta2 -= 2f * MathF.PI;
        if (sweep && theta2 < theta1) theta2 += 2f * MathF.PI;

        int segments = Math.Clamp((int)MathF.Ceiling(MathF.Abs(theta2 - theta1) * rx / 1.5f), 2, 32);
        for (int i = 1; i <= segments; i++)
        {
            float theta = theta1 + (theta2 - theta1) * i / segments;
            yield return (cx + rx * MathF.Cos(theta) * cosPhi - ry * MathF.Sin(theta) * sinPhi,
                cy + rx * MathF.Cos(theta) * sinPhi + ry * MathF.Sin(theta) * cosPhi);
        }
    }

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    private static Color32 WithAlpha(Color32 color, float alpha)
    {
        if (alpha >= 1f) return color;
        if (alpha < 0f) alpha = 0f;
        color.A = (byte)Math.Clamp((int)(color.A * alpha + 0.5f), 0, 255);
        return color;
    }

    private static Color32 Mix(Color32 color, Color32 other, float amount)
    {
        int r = (int)MathF.Round(color.R + (other.R - color.R) * amount);
        int g = (int)MathF.Round(color.G + (other.G - color.G) * amount);
        int b = (int)MathF.Round(color.B + (other.B - color.B) * amount);
        return new Color32((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), color.A);
    }
}
