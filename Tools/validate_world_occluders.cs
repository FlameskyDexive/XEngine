#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

using XEngine.Editor.Build.Profiles;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Vector;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}

Float3[] vertices =
[
    new(-9,0,-12), new(9,0,-12), new(9,0,12), new(-9,0,12),
    new(-9,20,-12), new(9,20,-12), new(9,20,12), new(-9,20,12)
];
uint[] indices = [0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7];
var closed = WorldOccluderBuilder.Fit(vertices, indices);
Check(closed.Length == 1, "Expected one continuous solid section.");
var box = closed[0];
Check(box.HalfSize.X > 7 && box.HalfSize.Z > 10, "Unexpectedly narrow core.");
uint[] reverseOrder = (uint[])indices.Clone();
Array.Reverse(reverseOrder);
var reversed = WorldOccluderBuilder.Fit(vertices, reverseOrder);
Check(reversed.AsSpan().SequenceEqual(closed), "Core depends on winding or input order.");
Check(WorldOccluderBuilder.Fit(vertices, indices.AsSpan(6)).Length == 0, "Open corridor became solid.");
Check(WorldOccluderBuilder.Fit(vertices, indices.AsSpan(0,6)).Length == 0, "A facade acquired depth.");
Check(WorldOccluderBuilder.Fit(vertices, indices, 30f).Length == 0, "Ignored minimum span.");
Check(WorldOccluderBuilder.Fit([], []).Length == 0, "An empty mesh acquired geometry.");
try
{
    WorldOccluderBuilder.Fit(vertices, [0,1,8]);
    throw new Exception("Invalid triangle was accepted.");
}
catch (ArgumentOutOfRangeException) { }

int corners = 0;
var random = new Random(44711);
float Next() => 2 * random.NextSingle() - 1;
var panels = new List<VerticalOccluder>();
var translation = new Float3(-31, 4, 7);
for (int k = 0; k < 512; ++k)
{
    var rotation = Quaternion.Normalize(new Quaternion(.09f * Next(), Next(), .04f * Next(), 1));
    var scale = new Float3(k % 2 == 0 ? -1.18f : .68f, 1 + .6f * Next(), .75f + .3f * Next());
    panels.Clear();
    box.AppendPanels(translation, rotation, scale, panels);
    foreach (var p in panels)
    foreach (var point in new[] { p.StartXZ, p.EndXZ })
    foreach (float y in new[] { p.Bottom, p.Top })
    {
        Float3 local = Quaternion.Inverse(rotation) * (new Float3(point.X,y,point.Y) - translation);
        var r = local / scale - box.Center;
        Check(MathF.Abs(r.X) <= box.HalfSize.X + 1e-4f && MathF.Abs(r.Y) <= box.HalfSize.Y + 1e-4f &&
            MathF.Abs(r.Z) <= box.HalfSize.Z + 1e-4f, "Upright backing escaped the transformed core.");
        ++corners;
    }
}
Check(corners > 3000, "Excessive panel rejection.");
Console.WriteLine($"PASS opaque shell, openings, winding and {corners} transformed corners.");
