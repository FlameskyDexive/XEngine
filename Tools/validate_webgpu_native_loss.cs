#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false
#:property AllowUnsafeBlocks=true

// Runs in an isolated process with the pinned Windows queue fix. Never use
// this test with a stock library whose queue error handler aborts the process.
using System.Runtime.InteropServices;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Backends.WebGPU.Native;
using XEngine.Runtime.RHI;

if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
{
    Console.WriteLine("SKIP native queue-loss fixture requires Windows x64.");
    return;
}

string dll = Path.GetFullPath(args.Length == 1 ? args[0] :
    "ThirdParty/wgpu-native/runtimes/win-x64/native/wgpu_native.dll");
using (var bytes = File.OpenRead(dll))
{
    string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    if (args.Length == 0 && sha != "6279CCFFF4C23201CAD48553CA3D5BF4B46239B9895CAFFC27FA219C052882A4")
        throw new InvalidOperationException("The pinned Windows runtime changed. Verify the queue patch before testing.");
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
