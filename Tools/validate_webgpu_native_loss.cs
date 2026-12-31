#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false
#:property AllowUnsafeBlocks=true

// Runs in an isolated process with the pinned Windows queue fix. Never use
// this test with a stock library whose queue error handler aborts the process.
using System.Runtime.InteropServices;
using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Backends.WebGPU.Native;
using XEngine.Runtime.RHI;

if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
{
    Console.WriteLine("SKIP native queue-loss fixture requires Windows x64.");
    return;
}

bool host = args.Contains("--host");
var candidates = Array.FindAll(args, x => !x.StartsWith("--", StringComparison.Ordinal));
if (candidates.Length > 1) throw new ArgumentException("Specify a single patched candidate.");
bool custom = candidates.Length == 1;
if (GraphicsDeviceLossState.IsDeviceLoss(new InvalidOperationException("Failed storage buffer validation")) ||
    !GraphicsDeviceLossState.IsDeviceLoss(new InvalidOperationException("render thread",
        new InvalidOperationException("vkWaitForFences returned ErrorDeviceLost"))))
    throw new Exception("Loss classification changed.");
string dll = Path.GetFullPath(custom ? candidates[0] :
    "ThirdParty/wgpu-native/runtimes/win-x64/native/wgpu_native.dll");
using (var bytes = File.OpenRead(dll))
{
    string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    if (!custom && sha != "FCDDEAE55BA809B3488884EAA863B63CAA8853ABAD81438D932F8036DF87AC6B")
        throw new InvalidOperationException("The pinned Windows runtime changed. Verify the queue patch before testing.");
    if (host && (sha == "6279CCFFF4C23201CAD48553CA3D5BF4B46239B9895CAFFC27FA219C052882A4" ||
        sha == "F5EA39F03A9E73F5934DAF13B23B9FDC2D27EF13F8AE87239ECD53AB28941199"))
        throw new InvalidOperationException("This library still aborts during surface texture release.");
    if (sha == "5E26249C40DCDAC43F5ADCA3195FCF40E4EC6C67472B38510165F411FCC198E7")
        throw new InvalidOperationException("The unmodified v29.0.1.1 library cannot report submission errors.");
}

nint native = NativeLibrary.Load(dll);
NativeLibrary.SetDllImportResolver(typeof(WebGPUGraphicsDevice).Assembly, (name, _, _) =>
    name == WebGPUNative.NativeLibraryName ? native : 0);
unsafe
{
    var destroy = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(native, "wgpuDeviceDestroy");
    using var d = new WebGPUGraphicsDevice(new GraphicsDeviceOptions());
    d.Initialize(null);
    d.BeginFrame();
    nint encoder = WebGPUNative.wgpuDeviceCreateCommandEncoder(d.NativeDevice, null);
    if (encoder == 0 || !d.SubmitEncoder(ref encoder, false) || d.PendingCommands != 1 || d.IsDeviceLost)
        throw new Exception("Expected an unsubmitted command on a live device.");

    // Invalidate only this test's logical device between finish and submit.
    // This does not trigger a TDR or disturb other applications.
    destroy(d.NativeDevice);
    if (d.IsDeviceLost) throw new Exception("The fixture needs a loss first observed at submission.");
    try
    {
        d.EndFrame();
        throw new Exception("Submission unexpectedly succeeded.");
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains("WebGPU device lost"))
    {
        if (!d.IsDeviceLost || d.PendingCommands != 0 || d.SubmissionCount != 0)
            throw new Exception("Queue failure retained pending command ownership.");
    }
    d.Dispose();

    using var replacement = new WebGPUGraphicsDevice(new GraphicsDeviceOptions());
    replacement.Initialize(null);
    replacement.BeginFrame();
    encoder = WebGPUNative.wgpuDeviceCreateCommandEncoder(replacement.NativeDevice, null);
    if (!replacement.SubmitEncoder(ref encoder, true) || replacement.IsDeviceLost)
        throw new Exception("Replacement could not submit.");
    replacement.EndFrame();
}
Console.WriteLine("PASS native submit reports loss after device destruction and a fresh device can immediately submit.");

// Exercise the actual desktop host in a separate hidden process. Force
// synchronous frame retirement so the failed frame has a definite result.
if (host)
{
    string at = Array.Find(args, x => x.StartsWith("--loss-at=", StringComparison.Ordinal))?[10..] ?? "submit";
    if (at is not ("submit" or "present" or "acquire" or "resize"))
        throw new ArgumentException("Unknown loss phase.");
    int owner = Environment.CurrentManagedThreadId;
    GraphicsBackendSelection.Preferred = GraphicsBackend.WebGPU;
    Graphics.MaxQueuedFrames = 0;
    var game = new Host { StartHidden = true };
    game.InitializePlatformHost("XEngine WebGPU loss test", 128, 96);
    int callbacks = 0, pending = -1, failedFrame = -1, presentations = 0;
    bool threaded = false, lost = false, diagnostics = false;
    Window.Load += () =>
    {
        // Do not persist a synthetic driver incident in the user's crash log.
        Game.OnGpuDeviceLost = error =>
        {
            ++callbacks;
            diagnostics = Environment.CurrentManagedThreadId == owner &&
                error is InvalidOperationException operation && GraphicsDeviceLossState.IsDeviceLoss(operation);
            lost = Graphics.IsDeviceLost && !Application.IsPlaying;
            pending = ((WebGPUGraphicsDevice)Graphics.BackendDevice!).PendingCommands;
        };
    };
    Window.PostPresent += _ =>
    {
        presentations++;
        if (presentations == 1 && at is "acquire" or "resize")
        {
            failedFrame = presentations;
            var gpu = (WebGPUGraphicsDevice)Graphics.BackendDevice!;
            unsafe
            {
                var destroy = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(native, "wgpuDeviceDestroy");
                destroy(gpu.NativeDevice);
            }
            if (at == "resize") Graphics.Resize(136, 100);
        }
    };
    Window.Load += () => threaded = Graphics.HasDedicatedRenderThread;
    Window.PostRender += _ =>
    {
        if (failedFrame != -1) throw new Exception("A failed host kept drawing.");
        if (Graphics.Device is RenderThreadGraphicsDevice worker)
        {
            threaded = true;
            worker.DrainSubmittedCommands();
        }
        var gpu = (WebGPUGraphicsDevice)Graphics.BackendDevice!;
        unsafe
        {
            nint encoder = WebGPUNative.wgpuDeviceCreateCommandEncoder(gpu.NativeDevice, null);
            if (encoder == 0 || !gpu.SubmitEncoder(ref encoder, false) || gpu.PendingCommands == 0)
                throw new Exception("No queued commands to invalidate.");
            if (at == "present") gpu.WaitIdle();
            failedFrame = presentations;
            var destroy = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(native, "wgpuDeviceDestroy");
            destroy(gpu.NativeDevice);
        }
    };
    Window.Start();
    if (!diagnostics || callbacks != 1 || !lost || pending != 0 || failedFrame != presentations ||
        Window.PresentCount != 0 || Graphics.Device != null || Graphics.DeviceLostHandler != null ||
        Graphics.DeviceLossReported || threaded != Graphics.ResolveRenderThreadPreference(true))
        throw new Exception($"Failed host shutdown: diagnostics={diagnostics} callbacks={callbacks} lost={lost} " +
            $"pending={pending} presentations={presentations} failedFrame={failedFrame} threaded={threaded}");
    Console.WriteLine($"PASS host notification, failed presentation, queue release and shutdown (threaded={threaded}, phase={at}).");
}

sealed class Host : Game { }
