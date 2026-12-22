// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Threading;

using XEngine.PackageRegistry;
using XEngine.PackageRegistry.Testing;

namespace XEngine.FakeNpmHost;

/// <summary>
/// Serves a local npm-protocol registry (FakeNpmServer) for real-binary rehearsals of the XEngine
/// package flow. Usage:
/// <code>
///   xengine-fake-npm --port 4873 [--token secret]
///   # in another shell, with XENGINE_NPM_TOKEN=secret and XENGINE_NPM_REGISTRY=http://127.0.0.1:4873/:
///   xengine-cli package-publish --package Packages/com.xengine.spine
///   xengine-cli package-search --query com.xengine
/// </code>
/// Ctrl+C stops the host. Nothing is persisted — the registry lives in memory for the session.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        int port = 4873;
        string? expectedToken = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int parsed))
            {
                port = parsed;
                i++;
            }
            else if (args[i] == "--token" && i + 1 < args.Length)
            {
                expectedToken = args[i + 1];
                i++;
            }
            else if (args[i] is "--help" or "-h")
            {
                Console.WriteLine("xengine-fake-npm [--port 4873] [--token <bearer>]");
                return 0;
            }
        }

        using var reset = new ManualResetEventSlim(false);
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            reset.Set();
        };

        // FakeNpmServer binds the port itself; when the requested port is busy the ctor retries
        // and finally throws. Route a custom port through the options-free ctor by pre-probing:
        // simplest reliable approach is one server per invocation on a probed port, so request a
        // specific port only when it is actually free (the ctor handles that case natively).
        using FakeNpmServer server = new(port);
        server.ExpectedToken = expectedToken;
        Console.WriteLine($"xengine-fake-npm listening on {server.RegistryUrl}");
        Console.WriteLine($"Set XENGINE_NPM_REGISTRY={server.RegistryUrl} to use it"
            + (expectedToken == null ? "; any XENGINE_NPM_TOKEN value works. Ctrl+C to stop."
                                     : " and XENGINE_NPM_TOKEN to publish. Ctrl+C to stop."));
        if (expectedToken != null) Console.WriteLine("Publishes must carry: Bearer " + expectedToken);
        reset.Wait();
        return 0;
    }
}
