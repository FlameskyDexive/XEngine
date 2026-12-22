namespace XEngine.Clay.Formats.Fbx;

/// <summary>Nominal FPS from FBX declarations. Does not affect KTime-to-second conversion.</summary>
internal static class FbxFrameRate
{
    // Autodesk FbxTime::EMode values; NTSC/film modes retain nominal fractional rates.
    // https://help.autodesk.com/cloudhelp/2020/ENU/FBX-Developer-Help/files/cpp_ref/FBX_Developer_Help_cpp_ref_class_fbx_time_html.html
    public static float Read(FbxPropertyTable settings)
    {
        var mode = settings.GetRaw("TimeMode");
        if (mode is not { Length: 1 } || mode[0].Type is not
            (FbxPropertyType.Int16 or FbxPropertyType.Int32 or FbxPropertyType.Int64))
            return 0f;
        return mode[0].IntegerValue switch
        {
            1 => 120f,
            2 => 100f,
            3 => 60f,
            4 => 50f,
            5 => 48f,
            6 or 7 => 30f,
            8 or 9 => 30000f / 1001f,
            10 => 25f,
            11 => 24f,
            12 => 1000f,
            13 => 24000f / 1001f,
            14 => ReadCustom(settings),
            15 => 96f,
            16 => 72f,
            17 => 60000f / 1001f,
            18 => 120000f / 1001f,
            _ => 0f, // Default/global and future modes have no self-contained declaration.
        };
    }

    private static float ReadCustom(FbxPropertyTable settings)
    {
        var custom = settings.GetRaw("CustomFrameRate");
        if (custom is not { Length: 1 } || custom[0].Type is not
            (FbxPropertyType.Int16 or FbxPropertyType.Int32 or FbxPropertyType.Int64
            or FbxPropertyType.Float or FbxPropertyType.Double))
            return 0f;
        float rate = custom[0].AsFloat();
        return float.IsFinite(rate) && rate > 0f ? rate : 0f;
    }
}
