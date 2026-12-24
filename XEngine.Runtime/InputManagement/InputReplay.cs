using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>One deterministic input event applied at a simulation frame boundary.</summary>
public sealed record InputReplayEvent(
    long Frame,
    string Action,
    string? Key = null,
    int? MouseButton = null,
    int? GamepadIndex = null,
    string? GamepadButton = null,
    int? Axis = null,
    float? X = null,
    float? Y = null,
    float? Value = null);

/// <summary>Loads and applies a JSON input script without depending on a platform input backend.</summary>
public sealed class InputReplay
{
    private readonly IReadOnlyList<InputReplayEvent> _events;
    private readonly string _scriptHash;
    private int _next;

    private InputReplay(IReadOnlyList<InputReplayEvent> events, string scriptHash)
    {
        _events = events;
        _scriptHash = scriptHash;
    }

    public IReadOnlyList<InputReplayEvent> Events => _events;
    public int EventCount => _events.Count;
    /// <summary>SHA-256 of the exact input-script bytes used for this replay.</summary>
    public string ScriptHash => _scriptHash;

    public static InputReplay Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] sourceBytes = File.ReadAllBytes(path);
        // JsonDocument.Parse(ReadOnlySpan<byte>) expects the first byte to be a JSON token and
        // does not consume a UTF-8 BOM. Project-generated replay files are written with the
        // platform's standard UTF-8 encoding, which may include that BOM. Keep hashing the exact
        // source bytes while skipping only the optional marker for parsing.
        ReadOnlySpan<byte> jsonBytes = sourceBytes;
        if (jsonBytes.Length >= 3 && jsonBytes[0] == 0xEF && jsonBytes[1] == 0xBB && jsonBytes[2] == 0xBF)
            jsonBytes = jsonBytes[3..];
        using JsonDocument document = JsonDocument.Parse(jsonBytes.ToArray());
        JsonElement source = document.RootElement;
        if (source.ValueKind == JsonValueKind.Object && source.TryGetProperty("events", out JsonElement events))
            source = events;
        if (source.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Input script must be an array or an object with an events array.");

        var parsed = new List<InputReplayEvent>();
        long previousFrame = -1;
        foreach (JsonElement item in source.EnumerateArray())
        {
            InputReplayEvent? value = item.Deserialize(InputReplayJsonContext.Default.InputReplayEvent);
            if (value is null || value.Frame < 0 || string.IsNullOrWhiteSpace(value.Action))
                throw new InvalidDataException("Each input event requires a non-negative frame and action.");
            if (value.Frame < previousFrame)
                throw new InvalidDataException("Input events must be ordered by non-decreasing frame number.");
            parsed.Add(value);
            previousFrame = value.Frame;
        }
        string hash = Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant();
        return new InputReplay(parsed, hash);
    }

    /// <summary>Returns the exact-byte SHA-256 used by <see cref="ScriptHash"/>.</summary>
    public static string ComputeHash(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    }

    public void Reset() => _next = 0;

    /// <summary>Queues all events for a frame. Input.UpdateActions consumes them at the frame boundary.</summary>
    public void ApplyFrame(long frame)
    {
        while (_next < _events.Count && _events[_next].Frame <= frame)
        {
            InputReplayEvent item = _events[_next++];
            if (item.Frame != frame) continue;
            Apply(item);
        }
    }

    private static void Apply(InputReplayEvent item)
    {
        string action = item.Action.Trim().ToLowerInvariant();
        if (action is "reset")
        {
            InputInjector.Reset();
            return;
        }

        if (item.Key is not null)
        {
            if (!Enum.TryParse(item.Key, true, out KeyCode key))
                throw new InvalidDataException($"Unknown key '{item.Key}'.");
            switch (action)
            {
                case "press": InputInjector.QueuePress(key); return;
                case "release": InputInjector.QueueRelease(key); return;
                case "tap": InputInjector.QueueTap(key); return;
            }
        }

        if (item.MouseButton is int mouse)
        {
            if (action is "press" or "release")
            {
                InputInjector.QueueMouseButton(mouse, action == "press");
                return;
            }
        }

        if (action is "mouse" or "mousemove" or "mouse-position" or "move-mouse")
        {
            if (item.X.HasValue || item.Y.HasValue)
            {
                InputInjector.QueueMousePosition(new Int2(
                    (int)MathF.Round(item.X ?? 0f), (int)MathF.Round(item.Y ?? 0f)));
                return;
            }
        }

        if (item.GamepadButton is not null)
        {
            if (!Enum.TryParse(item.GamepadButton, true, out GamepadButton button))
                throw new InvalidDataException($"Unknown gamepad button '{item.GamepadButton}'.");
            if (action is "press" or "release")
            {
                InputInjector.QueueGamepadButton(item.GamepadIndex ?? 0, button, action == "press");
                return;
            }
        }

        if (item.Axis is int axis)
        {
            int index = item.GamepadIndex ?? 0;
            if (item.X.HasValue || item.Y.HasValue)
            {
                InputInjector.QueueGamepadAxis(index, axis, new Float2(item.X ?? 0f, item.Y ?? 0f));
                return;
            }
            if (item.Value.HasValue)
            {
                InputInjector.QueueGamepadTrigger(index, axis, item.Value.Value);
                return;
            }
        }

        throw new InvalidDataException($"Unsupported input event action '{item.Action}'.");
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(InputReplayEvent))]
internal partial class InputReplayJsonContext : JsonSerializerContext { }
