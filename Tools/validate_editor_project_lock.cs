#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_editor_project_lock.cs
// Keep the first process alive throughout. A process exit would hide a leaked handle.
using XEngine.Async;
using XEngine.Editor.Build;
using XEngine.Editor.Core;
using XEngine.Editor.Core.BugReport;
using XEngine.Editor.Projects;

Environment.SetEnvironmentVariable("XENGINE_NO_CRASH_DIALOG", "1");
XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var root = Directory.CreateTempSubdirectory("xengine-lock-");
try
{
    Directory.CreateDirectory(Path.Combine(root.FullName, "Assets"));
    Project.Open(root.FullName, exclusive: true).SetActive(addToRecent: false);
    ExpectCommandFailures();
    ReportCrash(terminating: false);
    ExpectLocked("recoverable exception");
    var worker = new Thread(() => ReportCrash(terminating: true));
    worker.Start();
    worker.Join();
    ExpectLocked("worker exception while the editor is running");
    using (PlayerBuildLifecycle.Begin())
    {
        ReportCrash(terminating: true);
        ExpectLocked("build in progress");
    }

    ReportCrash(terminating: true, "main thread failure");
    string[] reports = Directory.GetFiles(Path.Combine(root.FullName, "Logs", "Crashes"), "crash-*.txt");
    if (!Array.Exists(reports, file => File.ReadAllText(file).Contains("main thread failure")))
        throw new InvalidOperationException("Missing project crash report.");
    ProjectDirectoryLease.Acquire(root.FullName).Dispose();

    Project.CloseCurrent();
    Project.Open(root.FullName, exclusive: true).SetActive(addToRecent: false);
    new EditorApplication().CloseProjectOnExit();
    using var reopened = ProjectDirectoryLease.Acquire(root.FullName);
    Console.WriteLine("Project lock checks passed.");
}
finally
{
    Project.CloseCurrent();
    root.Delete(recursive: true);
}

static void ReportCrash(bool terminating, string message = "lock test")
    => CrashHandler.OnUnhandledException(AppDomain.CurrentDomain,
        new UnhandledExceptionEventArgs(new InvalidOperationException(message), terminating));

void ExpectCommandFailures()
{
    using var errors = new StringWriter();
    TextWriter previous = Console.Error;
    int code = Environment.ExitCode;
    try
    {
        Console.SetError(errors);
        if (XEngine.Editor.Program.TryOpenBuildProject(root.FullName, out _))
            throw new Exception("Build acquired a live editor's lease.");
        ExpectLocked("failed command-line build");

        Environment.ExitCode = 0;
        XEngine.Editor.Program.RunAndroidToolchainCommand(() =>
            throw new InvalidOperationException("dry-run failed: XA5207"));
        if (Environment.ExitCode == 0 || !errors.ToString().Contains("XA5207"))
            throw new Exception("A failed Android probe must return its diagnostic and a failure exit code.");

        // Do not turn arbitrary editor faults into ordinary SDK errors.
        bool propagated = false;
        try { XEngine.Editor.Program.RunAndroidToolchainCommand(() => throw new NullReferenceException()); }
        catch (NullReferenceException) { propagated = true; }
        if (!propagated) throw new Exception("Unexpected editor fault was suppressed.");
    }
    finally
    {
        Console.SetError(previous);
        Environment.ExitCode = code;
    }
}

void ExpectLocked(string phase)
{
    try { using var lease = ProjectDirectoryLease.Acquire(root.FullName); }
    catch (InvalidOperationException ex) when (HubSession.IsLeaseConflict(ex)) { return; }
    throw new InvalidOperationException($"Lost project lock during {phase}.");
}
