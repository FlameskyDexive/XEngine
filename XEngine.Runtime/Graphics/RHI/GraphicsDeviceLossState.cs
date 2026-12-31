// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.RHI;

/// <summary>Small deterministic state machine for terminal GPU device loss.</summary>
public sealed class GraphicsDeviceLossState
{
    // Native callbacks can run on a driver thread. Publish the diagnostic
    // together with the terminal flag and keep repeated notifications idempotent.
    private sealed record Loss(string Operation, string Result);
    private volatile Loss? _loss;
    public bool IsLost => _loss != null;
    public int LossCount => IsLost ? 1 : 0;
    public string LastOperation => _loss?.Operation ?? string.Empty;
    public string LastResult => _loss?.Result ?? string.Empty;

    // Some backends surface a native status before their loss flag is
    // visible. Keep matching narrowly scoped to terminal GPU errors.
    public static bool IsDeviceLoss(InvalidOperationException error)
    {
        for (Exception? cause = error; cause != null; cause = cause.InnerException)
        {
            string text = cause.Message;
            if (text.Contains("ErrorDeviceLost", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("VK_ERROR_DEVICE_LOST", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Vulkan device loss", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Vulkan device is lost", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Graphics device is lost", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("WebGPU device lost", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public bool RecordLoss(string operation, string result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(result);
        _loss = new Loss(operation, result);
        return true;
    }

    public void ThrowIfLost()
    {
        if (_loss is { } loss)
            throw new InvalidOperationException(
                $"Graphics device is lost; refusing GPU operation. operation={loss.Operation}, result={loss.Result}, losses=1.");
    }
}
