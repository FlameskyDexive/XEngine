#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// Run with dotnet run --file Tools/validate_world_rendering.cs. No GPU required.
// GPU readback coverage lives in validate_webgpu_compute.cs.
using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGL2;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.RHI;
using XEngine.Vector;

CheckExpansion();
CheckIndexStaging();
CheckSelection();
CheckNeighborhood();
CheckWorkingSet();
CheckValidation();
CheckFrameLifetime();
CheckOcclusion();
CheckOccludedSphereSilhouettes();
CheckSweptOcclusion();
CheckWallGather();
CheckReflection();
CheckReflectionWindow();
CheckViewEnvelope();
CheckStagedViews();
CheckInstanceTransforms();
CheckReceiverMotion();
CheckProperties();
CheckBrowserShaders();
Console.WriteLine("PASS: page indexing, stable scene selection, portal visibility, frame boundaries, history, shader globals and WebGL2 interfaces.");

static void Check(bool condition, string detail)
{
    if (!condition) throw new InvalidOperationException(detail);
}

static void CheckIndexStaging()
{
    using var command = Graphics.GetCommandBuffer("Test index expansion");
    using var buffer = new GraphicsBuffer(BufferType.ElementsBuffer, 16384 * sizeof(uint), sizeof(uint), null);
    var prefix = command._store.Park(new byte[] { 1, 2, 3 });
    Span<uint> payload = command.ReserveIndexUpdate(buffer, 8193);
    uint[] page = [3, 42, 65535];
    for (int i = 0; i < payload.Length; i += 3)
        VirtualGeometryBatch.ExpandCpu(page, payload.Slice(i, 3), (uint)(i / 3));
    var reference = System.Runtime.InteropServices.MemoryMarshal.Read<TransientStore.Ref>(
        command._stream.AsSpan(command._streamPos - System.Runtime.CompilerServices.Unsafe.SizeOf<TransientStore.Ref>()));
    command._store.Park(new byte[1024 * 1024]);
    Check(command._store.Read(prefix).SequenceEqual(new byte[] { 1, 2, 3 }), "Index staging overwrote prior commands.");
    var actual = command._store.Read<uint>(reference);
    Check(actual.Length == 8193 && actual[2] == 65535 && actual[^1] == ((2730u << 16) | 65535u),
        "Expansion must fill exactly the encoded byte range, including the final cluster.");
    int before = command._streamPos;
    try
    {
        command.ReserveIndexUpdate(buffer, 16385);
        throw new InvalidOperationException("Oversized index upload accepted.");
    }
    catch (ArgumentException) { }
    Check(before == command._streamPos, "Invalid update left a partial command.");
}

static void CheckReceiverMotion()
{
    var bounds = new PlanarReflectionWindow(1.25f, 4.7f, 5.3f, -2.6f, -1.8f);
    var reference = new Float3(5,1.71f,-3.2f);
    Span<Float3> eyes = stackalloc Float3[43];
    for (int i = 0; i < eyes.Length; i++)
    {
        float phase = .05f * (i - 21);
        eyes[i] = reference + new Float3(.8f*phase,.29f*phase,phase*phase);
    }
    var original = new PlanarReflectionVolume(reference, bounds);
    var expanded = new PlanarReflectionVolume(reference, bounds.EncloseMotion(reference, eyes));
    int total = 0, recovered = 0;
    foreach (ref readonly var eye in eyes)
        for (int i = 0; i <= 12; i++)
            for (int j = 0; j <= 8; j++)
            {
                var p = new Float3(bounds.MinX+i*.05f, bounds.Height, bounds.MinZ+j*.1f);
                var ray = new Float3(p.X-eye.X, eye.Y-p.Y, p.Z-eye.Z);
                for (float k = .02f; k < 1000; k *= 3)
                {
                    var obj = p + ray*k;
                    Check(expanded.Intersects(obj, .001f), "Motion cut rejected a reflected point.");
                    total++;
                    if (!original.Intersects(obj, .001f)) recovered++;
                }
            }
    eyes.Fill(new Float3(0, bounds.Height, 0));
    Check(recovered > 1000 && bounds.EncloseMotion(reference, eyes) == bounds &&
        !bounds.EncloseMotion(Float3.Zero, eyes).HasArea, "One-sided receiver motion bounds.");
    Console.WriteLine($"PASS {total} reflected samples across a moving camera, {recovered} recovered.");
}

static void CheckInstanceTransforms()
{
    const int cases = 32768;
    var rng = new Random(70413);
    float Next() => (rng.NextSingle() - .5f) * 2;
    Float3 Point() => new Float3(Next(), Next(), Next());
    Span<Float4> rows = stackalloc Float4[VirtualGeometryInstance.VectorCount];
    Check(rows.Length == 4, "Unexpected instance stride.");
    var unit = new Float3(1,1,1);
    float maxPos = 0, maxNormal = 0;
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < cases; i++)
    {
        var rotation = Quaternion.Normalize(new Quaternion(Next(), Next(), Next(), Next()));
        var low = Point() * 18;
        var extent = new Float3(i%8 == 0 ? 0 : 4 + Next(), i%7 == 0 ? 0 : 40 + Next(), 10 + Next());
        var sign = new Float3((i&1) == 0 ? -1 : 1, (i&2) == 0 ? -1 : 1, (i&4) == 0 ? -1 : 1);
        var scale = sign * new Float3(.005f + .002f*Next(), 1.5f + Next(), 8 + Next());
        var translation = Point() * 700;
        var center = translation + rotation * ((low + extent * .5f) * scale);
        var position = i%3 == 0 ? (sign + unit) * .5f : (Point() + unit) * .5f;
        var normal = Float3.Normalize(Point());
        var expectedWorld = translation + rotation * ((low + position * extent) * scale);
        var expectedNormal = Float3.Normalize(rotation * (normal / scale));
        VirtualGeometryInstance.Pack(rows, center, rotation, scale, extent, i);
        // Evaluate the HLSL column convention directly, including the sign
        // of the normal transform for a mirrored instance.
        var x = rows[1].XYZ;
        var y = rows[2].XYZ;
        var z = rows[3].XYZ;
        var scaled = (position - unit * .5f) * new Float3(rows[1].W, rows[2].W, rows[3].W);
        var actualWorld = rows[0].XYZ + (x * scaled.X + y * scaled.Y + z * scaled.Z);
        var actualNormal = Float3.Normalize(x * normal.X + y * normal.Y + z * normal.Z);
        Check(rows[0].W == i, "Lost caller payload.");
        var dp = actualWorld - expectedWorld;
        var dn = actualNormal - expectedNormal;
        maxPos = MathF.Max(maxPos, MathF.Sqrt(Float3.Dot(dp, dp)));
        maxNormal = MathF.Max(maxNormal, MathF.Sqrt(Float3.Dot(dn, dn)));
    }
    Check(maxPos < .0005f && maxNormal < .00001f, "Transform disagreed with scale and rotation.");
    Check(GC.GetAllocatedBytesForCurrentThread() == allocated, "Packing instances allocated.");
    bool threw = false;
    try { VirtualGeometryInstance.Pack(rows, default, Quaternion.Identity, default, unit); }
    catch (ArgumentOutOfRangeException) { threw = true; }
    Check(threw, "Accepted a zero scale.");
    threw = false;
    try { VirtualGeometryInstance.Pack(rows[..3], default, Quaternion.Identity, unit, unit); }
    catch (ArgumentException) { threw = true; }
    Check(threw, "Accepted an undersized instance buffer.");
    threw = false;
    try { VirtualGeometryInstance.Pack(rows, default, default, unit, unit); }
    catch (ArgumentOutOfRangeException) { threw = true; }
    Check(threw, "Accepted an invalid rotation.");
    threw = false;
    try { VirtualGeometryInstance.Pack(rows, default, Quaternion.Identity, unit, new Float3(0, float.NaN, 0)); }
    catch (ArgumentOutOfRangeException) { threw = true; }
    Check(threw, "Accepted a nonfinite extent.");
    Console.WriteLine($"Verified {cases} transforms, max position error {maxPos}, max normal error {maxNormal}.");
}


static void CheckStagedViews()
{
    VirtualGeometryUpdateClock clock = default;
    const double ceiling = 4.65, frame = 1000d / 60;
    double steady = clock.ScheduleSlice(ceiling, frame, frame);
    Check(steady > 0 && steady < ceiling && clock.ScheduleSlice(ceiling, 3, frame) == ceiling,
        "Frame pacing stalled the selector or exceeded the selection budget.");
    Check(Math.Abs(clock.ScheduleSlice(ceiling, 12, frame) - 3) < .00001,
        "The scheduler counted the prior selection against the next slice.");
    Check(clock.ScheduleSlice(ceiling, 5000, frame) == ceiling &&
        clock.ScheduleSlice(ceiling, double.NaN, frame) == ceiling, "A pause contaminated frame pacing.");
    Check(clock.ScheduleSlice(ceiling, 17, 1000d / 30) == ceiling,
        "A slower target did not use its available time.");
    var original = clock.Predict(3);
    clock.Observe(-.1f);
    clock.Observe(0);
    clock.Observe(float.NaN);
    clock.Observe(float.PositiveInfinity);
    Check(clock.Predict(3) == original, "Bad timing changed the motion estimate.");
    clock.Observe(2);
    Check(clock.Period == .44f, "Slow cut was ignored or stalled the clock.");
    var slowWorker = clock.PredictWorker();
    Check(slowWorker.Radius >= slowWorker.Lead && slowWorker.Radius < .146f,
        "Worker coverage must retain the displayed camera without a long lookahead.");
    double catchup = clock.ScheduleSlice(ceiling, frame, frame);
    Check(catchup > steady && catchup <= ceiling, "Backpressure shrank a delayed selection.");
    for (int step = 0; step <= 500; step++)
    {
        double slice = clock.ScheduleSlice(ceiling, step * .1, frame);
        Check(slice >= catchup && slice <= ceiling, "Unbounded staged work.");
    }
    clock.Observe(.1f);
    Check(clock.Period < .44f && clock.Period > .1f, "Prediction dropped immediately.");
    for (int i = 0; i < 100; i++) clock.Observe(.005f);
    Check(MathF.Abs(clock.Period - .035f) < 1e-5f, "Fast cuts did not converge.");

    var fastWorker = clock.PredictWorker();
    Check(fastWorker.Lead > 0 && fastWorker.Lead < slowWorker.Lead && fastWorker.Radius >= fastWorker.Lead &&
        fastWorker.Radius < slowWorker.Radius && VirtualGeometryUpdateClock.ProjectionLag(fastWorker.Radius, 0, 2) == 0 &&
        VirtualGeometryUpdateClock.SampleRange(48, slowWorker.Radius, 0, 2) == (0, 48),
        "Worker camera samples do not enclose both sets.");

    int checkedRays = 0;
    var eye = new Float3(23, 10, -18);
    var f = Float3.UnitZ;
    var r = Float3.UnitX;
    var u = Float3.UnitY;
    var path = new VirtualGeometryViewPath(48);
    Check(!path.ClipBounds(0, 0).Enabled, "Uninitialized motion bounds.");
    path.Begin(eye, f, r, u, .7f, .4f);
    Check(!path.TryAppend(eye, -f, -r, u, .7f, .4f) && path.Count == 0, "Invalid path changed the reference.");
    Span<Float3> axes = stackalloc Float3[path.Capacity];
    for (int i = 0; i < path.Capacity; i++)
    {
        float d = (i < 24 ? i - 24 : i - 23) / 24f;
        var axis = axes[i] = Float3.Normalize(new Float3(.25f*d, 0, 1));
        var right = Float3.Cross(u, axis);
        Check(path.TryAppend(eye + r*d + u*(.45f*d*d), axis, right, u, .75f, .5f), "Pose rejected.");
    }
    Check(path.LensWidth == .75f && path.LensHeight == .5f && path.TanHalfWidth > path.LensWidth &&
        path.Translation > 1 && path.Count == 48, "Lens and motion bounds were conflated.");
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    for (int sets = 1; sets <= 15; sets++)
    for (int cycle = 1; cycle <= 11; cycle++)
    {
        clock.Observe(cycle / 23f);
        var (lead, radius) = clock.Predict(sets);
        Check(lead > 0 && radius > 0, "Invalid timing window.");
        int lastStart = 0, lastStop = 0;
        for (int k = 0; k < sets; k++)
        {
            var (first, count) = VirtualGeometryUpdateClock.SampleRange(path.Count, radius, k, sets);
            float lag = VirtualGeometryUpdateClock.ProjectionLag(radius, k, sets);
            float expectedLag = (sets - k - 1) * clock.Period / sets;
            Check(MathF.Abs(lag - expectedLag) < 1e-5f && lag >= 0 && lag <= radius &&
                (k + 1 != sets || lag == 0), "Error projection left the scheduled interval.");
            int stop = first + count;
            Check(first >= lastStart && stop >= lastStop && first < 24 && stop > 24 &&
                (k != 0 || first == 0) && (k + 1 != sets || stop == path.Count), "Discontinuous view coverage.");
            lastStart = first;
            lastStop = stop;
            var expected = new VirtualGeometryViewEnvelope(eye, f, r, u, .7f, .4f);
            for (int i = first; i < stop; i++)
                Check(expected.TryInclude(path.Eyes[i], axes[i], Float3.Cross(u, axes[i]), u, .75f, .5f), "Reference lens rejected.");
            var reference = expected.ClipBounds(path.Eyes.Slice(first, count), .02f);
            var bounds = path.ClipBounds(first, count, .02f);
            for (int i = 0; i < axes.Length; i++)
            {
                var side = Float3.Cross(u, axes[i]);
                var delta = path.Eyes[i] - eye;
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    var p = delta + 40 * (axes[i] + (.75f*sign) * side - .5f * u);
                    bool visible = bounds.Intersects(p.X, p.Y, p.Z, 0);
                    Check(visible == reference.Intersects(p.X, p.Y, p.Z, 0) &&
                        (visible || i < first || i >= stop), "Sample escaped the selected subset.");
                    checkedRays++;
                }
            }
        }
    }
    Check(GC.GetAllocatedBytesForCurrentThread() == allocated, "Per-update motion allocations.");
    path.Clear();
    Check(path.Count == 0 && path.Eyes.IsEmpty && !path.ClipBounds(0,0).Enabled, "Clear left old frusta active.");
    Console.WriteLine($"Staged view bounds verified {checkedRays} corner rays.");
}

static void CheckViewEnvelope()
{
    var eye = new Float3(3, 2, 7);
    var f = Float3.Normalize(new Float3(.27f, -.32f, .9f));
    var r = Float3.Normalize(Float3.Cross(Float3.UnitY, f));
    var u = Float3.Cross(f, r);
    var envelope = new VirtualGeometryViewEnvelope(eye, f, r, u, .65f, .4f);
    Check(envelope.TryInclude(eye, f, r, u, .65f, .4f), "Stationary view rejected.");
    Check(envelope.Translation == 0 && envelope.TanHalfWidth < .651f && envelope.TanHalfHeight < .401f,
        "Stationary view expanded.");
    int count = 0;
    Span<Float3> path = stackalloc Float3[81];
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    for (int i = -40; i <= 40; i++)
    {
        float t = i / 40f;
        var e = eye + new Float3(2*t, .2f*t, -.6f*t);
        var forward = Float3.Normalize(f + r*(.27f*t) + u*(.13f*t*t));
        var right = Float3.Normalize(Float3.Cross(Float3.UnitY, forward));
        var up = Float3.Cross(forward, right);
        float x = .85f + .18f*t, y = .55f - .12f*t;
        Check(envelope.TryInclude(e, forward, right, up, x, y), "Valid moving lens rejected.");
        path[40+i] = e;
        var clip = envelope.ClipBounds(path[..(41+i)], .0002f);
        float w = envelope.TanHalfWidth, h = envelope.TanHalfHeight;
        float pad = envelope.Translation + .0002f;
        for (int ix = -10; ix <= 10; ix++)
            for (int iy = -6; iy <= 6; iy++)
            {
                var ray = forward + right*(x*ix/10) + up*(y*iy/6);
                for (float z = .125f; z < 250; z *= 3)
                {
                    var p = e + ray*z - eye;
                    float depth = Float3.Dot(p, f);
                    Check(depth >= -pad &&
                        MathF.Abs(Float3.Dot(p, r)) <= w*depth + pad*MathF.Sqrt(1+w*w) &&
                        MathF.Abs(Float3.Dot(p, u)) <= h*depth + pad*MathF.Sqrt(1+h*h),
                        "Motion guard lost a visible point.");
                    float px = Float3.Dot(p, r), py = Float3.Dot(p, u);
                    Check(clip.Intersects(px, py, depth, 0), "Asymmetric planes lost a sample");
                    Check(clip.Intersects(px + .3f, py, depth, .3f) &&
                        clip.Intersects(px - .3f, py, depth, .3f), "Sphere touches a side plane");
                    count++;
                }
            }
    }
    long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
    Check(bytes == 0, "Motion envelope allocated per sample.");
    var lateral = new VirtualGeometryViewEnvelope(eye, f, r, u, 1, .5f);
    var end = eye + r * 5;
    Check(lateral.TryInclude(end, f, r, u, 1, .5f), "Lateral view rejected");
    var sides = lateral.ClipBounds([end], .001f);
    Check(sides.Intersects(14.9f, 4.9f, 10, 0) &&
          !sides.Intersects(-14.9f, 4.9f, 10, .1f) && !sides.Intersects(0, 8, 10, .1f) &&
          sides.Contains(10, 0, 10, 1) && !sides.Contains(14, 0, 10, 1),
          "An eye moving right must not extend the three stationary edges");
    var saved = envelope;
    Check(!envelope.TryInclude(eye + new Float3(0,20,0), r, f, u, 1, 1) &&
        !envelope.TryInclude(eye, f, r, u, float.NaN, .5f) &&
        !envelope.TryInclude(new Float3(float.NaN,0,0), f, r, u, .8f, .5f),
        "Invalid motion or a corner behind the optical plane needs a fresh view.");
    Check(saved.Translation == envelope.Translation && saved.TanHalfWidth == envelope.TanHalfWidth &&
        saved.TanHalfHeight == envelope.TanHalfHeight, "A rejected sample mutated the accepted frustum.");
    Console.WriteLine($"PASS streamed motion envelope: {count} projected points, {bytes} allocated bytes.");
}

static void CheckReflectionWindow()
{
    Float3 eye = new(0, 4, 0), forward = new(0, 0, 1), right = new(1, 0, 0), up = new(0, 1, 0);
    var water = new PlanarReflectionWindow(0, -100, 100, -40, 100);
    var visible = water.Visible(eye, forward, right, up, .5f, .5f, 32);
    Check(visible.HasArea && MathF.Abs(visible.MinZ - 8) < .001f && MathF.Abs(visible.MaxZ - 32) < .001f &&
        MathF.Abs(visible.MinX + 16) < .001f && MathF.Abs(visible.MaxX - 16) < .001f,
        "The frustum crosses a receiver with no visible corners.");
    Check(!water.Visible(eye, forward, right, up, .5f, .5f, 7).HasArea, "Receiver outside the far plane.");
    Check(!water.Visible(default, forward, right, up, 1, 1, 99).HasArea, "Coplanar eye has no reflection.");
    var hole = new PlanarReflectionWindow(2, -1, 1, 5, 12);
    var result = water.Through(eye, hole);
    Check(result == new PlanarReflectionWindow(0, -2, 2, 10, 24), "Incorrect opening projection.");
    Check(!water.Through(new(110, 3, 12), hole).HasArea, "Floor did not conceal the reflector.");
    Check(water.Through(new(0, 1, 12), hole) == water, "Opening clipped an eye under the floor.");
    var cone = new PlanarReflectionVolume(eye, result);
    Check(cone.Contains(new(0, 4, 32), .5f), "A reflected contributor was clipped.");
    Check(!cone.Intersects(new(6, 4, 32), .1f), "Object outside the receiver.");
    Check(!cone.Contains(new(4, 4, 32), .2f) && cone.Intersects(new(4, 4, 32), .2f),
        "Partially intersecting sphere was not conservative.");
    Check(!cone.Intersects(new(0, -1, 12), .1f), "Surface below the reflector.");
    var filter = new VirtualGeometryClusterFilter();
    filter.SetFrustum(new(0,-4,0), forward, right, up, .75f, .75f, 0);
    filter.SetReflection(cone, 0);
    filter.SetInstance(default, Quaternion.Identity, new(-2,1,1), true);
    var cluster = new VirtualGeometryBatchData.Cluster { Center = new(-3,4,32), Radius = .1f };
    Check(!filter.Visible(cluster), "Cluster outside the reflected aperture was kept.");
    cluster.Radius = 1;
    Check(filter.Visible(cluster), "Lost a partially intersecting non-uniform instance.");
    cluster.Radius = .1f;
    filter.SetFrustum(new(0,-4,0), forward, right, up, .75f, .75f, 0);
    Check(filter.Visible(cluster), "Stale aperture after changing view.");

    // Sample reflected rays through a narrow gap under moving cameras. The
    // view, opening projection and four half-spaces must agree on each ray.
    int count = 0;
    for (int i = 0; i < 60; ++i)
    {
        float a = .08f*i - 2.4f;
        var e = new Float3(4*MathF.Sin(a), 3+MathF.Cos(.7f*a), -3);
        var f = new Float3(.8f*MathF.Sin(a), -.6f, .8f*MathF.Cos(a));
        var r = new Float3(MathF.Cos(a), 0, -MathF.Sin(a));
        var u = Float3.Cross(f,r);
        var rect = water.Through(e, hole).Visible(e, f, r, u, 1, .7f, 55, .001f);
        var aperture = new PlanarReflectionVolume(e, rect);
        for (int x = -12; x <= 12; ++x)
            for (int y = -8; y <= 8; ++y)
            {
                var dir = f + r*(x*.08f) + u*(y*.08f);
                if (dir.Y >= 0) continue;
                float t = -e.Y / dir.Y;
                if (t > 55) continue;
                var cross = e + dir*((hole.Height-e.Y)/dir.Y);
                if (cross.X <= hole.MinX || cross.X >= hole.MaxX || cross.Z <= hole.MinZ || cross.Z >= hole.MaxZ) continue;
                var hit = e + dir*t;
                var objectCenter = hit + new Float3(dir.X,-dir.Y,dir.Z)*7;
                Check(aperture.Intersects(objectCenter, .001f), "Ray through a visible hole was rejected.");
                count++;
            }
    }
    Check(count >= 10, "Reflection coverage test missed the opening.");
    int nearShore = 0;
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 160; ++i)
    {
        var e = new Float3(-125 + 1.68f*i, 2.5f + 62*MathF.Abs(MathF.Sin(.08f*i)), -30);
        var center = new Float3(33,-5,64);
        var f = Float3.Normalize(center-e);
        var r = Float3.Normalize(Float3.Cross(up,f));
        var u = Float3.Cross(f,r);
        var sheet = new PlanarReflectionWindow(-5,-10,90,-130,240);
        var gap = new PlanarReflectionWindow(.25f,5,76,-150,210);
        var rect = sheet.Through(e,gap).Visible(e,f,r,u,.9f,.6f,195);
        var volume = new PlanarReflectionVolume(e,rect);
        for (int x = 0; x < 27; ++x)
            for (int z = 0; z < 33; ++z)
            {
                var point = new Float3(-9.5f+x*3.75f,-5,-80+z*9);
                var ray = point-e;
                float depth = Float3.Dot(ray,f);
                if (depth > 195 || MathF.Abs(Float3.Dot(ray,r)) > .9f*depth ||
                    MathF.Abs(Float3.Dot(ray,u)) > .6f*depth) continue;
                var pass = e + ray*((gap.Height-e.Y)/ray.Y);
                if (pass.X <= gap.MinX || pass.X >= gap.MaxX || pass.Z <= gap.MinZ || pass.Z >= gap.MaxZ) continue;
                var q = point + new Float3(ray.X,-ray.Y,ray.Z)*.12f;
                Check(volume.Intersects(q,.001f), "Lost a reflected ray behind a deck.");
                nearShore++;
            }
    }
    Check(nearShore > 10000, "Insufficient shore coverage.");
    Check(allocated == GC.GetAllocatedBytesForCurrentThread(), "Aperture clipping allocated.");
    Console.WriteLine($"PASS {count + nearShore} reflected rays through a moving viewport.");
}

static void CheckReflection()
{
    var field = new VirtualGeometryOcclusion();
    for (int sign = -1; sign <= 1; sign += 2)
    {
        var eye = new Float3(0, -4, 0);
        var target = new Float3(0, 4, 80 * sign);
        var raised = new VerticalOccluder(new(-8, 20 * sign), new(8, 20 * sign), 4, 7);
        field.Build(eye, [raised], margin:.1f);
        Check(!field.IsOccluded(target, .1f), "A conventional view intersected a raised wall.");
        field.BuildReflection(eye, 2, [raised], margin:.1f);
        Check(field.IsOccluded(target, .1f), "Missed a blocker between the real eye and surface.");
        Check(!field.IsOccluded(new(0, 20, 80 * sign), .1f), "Closed the opening under a raised wall.");
        Check(field.IsOccluded(new(0, 34, 80 * sign), .1f), "Missed a wall beyond the reflection point.");
        Check(!field.IsOccluded(new(0, 48, 80 * sign), .1f), "Roof line cut off.");
        field.BuildReflection(eye, 2, [new(raised.EndXZ, raised.StartXZ, 1, 7)], margin:.1f);
        Check(field.IsOccluded(new(0, 20, 80 * sign), .1f), "Lost a blocker that touches the surface.");
        field.BuildReflection(eye, 2, [new(raised.StartXZ, raised.EndXZ, -5, 1)], margin:.1f);
        Check(!field.IsOccluded(target, .1f), "Submerged geometry blocked an above-surface ray.");
        field.BuildReflection(eye, 2, [raised], 5f, .1f);
        Check(!field.IsOccluded(target, .1f), "Far wall retained outside occluder build range.");
        field.BuildReflection(eye, 2, [raised], margin:.1f);
        field.BuildReflection(new(0, 3, 0), 2, [raised], margin:.1f);
        Check(!field.IsOccluded(target, .1f), "Stale visibility for an invalid reflected eye.");

        var observer = new Float3(0, 8, 0);
        var visible = new Float3(0, 34, 80 * sign);
        field.BuildDistortedReflection(observer, 2, [raised], [], margin: .1f);
        Check(!field.IsOccluded(target, .1f), "An offset sample inherited a foreground silhouette.");
        Check(field.IsOccluded(visible, .1f), "A post-reflection blocker should still cull geometry.");
        field.BuildDistortedReflection(observer, 2, [raised], [], margin: .1f, clipOffset: 4);
        Check(!field.IsOccluded(visible, .1f), "A clipped wall hid a sample in the reflection pass.");
        field.BuildDistortedReflection(observer, 2, [raised], [new(14, 8, 0)], margin: .1f);
        Check(!field.IsOccluded(visible, .1f), "A moving reflection lost the view past a corner.");
        field.BuildDistortedReflection(observer, 2, [raised], [new(0, 1, 0)], margin: .1f);
        Check(!field.IsOccluded(visible, .1f), "Stale distorted visibility below the plane.");
        field.BuildDistortedReflection(observer, 2, [raised], [], clipOffset: float.NaN);
        Check(!field.IsOccluded(visible, .1f), "Invalid clipping must retain the candidate.");
    }
}

static void CheckWallGather()
{
    VerticalOccluder[] walls = [
        new(new(-20, 5), new(20, 5), 0, 1),    // both endpoints outside, segment visible
        new(new(4, 10), new(6, 10), 0, 1),
        new(new(8, 10), new(9, 10), 0, 1),      // appears at the top edge when tilted
        new(new(-1, -10), new(1, -10), 0, 1)
    ];
    var scratch = new VerticalOccluder[walls.Length];
    int count = VirtualGeometryOcclusion.Gather(walls, scratch, default, Float3.UnitZ, .5f, .6f, 0);
    Check(count == 2 && scratch[0].StartXZ.X == -20, "Rejected a crossing or boundary wall.");
    var tilted = new Float3(0,.6f,.8f);
    Check(VirtualGeometryOcclusion.Gather(walls, scratch, default, tilted, .5f, .6f, 0) == 3,
        "Pitch did not widen the horizontal wedge.");
    Check(VirtualGeometryOcclusion.Gather(walls, scratch, default, Float3.UnitZ, .5f, .6f, 3) == 3,
        "Translation was omitted from the wall margin.");
    Check(VirtualGeometryOcclusion.Gather(walls, scratch, default, Float3.UnitY, .5f, .6f, 0) == 4,
        "Straight-up view dropped panels.");
    Check(VirtualGeometryOcclusion.Gather(walls, walls, default, -Float3.UnitZ, .5f, .6f, 0) == 1
        && walls[0].StartXZ.Y == -10, "In-place reversed selection failed.");
}

static void CheckSweptOcclusion()
{
    var field = new VirtualGeometryOcclusion();
    var eye = new Float3(0, 4, 0);
    Float3[] eyes = [new(5, 7, 1), new(-1, 2, -2), new(2, 5, 3)];
    var wall = new VerticalOccluder(new(-10, 10), new(10, 10), 0, 16);
    var corner = new Float3(32, 4, 40);
    field.Build(eye, [wall], margin: .1f);
    Check(field.IsOccluded(corner, .05f), "Expected static occlusion at the corner");
    field.BuildSwept(eye, [wall], eyes, margin: .1f);
    Check(!field.IsOccluded(corner, .05f), "Moving around a wall hid a visible corner");
    Check(field.IsOccluded(new(0, 4, 40), .5f), "Swept occlusion discarded the whole wall");
    field.BuildSwept(eye, [wall], [new(0, 4, 11)]);
    Check(!field.IsOccluded(new(0, 4, 40), .05f), "An eye crossed the blocking plane");
    field.BuildSweptReflection(eye, 0, [wall], [new(0, -1, 0)]);
    Check(!field.IsOccluded(new(0, 5, 40), .05f), "An eye crossed the reflector");

    int rays = 0;
    var random = new Random(12511);
    foreach (int sign in new[] { 1, -1 })
    foreach (bool mirror in new[] { false, true })
    foreach (int bottom in new[] { 0, 4 })
    {
        int z = 10 * sign, hidden = 0;
        // At this steep angle leave multiple complete elevation cells
        // between the lintel and the roof after intersecting all eyes.
        var solid = new VerticalOccluder(new(-10, z), new(10, z), bottom, 36);
        if (mirror) field.BuildSweptReflection(eye, 0, [solid], eyes, margin: .1f);
        else field.BuildSwept(eye, [solid], eyes, margin: .1f);
        for (int i = 0; i < 4096; i++)
        {
            float distance = 12 + 64 * random.NextSingle();
            var target = new Float3((random.NextSingle() * 2.6f - 1.3f) * distance,
                random.NextSingle() * 3.75f * distance, sign * distance);
            if (!field.IsOccluded(target, .05f)) continue;
            ++hidden;
            for (int k = 0; k < 8; ++k)
            {
                float u = random.NextSingle(), v = random.NextSingle();
                var p = k == 0 ? eye : k < 4 ? eyes[k-1]
                    : (eyes[0] * u + eye * (1 - u)) * (1 - v)
                      + (eyes[1] * u + eyes[2] * (1 - u)) * v;
                if (mirror) p = new Float3(p.X, -p.Y, p.Z);
                var hit = p + (target - p) * ((z - p.Z) / (target.Z - p.Z));
                float y = mirror ? MathF.Abs(hit.Y) : hit.Y;
                Check(MathF.Abs(hit.X) <= 10 && y >= solid.Bottom && y <= solid.Top, "Swept wall failed an exact ray");
                ++rays;
            }
        }
        Check(hidden > 20, $"Only {hidden} occlusions at z={z} reflection={mirror} base={bottom}");
    }
    Console.WriteLine($"PASS {rays} exact moving-eye wall intersections including mirrors");
}

static void CheckOccludedSphereSilhouettes()
{
    // Check the full angular projection of each reported hidden sphere, not
    // just its center. Test all four edge planes from several moving eyes
    // against a single known wall at high, low and near-horizontal angles.
    var field = new VirtualGeometryOcclusion();
    var random = new Random(256092);
    int hidden = 0, outside = 0;
    float Rand(float a, float b) => a + random.NextSingle() * (b - a);
    for (int i = 0; i < 110; i++)
    {
        var (sin, cos) = MathF.SinCos(i * MathF.Tau / 110);
        var normal = new Float3(sin, 0, cos);
        var along = new Float3(cos, 0, -sin);
        var up = new Float3(0, 1, 0);
        float distance = Rand(4, 65), width = Rand(4, 33), height = Rand(3, 18);
        float center = Rand(-1.15f, 1.15f) * distance;
        var left = normal * distance - along * width;
        var right = normal * distance + along * width;
        var wall = new VerticalOccluder(new(left.X, left.Z), new(right.X, right.Z), center - height, center + height);
        Float3[] eyes = [default, new(-.84f, .51f, -.33f), new(.46f, -.27f, .32f)];
        field.BuildSwept(default, [wall], eyes, margin: 0);
        for (int j = 0; j < 1600; j++)
        {
            float z = Rand(.92f, 6f) * distance;
            float r = MathF.Pow(Rand(0, 1), 3) * (j % 4 == 0 ? z * .85f : 15f);
            var c = normal * z + along * (Rand(-1.4f, 1.4f) * width * z / distance)
                + up * ((center + Rand(-1.35f, 1.35f) * height) * z / distance);
            if (!field.IsOccluded(c, r)) { outside++; continue; }
            hidden++;
            foreach (var eye in eyes)
            {
                var d = c - eye;
                double plane = distance - Float3.Dot(eye, normal);
                double depth = Float3.Dot(d, normal);
                double x = Float3.Dot(d, along), y = d.Y;
                double u = Float3.Dot(eye, along);
                Check(depth - r >= plane - .0002, "Sphere in front of a wall was culled.");
                Check(Covers(width + u, x) && Covers(width - u, -x) &&
                      Covers(height + eye.Y - center, y) && Covers(height - eye.Y + center, -y),
                      "Occluded sphere protrudes through an edge of the blocker.");
                bool Covers(double edge, double side) =>
                    edge * depth + side * plane + .0005 >= r * Math.Sqrt(edge * edge + plane * plane);
            }
        }
    }
    Check(hidden > 16000 && outside > 16000, "Trivial projected sphere test.");
    Console.WriteLine($"PASS exact moving wall silhouettes, {hidden} occluded spheres and {outside} retained.");
}

static void CheckOcclusion()
{
    var buffer = new VirtualGeometryOcclusion();
    var eye = new Float3(0, 2, 0);
    Check(!buffer.IsOccluded(new(0, 2, 20), 1), "An uninitialized buffer hid an object.");
    for (int side = -1; side <= 1; side += 2)
    {
        // Two jambs and a lintel. Repeat on the angular wrap seam with reversed winding.
        float z = side * 10;
        VerticalOccluder[] entrance = [
            new(new(-14, z), new(-2, z), -5, 16),
            new(new(2, z), new(14, z), -5, 16),
            new(new(-2, z), new(2, z), 5, 16),
            new(new(0, z), new(0, z), 0, 100)
        ];
        buffer.Build(eye, entrance, margin:.2f);
        Check(!buffer.IsOccluded(new(0, 2, z * 2), .6f), "Entrance has been filled.");
        Check(!buffer.IsOccluded(new(4, 2, z * 2), 1.5f), "Partial doorway coverage hid an object.");
        Check(!buffer.IsOccluded(new(7, 2, z * .85f), .7f), "A nearer object was culled.");
        Check(!buffer.IsOccluded(new(10, 40, z * 2), .5f), "Skyline was cut off.");
        Check(buffer.IsOccluded(new(11, 2, z * 2), 1f), "Opaque jamb was ignored.");
        Check(buffer.IsOccluded(new(0, 15, z * 2), .1f), "Opaque lintel was ignored.");
        buffer.Build(new(0, -20, 0), entrance, margin:.2f);
        Check(!buffer.IsOccluded(new(11, 2, z * 2), 1f), "A reflected eye inherited primary visibility.");
    }
    buffer.Build(eye, []);
    Check(!buffer.IsOccluded(new(11, 2, 20), 1f), "Empty buffer retained a stale occluder.");
    Check(!buffer.MayHideCenters(new(11, 2, 20), 1f), "Empty sectors retained a stale occluder.");
    var random = new Random(7823);
    int checkedCenters = 0, visible = 0, hidden = 0;
    for (int view = 0; view < 32; view++)
    {
        eye = new Float3(2, view % 2 == 0 ? 1.5f : -3, 1);
        var walls = new VerticalOccluder[4];
        for (int j = 0; j < walls.Length; j++)
        {
            float a = 2f * MathF.PI * (j + view / 32f) / walls.Length;
            float d = 8 + j * 10;
            var middle = new Float2(eye.X + MathF.Sin(a) * d, eye.Z + MathF.Cos(a) * d);
            var side = new Float2(MathF.Cos(a) * d * .5f, -MathF.Sin(a) * d * .5f);
            walls[j] = new(middle - side, middle + side, -1, 12);
        }
        if (eye.Y > 0) buffer.Build(eye, walls);
        else buffer.BuildReflection(eye, 0, walls);
        for (int i = 0; i < 1024; ++i)
        {
            float a = 2f * MathF.PI * i / 1024;
            float d = random.NextSingle() * 70f;
            var center = eye + new Float3(MathF.Sin(a) * d, random.NextSingle() * 10, MathF.Cos(a) * d);
            float radius = random.NextSingle() * 5;
            bool mayHide = buffer.MayHideCenters(center, radius);
            for (int k = 0; k < 4; ++k)
            {
                float b = random.NextSingle() * 2f * MathF.PI;
                var sub = center + new Float3(MathF.Cos(b), 0, MathF.Sin(b)) * (k == 0 ? 0 : radius);
                bool occluded = buffer.IsOccluded(sub, random.NextSingle());
                Check(mayHide || !occluded, "A rejected sector contained an occluded cluster center");
                if (!mayHide) visible++;
                if (occluded) hidden++;
                checkedCenters++;
            }
        }
    }
    Check(visible > 10000 && hidden > 10000, "Sector classification not exercised");
    Console.WriteLine($"PASS {checkedCenters} meshlet centers, {visible} early visible, {hidden} hidden");
}

static void CheckExpansion()
{
    foreach (int count in new[] { 1, 63, 65535, 65536, 65537, 81343, 152916 })
    {
        var (x, y) = VirtualGeometryBatch.ExpansionGrid(count);
        Check(x is >= 1 and <= 65535 && y is >= 1 and <= 65535 &&
            x * y >= count && x * (y - 1) < count, $"Invalid grid for {count} clusters.");
    }
    uint[] source = [0, 1, 65535, 42, 17, 128];
    Span<uint> result = stackalloc uint[source.Length];
    foreach (uint section in new uint[] { 0, 32768, 65534 })
    {
        VirtualGeometryBatch.ExpandCpu(source, result, section);
        for (int i = 0; i < source.Length; i++)
            Check((result[i] >> 16) == section && (result[i] & 65535) == source[i], "Page-local index mismatch.");
    }
    try
    {
        VirtualGeometryBatch.ExpandCpu(source, result, 65535);
        throw new InvalidOperationException("Reserved restart index was reachable.");
    }
    catch (ArgumentOutOfRangeException) { }
}

static void CheckSelection()
{
    Float3[] triangle = [new(0, 0, 0), new(0, 0, 1), new(1, 0, 0)];
    uint[] indices = [0, 1, 2];
    using var a = new SurfaceCacheRayScene();
    using var b = new SurfaceCacheRayScene();
    static void Place(SurfaceCacheRayScene scene, int id, Float3[] triangle, uint[] indices)
    {
        var offset = new Float3(id % 6, id == 0 ? 6 : 0, id / 6);
        scene.AddOrUpdateInstance(id, triangle, indices, Float4x4.CreateTranslation(offset), Float3.One);
    }
    for (int id = 0; id < 36; id++)
    {
        Place(a, id, triangle, indices);
        Place(b, 35 - id, triangle, indices);
    }
    a.EnsureTlasBuilt();
    b.EnsureTlasBuilt();
    var picker = new SurfaceCacheSeedSelector();
    int[] Selection(SurfaceCacheRayScene scene, Float3 eye, float radius)
    {
        var selected = picker.Select(scene, eye, radius, 12);
        int[] ids = new int[selected.Length];
        for (int i = 0; i < ids.Length; i++)
            ids[i] = scene.TlasInstances[selected[i]].Id;
        return ids;
    }
    var local = Selection(a, Float3.Zero, 5);
    Check(local.Length == 12 && new HashSet<int>(local).Count == 12, "Selection count or uniqueness.");
    Check(Array.IndexOf(local, 0) < 0, "An outside mesh displaced a local mesh.");
    Check(local.AsSpan().SequenceEqual(Selection(b, Float3.Zero, 5)), "Seed order changed with insertion order.");
    var airborne = Selection(a, new Float3(0, 7, 0), 4);
    Check(airborne.Length == 12, "One high roof starved the neighborhood.");
    Check(Selection(a, new Float3(0, 200, 0), 4).Length == 12, "Missing distant fallback.");
    Check(picker.Select(a, Float3.Zero, 1, 0).IsEmpty, "Zero budget seeded a patch.");
}

static void CheckNeighborhood()
{
    using var scene = new SurfaceCacheRayScene();
    Float3[] vertices = [new(0, 0, 0), new(0, 0, 1), new(1, 0, 0)];
    uint[] indices = [0, 1, 2];
    for (int k = 0; k < 4096; k++)
    {
        var pos = new Float3(k % 64 - 32, k % 13, k / 64 - 32);
        scene.AddOrUpdateInstance(k, vertices, indices, Float4x4.CreateTranslation(pos), Float3.One);
    }
    scene.EnsureTlasBuilt();
    var picker = new SurfaceCacheSeedSelector();
    const float radius = 26;
    var candidates = new List<(float Score, int Index)>();
    for (int j = 0; j < 16; j++)
    {
        int capacity = 32 + 17 * j;
        var eye = new Float3(-26 + 3.7f * j, j, 20 - j * 2);
        candidates.Clear();
        for (int i = 0; i < scene.TlasInstances.Length; i++)
        {
            var instance = scene.TlasInstances[i];
            float dx = Math.Max(Math.Max(instance.WorldMin.X - eye.X, eye.X - instance.WorldMax.X), 0f);
            float dy = Math.Max(Math.Max(instance.WorldMin.Y - eye.Y, eye.Y - instance.WorldMax.Y), 0f);
            float dz = Math.Max(Math.Max(instance.WorldMin.Z - eye.Z, eye.Z - instance.WorldMax.Z), 0f);
            float d = dx * dx + dy * dy + dz * dz;
            if (d > radius * radius) continue;
            float score = SurfaceCacheSeedSelector.Priority(instance.Id, d, radius * radius,
                Float3.DistanceSquared(instance.WorldMin, instance.WorldMax));
            candidates.Add((score, i));
        }
        candidates.Sort(static (x, y) => y.Score.CompareTo(x.Score));
        var actual = picker.Select(scene, eye, radius, capacity);
        Check(actual.Length == capacity && candidates.Count >= capacity, "Unexpected selection length.");
        for (int i = 0; i < actual.Length; i++)
            Check(actual[i] == candidates[i].Index, $"A pruned subtree changed selection at {j}/{i}.");
    }

    var settings = new SurfaceCacheSettings(true, GiTraceMode.Software, GiQuality.Low, 1, radius, 1, 16, 2, true);
    using var gi = new SurfaceCacheGiContext(settings, scene);
    gi.BeginFrame(Float3.Zero, Float3.UnitZ);
    var next = new Float3(21, 9, 26);
    gi.PrefetchNeighborhood(next);
    Check(gi.Patches.Count == 0, "Prefetch changed visible lighting.");
    gi.BeginFrame(next, Float3.UnitZ);
    var selected = gi.SelectNeighborhood(next).ToArray();
    Check(selected.AsSpan().SequenceEqual(picker.Select(scene, next, radius, 16)), "Prefetch disagreed with a cold selection.");
    gi.PrefetchNeighborhood(next);
    foreach (int i in selected)
        scene.AddOrUpdateInstance(scene.TlasInstances[i].Id, vertices, indices,
            Float4x4.CreateTranslation(new Float3(500, 1000, 0)), Float3.One);
    scene.EnsureTlasBuilt();
    Check(gi.SelectNeighborhood(next).SequenceEqual(picker.Select(scene, next, radius, 16)), "Prefetch ignored a scene edit.");
}

static void CheckWorkingSet()
{
    var cache = new SurfaceCachePatchCache(4);
    static SurfaceCachePatchKey Key(int id) => new(id, 0, 0, 0, Float3.UnitY);
    for (int i = 0; i < 4; i++)
    {
        var k = Key(i);
        ref var patch = ref cache.GetOrAdd(in k, Float3.Zero, Float3.UnitY, out _);
        patch.Confidence = 1;
    }
    uint layout = cache.LayoutVersion, mutation = cache.MutationVersion;
    cache.MarkLightingUpdated();
    Check(layout == cache.LayoutVersion && mutation != cache.MutationVersion, "Lighting invalidated the gather grid.");
    cache.BeginWorkingSet();
    for (int i = 2; i < 6; i++) cache.Retain(Key(i));
    cache.EndWorkingSet();
    for (int i = 2; i < 6; i++) cache.GetOrAdd(Key(i), Float3.Zero, Float3.UnitY, out _);
    Check(layout != cache.LayoutVersion && cache.Count == 4, "Neighborhood failed to replace outgoing surfaces.");
    for (int i = 2; i < 6; i++)
        Check(cache.TryGet(Key(i), out var p) && p.Confidence == (i < 4 ? 1 : 0), "Retained or incoming patch was lost.");
}

static void CheckValidation()
{
    using var scene = new SurfaceCacheRayScene();
    Float3[] vertices = [Float3.Zero, Float3.UnitZ, Float3.UnitX];
    uint[] indices = [0, 1, 2];
    var settings = new SurfaceCacheSettings(true, GiTraceMode.Software, GiQuality.Low, 1, 26, 1, 16, 2, true);
    using var gi = new SurfaceCacheGiContext(settings, scene);
    void Create() => scene.AddOrUpdateInstance(2, vertices, indices, Float4x4.Identity, Float3.One);
    SurfaceCachePatchKey Seed()
    {
        Check(scene.TryGetGeometryVersion(2, out uint version), "Missing test geometry.");
        var key = new SurfaceCachePatchKey(2, 0, 0, 0, Float3.UnitY, version);
        gi.RequestPatch(key, Float3.Zero, Float3.UnitY, out bool added).Confidence = 1;
        Check(added && gi.InvalidateStaleGeometry() == 0, "Fresh patch rejected.");
        return key;
    }
    Create();
    var initial = Seed();
    gi.Patches.MarkLightingUpdated();
    for (int i = 0; i < 100; i++)
        Check(gi.InvalidateStaleGeometry() == 0 && gi.Patches.Count == 1, "Stable scene invalidated.");
    scene.RemoveInstance(2);
    Create();
    Check(gi.InvalidateStaleGeometry() == 1, "Recycled instance id retained old lighting.");
    Seed();
    gi.RequestPatch(initial, Float3.Zero, Float3.UnitY, out _);
    Check(gi.InvalidateStaleGeometry() == 1 && gi.Patches.Count == 1, "Layout change skipped validation.");
    scene.UpdateInstanceMaterial(2, Float3.UnitX, Float3.One, false);
    Check(gi.InvalidateStaleGeometry() == 1, "Material update retained old lighting.");
    Seed();
    scene.UpdateInstanceTransform(2, Float4x4.CreateTranslation(Float3.UnitY));
    Check(gi.InvalidateStaleGeometry() == 1, "Moved geometry retained old lighting.");
    Seed();
    scene.RemoveInstance(2);
    Check(gi.InvalidateStaleGeometry() == 1 && gi.Patches.Count == 0, "Missing geometry retained.");
}

static void CheckFrameLifetime()
{
    var properties = new PropertyState();
    properties.SetFloat("_FastResolve", 1);
    var uniforms = MaterialUniformPacking.PackTAA(properties, null);
    Check(System.Runtime.CompilerServices.Unsafe.SizeOf<TAAUniformsData>() == 48 &&
        System.Runtime.InteropServices.Marshal.OffsetOf<TAAUniformsData>("_FastResolve").ToInt32() == 32 &&
        uniforms._FastResolve == 1f, "TAAResolvePS uniform layout.");
    long start = RenderStats.FrameIndex;
    for (int i = 1; i <= 4; i++)
    {
        if (i != 2) RenderStats.AdvanceFrameIndex();
        RenderStats.BeginFrame();
        Check(RenderStats.FrameIndex == start + i, "One frame advanced the material snapshot index twice.");
        RenderStats.EndFrame();
    }
    Check(TAAEffect.HistoryWeight(0.95f, 0) == 0f && TAAEffect.HistoryWeight(0.95f, 1) == 0.5f &&
        TAAEffect.HistoryWeight(0.95f, 3) == 0.75f && TAAEffect.HistoryWeight(0.95f, 100) == 0.95f,
        "History weights after a cut.");
}

static void CheckProperties()
{
    var table = new GlobalPropertyTable<Float4x4>();
    static void Consistent(Float4x4 m) => Check(m.c0.X == m.c1.Y && m.c1.Y == m.c2.Z && m.c2.Z == m.c3.W,
        "Torn global shader matrix.");
    Parallel.For(0, 6, worker =>
    {
        for (int i = 0; i < 20000; i++)
        {
            if ((worker & 1) == 0)
            {
                if (i % 13 == 0) table.Clear();
                table["vp"] = new Float4x4(worker * 20000 + i);
            }
            else
            {
                if (table.TryGetValue("vp", out var m)) Consistent(m);
                foreach (var entry in table) Consistent(entry.Value);
            }
        }
    });
    table["vp"] = Float4x4.Identity;
    Check(table.TryRemove("vp", out _) && table.IsEmpty, "Property clear/remove.");
}

static void CheckBrowserShaders()
{
    const string vs = """
        #version 300 es
        layout(location = 0) in vec4 vPos;
        layout(location = 3) flat out vec3 entryPointParam_main_tint_0;
        void main() { entryPointParam_main_tint_0 = vPos.xyz; gl_Position = vPos; }
        """;
    const string ps = """
        #version 300 es
        layout(location = 3) flat in vec3 fragment_tint_0;
        layout(location = 0) out vec4 entryPointParam_main_color_0;
        layout(binding=1) uniform texture2D atlas;
        layout(binding=2) uniform sampler atlasSampler;
        void main() {
            entryPointParam_main_color_0 = texture(sampler2D(atlas, atlasSampler), fragment_tint_0.xy);
        }
        """;
    string vert = WebGL2Glsl.Prepare(vs, WebGL2GlslStage.Vertex, WebGL2GlslHost.Browser);
    string frag = WebGL2Glsl.Prepare(ps, WebGL2GlslStage.Fragment, WebGL2GlslHost.Browser);
    Check(vert.Contains("flat out vec3 xvarying_3") && frag.Contains("flat in vec3 xvarying_3") &&
        !frag.Contains("location = 3") && !vert.Contains("location = 3"), $"Broken varying link.\n{vert}\n{frag}");
    Check(frag.Contains("uniform sampler2D atlas;") && !frag.Contains("atlasSampler") &&
        frag.Contains("texture(atlas,"), $"Separate sampler lowering.\n{frag}");
    foreach (var backend in new[] { GraphicsBackend.WebGPU, GraphicsBackend.WebGL2 })
    {
        Check(StandardRenderPipeline.NeedsCanvasSrgbEncoding(backend, false, false) &&
            !StandardRenderPipeline.NeedsCanvasSrgbEncoding(backend, false, true) &&
            !StandardRenderPipeline.NeedsCanvasSrgbEncoding(backend, true, false), "Canvas transfer function.");
    }
    Check(!StandardRenderPipeline.NeedsCanvasSrgbEncoding(GraphicsBackend.Vulkan, false, false),
        "Native presentation acquired an extra conversion.");
}
