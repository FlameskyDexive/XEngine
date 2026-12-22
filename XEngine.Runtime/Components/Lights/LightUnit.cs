// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.Rendering;

namespace XEngine.Runtime
{
    /// <summary>
    /// Photometric unit used to author <see cref="Light.Intensity"/> (Unity 7000.0.0b1 / URP 17.7 parity).
    /// <see cref="Unitless"/> preserves legacy uncalibrated scene intensities unchanged.
    /// </summary>
    public enum LightUnit : byte
    {
        /// <summary>Uncalibrated engine intensity (default for backwards compatibility).</summary>
        Unitless = 0,
        /// <summary>Luminous flux (lm) — total emitted light power integrated over solid angle.</summary>
        Lumen = 1,
        /// <summary>Luminous intensity (cd = lm/sr) — native physical unit for punctual lights.</summary>
        Candela = 2,
        /// <summary>Illuminance (lx = lm/m^2) — native physical unit for directional lights, or punctual lights at <see cref="Light.LuxAtDistance"/>.</summary>
        Lux = 3,
        /// <summary>Luminance (cd/m^2) — physical unit for area light emitters.</summary>
        Nits = 4,
        /// <summary>Exposure value at ISO 100 (EV100, K=12.5 calibration constant).</summary>
        Ev100 = 5,
    }
}

namespace XEngine.Runtime.Rendering
{
    /// <summary>
    /// Photometric unit conversion utilities matching Unity 7000.0.0b1 Core RP <c>LightUnitUtils</c>.
    /// </summary>
    public static class LightUnitUtils
    {
        /// <summary>Solid angle of a full sphere in steradians (<c>4 * pi</c>).</summary>
        public const float SphereSolidAngle = 4.0f * MathF.PI;

        /// <summary>ISO 2720 reflected-light meter calibration constant (K = 12.5).</summary>
        public const float LightMeterCalibrationConstant = 12.5f;

        // log2(100 / 12.5) = log2(8) = 3.0f
        private static readonly float s_luminanceToEvFactor = MathF.Log2(100.0f / LightMeterCalibrationConstant);
        private static readonly float s_evToLuminanceFactor = -s_luminanceToEvFactor;

        /// <summary>Returns the native physical light unit for the specified <paramref name="lightType"/>.</summary>
        public static LightUnit GetNativeLightUnit(LightType lightType) => lightType switch
        {
            LightType.Directional => LightUnit.Lux,
            LightType.Point or LightType.Spot => LightUnit.Candela,
            _ => throw new ArgumentOutOfRangeException(nameof(lightType), lightType, "Unsupported light type."),
        };

        /// <summary>Returns true when <paramref name="unit"/> is valid for <paramref name="lightType"/>.</summary>
        public static bool IsLightUnitSupported(LightType lightType, LightUnit unit)
        {
            if (unit == LightUnit.Unitless)
                return true;

            return lightType switch
            {
                LightType.Directional => unit == LightUnit.Lux,
                LightType.Point or LightType.Spot => unit is LightUnit.Lumen or LightUnit.Candela or LightUnit.Lux or LightUnit.Ev100,
                _ => false,
            };
        }

        /// <summary>Solid angle of an omnidirectional point light (<c>4 * pi</c> steradians).</summary>
        public static float GetSolidAngleFromPointLight() => SphereSolidAngle;

        /// <summary>Solid angle of a spot light cone in steradians given its full outer angle in degrees.</summary>
        public static float GetSolidAngleFromSpotLight(float spotAngleDegrees)
        {
            double clampedDeg = Math.Clamp((double)spotAngleDegrees, 0.001, 360.0);
            double radians = Math.PI * clampedDeg / 180.0;
            double solidAngle = 2.0 * Math.PI * (1.0 - Math.Cos(radians * 0.5));
            return (float)Math.Max(solidAngle, 1e-6);
        }

        public static float LumenToCandela(float lumen, float solidAngle) => lumen / MathF.Max(solidAngle, 1e-6f);

        public static float CandelaToLumen(float candela, float solidAngle) => candela * MathF.Max(solidAngle, 1e-6f);

        public static float LumenToNits(float lumen, float area) => lumen / MathF.Max(area, 1e-6f);

        public static float NitsToLumen(float nits, float area) => nits * MathF.Max(area, 1e-6f);

        public static float LuxToCandela(float lux, float distance)
        {
            float d = MathF.Max(distance, 1e-4f);
            return lux * (d * d);
        }

        public static float CandelaToLux(float candela, float distance)
        {
            float d = MathF.Max(distance, 1e-4f);
            return candela / (d * d);
        }

        public static float Ev100ToNits(float ev100) => MathF.Pow(2.0f, ev100 + s_evToLuminanceFactor);

        public static float NitsToEv100(float nits) => MathF.Log2(MathF.Max(nits, 1e-6f)) + s_luminanceToEvFactor;

        public static float Ev100ToCandela(float ev100) => Ev100ToNits(ev100);

        public static float CandelaToEv100(float candela) => NitsToEv100(candela);

        /// <summary>
        /// Converts a physical light intensity between two supported <see cref="LightUnit"/>s for
        /// <paramref name="lightType"/>.
        /// </summary>
        public static float ConvertIntensity(
            float intensity,
            LightUnit fromUnit,
            LightUnit toUnit,
            LightType lightType,
            float luxAtDistance = 1.0f,
            float spotAngleDegrees = 45.0f,
            bool spotReflector = false)
        {
            if (fromUnit == toUnit)
                return intensity;

            if (fromUnit == LightUnit.Unitless || toUnit == LightUnit.Unitless)
                throw new ArgumentException($"Cannot physically convert between {fromUnit} and {toUnit}.");

            if (!IsLightUnitSupported(lightType, fromUnit) || !IsLightUnitSupported(lightType, toUnit))
                throw new ArgumentException($"Converting {fromUnit} to {toUnit} is not supported for {lightType} lights.");

            if (lightType == LightType.Directional)
                return intensity;

            float solidAngle = lightType == LightType.Spot && spotReflector
                ? GetSolidAngleFromSpotLight(spotAngleDegrees)
                : SphereSolidAngle;

            // Convert source unit -> native Candela
            float candela = fromUnit switch
            {
                LightUnit.Candela => intensity,
                LightUnit.Lumen => LumenToCandela(intensity, solidAngle),
                LightUnit.Lux => LuxToCandela(intensity, luxAtDistance),
                LightUnit.Ev100 => Ev100ToCandela(intensity),
                _ => throw new ArgumentOutOfRangeException(nameof(fromUnit), fromUnit, null),
            };

            // Convert Candela -> target unit
            return toUnit switch
            {
                LightUnit.Candela => candela,
                LightUnit.Lumen => CandelaToLumen(candela, solidAngle),
                LightUnit.Lux => CandelaToLux(candela, luxAtDistance),
                LightUnit.Ev100 => CandelaToEv100(candela),
                _ => throw new ArgumentOutOfRangeException(nameof(toUnit), toUnit, null),
            };
        }

        /// <summary>
        /// Resolves an authored light intensity into the native unit expected by the forward renderer.
        /// Returns <paramref name="intensity"/> verbatim when <paramref name="unit"/> is <see cref="LightUnit.Unitless"/>.
        /// </summary>
        public static float ResolveRadiantIntensity(
            float intensity,
            LightUnit unit,
            LightType lightType,
            float luxAtDistance = 1.0f,
            float spotAngleDegrees = 45.0f,
            bool spotReflector = false)
        {
            if (unit == LightUnit.Unitless)
                return intensity;

            LightUnit nativeUnit = GetNativeLightUnit(lightType);
            if (!IsLightUnitSupported(lightType, unit))
                return intensity;

            return ConvertIntensity(intensity, unit, nativeUnit, lightType, luxAtDistance, spotAngleDegrees, spotReflector);
        }
    }
}
