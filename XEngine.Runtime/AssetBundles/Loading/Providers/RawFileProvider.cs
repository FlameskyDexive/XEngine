// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Text;

using XEngine.Runtime.Resources;

namespace XEngine.Runtime.AssetBundles;

/// <summary>
/// Provider that loads a raw byte/text payload from its bundle via <see cref="TextAsset"/>.
/// Enables configs, navigation mesh binaries, hotfix DLL/PDB payloads, and raw text files to be
/// consumed through <see cref="RawFileHandle"/>.
/// </summary>
internal sealed class RawFileProvider : AssetProviderBase
{
    private AsyncOperationBase<EngineObject?>? _loadAssetOp;

    public byte[] RawBytes { get; private set; } = Array.Empty<byte>();
    public string? CachedText { get; private set; }

    public RawFileProvider(AssetManager manager, string providerKey, AssetLoadInfo info)
        : base(manager, providerKey, info) { }

    protected override void ProcessBundleHandle()
    {
        var handle = LoadedBundleHandle;
        if (handle == null) { SetError("Bundle handle was null after load."); return; }

        if (_loadAssetOp == null)
        {
            _loadAssetOp = handle.LoadAssetAsync(Info.AssetGuid, typeof(TextAsset));
        }

        if (!_loadAssetOp.IsDone)
        {
            if (IsWaitForCompletion) _loadAssetOp.WaitForCompletion();
            else return;
        }

        if (_loadAssetOp.Status == EOperationStatus.Failed)
        {
            SetError(_loadAssetOp.Error ?? "raw file load failed");
            return;
        }

        if (_loadAssetOp.Result is not TextAsset textAsset)
        {
            SetError($"Raw file asset '{Info.Address}' did not deserialize as TextAsset.");
            return;
        }

        RawBytes = textAsset.Bytes;
        CachedText = null;
        SetResult();
    }

    public string GetText()
    {
        if (CachedText != null) return CachedText;
        if (RawBytes.Length == 0) return CachedText = string.Empty;

        int offset = 0;
        if (RawBytes.Length >= 3 && RawBytes[0] == 0xEF && RawBytes[1] == 0xBB && RawBytes[2] == 0xBF)
            offset = 3;
        return CachedText = Encoding.UTF8.GetString(RawBytes, offset, RawBytes.Length - offset);
    }

    public RawFileHandle CreateHandle() => CreateHandle<RawFileHandle>(p => new RawFileHandle((RawFileProvider)p));
}
