using System;
using XEngine.Echo;

namespace XEngine.Editor.Importers;

public partial class EditorModelImporter
{
    // Echo's numeric accessors also convert strings/bools; validate the tag first.
    internal static bool TryReadSmoothingAngle(EchoObject raw, out float angle)
    {
        angle = 60;
        if (raw.TagType is not (EchoType.Byte or EchoType.sByte or EchoType.Short
            or EchoType.Int or EchoType.Long or EchoType.UShort or EchoType.UInt
            or EchoType.ULong or EchoType.Float or EchoType.Double or EchoType.Decimal)) return false;
        double value = raw.DoubleValue;
        if (!double.IsFinite(value) || value is < 0 or > 180) return false;
        angle = (float)value;
        return true;
    }
}
