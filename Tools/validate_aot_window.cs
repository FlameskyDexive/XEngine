#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property PublishAot=true

// dotnet publish Tools/validate_aot_window.cs -o Build/AotWindow
// Run the published executable. No window or display server is needed.
using Silk.NET.Input;
using Silk.NET.Windowing;

// Even on CoreCLR, don't let Silk's assembly discovery hide a missing registration.
Window.ShouldLoadFirstPartyPlatforms(false);
InputWindowExtensions.ShouldLoadFirstPartyPlatforms(false);
_ = XEngine.Runtime.Window.InternalWindow;

if (!Window.Platforms.Any(p => p.GetType().Assembly == typeof(Silk.NET.Windowing.Glfw.GlfwWindowing).Assembly))
    throw new InvalidOperationException("Missing GLFW window platform.");
if (!InputWindowExtensions.Platforms.Any(p => p.GetType().Assembly == typeof(Silk.NET.Input.Glfw.GlfwInput).Assembly))
    throw new InvalidOperationException("Missing GLFW input platform.");
Console.WriteLine("Desktop window and input registration passed.");
