// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.AssetBundles;

/// <summary>
/// Handle for a raw binary/text file load obtained from <see cref="AssetPackage.LoadRawFileAsync(string)"/>.
/// Call <see cref="AssetHandleBase.Release"/> when finished with the payload.
/// </summary>
public sealed class RawFileHandle : AssetHandleBase
{
    private readonly RawFileProvider _provider;

    internal RawFileHandle(RawFileProvider provider) : base(provider) => _provider = provider;

    /// <summary>The asset's GUID.</summary>
    public Guid AssetGuid => _provider.Info.AssetGuid;

    /// <summary>The asset's addressable location or path.</summary>
    public string Address => _provider.Info.Address;

    /// <summary>Returns the raw byte array loaded for this file.</summary>
    public byte[] GetRawFileData() => _provider.RawBytes;

    /// <summary>Returns the UTF-8 decoded text (stripping any leading UTF-8 BOM).</summary>
    public string GetRawFileText() => _provider.GetText();
}
