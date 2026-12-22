// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

/// <summary>
/// Backing storage contract for <see cref="PlayerPrefs"/>. Platform hosts (for example Browser /
/// mini-game adapters) or tests may install a custom implementation via
/// <see cref="PlayerPrefs.ConfigureStore"/>.
/// </summary>
public interface IPlayerPrefsStore
{
    void SetInt(string key, int value);
    int GetInt(string key, int defaultValue);
    void SetFloat(string key, float value);
    float GetFloat(string key, float defaultValue);
    void SetString(string key, string value);
    string GetString(string key, string defaultValue);
    bool HasKey(string key);
    void DeleteKey(string key);
    void DeleteAll();
    void Save();
}

/// <summary>
/// Stores and accesses player preferences between game sessions, aligned with Unity's
/// <c>PlayerPrefs</c> API and strict per-key typing semantics.
/// </summary>
public static class PlayerPrefs
{
    private static readonly object Gate = new();
    private static readonly FilePlayerPrefsStore DefaultStore = new();
    private static IPlayerPrefsStore s_store = DefaultStore;

    /// <summary>Sets a single integer value for the preference identified by <paramref name="key"/>.</summary>
    public static void SetInt(string key, int value)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (Gate)
            s_store.SetInt(key, value);
    }

    /// <summary>Returns the integer value for <paramref name="key"/>, or <c>0</c> if absent or a different type.</summary>
    public static int GetInt(string key) => GetInt(key, 0);

    /// <summary>
    /// Returns the integer value for <paramref name="key"/>, or <paramref name="defaultValue"/> if
    /// absent or stored as a different type.
    /// </summary>
    public static int GetInt(string key, int defaultValue)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (Gate)
            return s_store.GetInt(key, defaultValue);
    }

    /// <summary>Sets a single floating-point value for the preference identified by <paramref name="key"/>.</summary>
    public static void SetFloat(string key, float value)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (Gate)
            s_store.SetFloat(key, value);
    }

    /// <summary>Returns the float value for <paramref name="key"/>, or <c>0f</c> if absent or a different type.</summary>
    public static float GetFloat(string key) => GetFloat(key, 0f);

    /// <summary>
    /// Returns the float value for <paramref name="key"/>, or <paramref name="defaultValue"/> if
    /// absent or stored as a different type.
    /// </summary>
    public static float GetFloat(string key, float defaultValue)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (Gate)
            return s_store.GetFloat(key, defaultValue);
    }

    /// <summary>
    /// Sets a single string value for the preference identified by <paramref name="key"/>.
    /// A <c>null</c> value is stored as <see cref="string.Empty"/>.
    /// </summary>
    public static void SetString(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        string normalized = value ?? string.Empty;
        lock (Gate)
            s_store.SetString(key, normalized);
    }

    /// <summary>
    /// Returns the string value for <paramref name="key"/>, or <see cref="string.Empty"/> if absent
    /// or stored as a different type.
    /// </summary>
    public static string GetString(string key) => GetString(key, string.Empty);

    /// <summary>
    /// Returns the string value for <paramref name="key"/>, or <paramref name="defaultValue"/> if
    /// absent or stored as a different type.
    /// </summary>
    public static string GetString(string key, string defaultValue)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (Gate)
            return s_store.GetString(key, defaultValue);
    }

    /// <summary>Returns <c>true</c> if <paramref name="key"/> exists in preferences regardless of type.</summary>
    public static bool HasKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (Gate)
            return s_store.HasKey(key);
    }

    /// <summary>Removes <paramref name="key"/> and its value from preferences if present.</summary>
    public static void DeleteKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (Gate)
            s_store.DeleteKey(key);
    }

    /// <summary>Removes all keys and values from preferences in the active store scope.</summary>
    public static void DeleteAll()
    {
        lock (Gate)
            s_store.DeleteAll();
    }

    /// <summary>Writes all modified preferences to persistent storage.</summary>
    public static void Save()
    {
        lock (Gate)
            s_store.Save();
    }

    /// <summary>Replaces the active backing store until the returned scope is disposed.</summary>
    public static IDisposable ConfigureStore(IPlayerPrefsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        IPlayerPrefsStore previous;
        lock (Gate)
        {
            previous = s_store;
            s_store = store;
        }
        return new StoreScope(store, previous);
    }

    /// <summary>
    /// Best-effort auto-save used by application pause/close/exit-play-mode lifecycle hooks.
    /// Logs a warning instead of throwing so teardown paths can finish cleanly.
    /// </summary>
    internal static void SaveSilently()
    {
        try
        {
            Save();
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[PlayerPrefs] Auto-save failed: {ex.Message}");
        }
    }

    /// <summary>Test seam: drops in-memory state in the default file store and restores it as active.</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            DefaultStore.ResetCache();
            s_store = DefaultStore;
        }
    }

    /// <summary>Test seam: clears only the default file store's in-memory cache so the next read reloads from disk.</summary>
    internal static void ClearCacheForTests()
    {
        lock (Gate)
            DefaultStore.ResetCache();
    }

    private sealed class StoreScope(IPlayerPrefsStore registered, IPlayerPrefsStore previous) : IDisposable
    {
        private IPlayerPrefsStore? _registered = registered;

        public void Dispose()
        {
            IPlayerPrefsStore? registered = System.Threading.Interlocked.Exchange(ref _registered, null);
            if (registered is null)
                return;

            lock (Gate)
            {
                if (ReferenceEquals(s_store, registered))
                    s_store = previous;
            }
        }
    }
}
