// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;

namespace FairyGUI
{
    /// <summary>
    /// 4x5 color matrix filter (brightness, contrast, saturation, hue, tint, invert)
    /// driven by FairyGUI's <c>COLOR_FILTER</c> shader variant.
    /// </summary>
    public class ColorFilter : IFilter
    {
        private DisplayObject? _target;
        private readonly float[] _matrix;

        private const float LUMA_R = 0.299f;
        private const float LUMA_G = 0.587f;
        private const float LUMA_B = 0.114f;

        private static readonly float[] IDENTITY =
        {
            1f, 0f, 0f, 0f, 0f,
            0f, 1f, 0f, 0f, 0f,
            0f, 0f, 1f, 0f, 0f,
            0f, 0f, 0f, 1f, 0f
        };

        private static readonly float[] tmp = new float[20];

        public ColorFilter()
        {
            _matrix = new float[20];
            Array.Copy(IDENTITY, _matrix, _matrix.Length);
        }

        public DisplayObject? target
        {
            get => _target;
            set
            {
                _target = value;
                if (_target == null)
                    return;

                if (_target is Image || _target is MovieClip)
                {
                    _target.graphics?.ToggleKeyword("COLOR_FILTER", true);
                }
                else
                {
                    _target.EnterPaintingMode(1, null);
                    _target.paintingGraphics?.ToggleKeyword("COLOR_FILTER", true);
                }

                UpdateMatrix();
            }
        }

        public void Dispose()
        {
            if (_target != null && !_target.isDisposed)
            {
                if (_target is Image || _target is MovieClip)
                {
                    _target.graphics?.ToggleKeyword("COLOR_FILTER", false);
                }
                else
                {
                    _target.paintingGraphics?.ToggleKeyword("COLOR_FILTER", false);
                    _target.LeavePaintingMode(1);
                }
            }

            _target = null;
        }

        public void Update()
        {
        }

        public void Invert()
        {
            _ConcatValues(0, -1f, 0f, 0f, 0f, 1f);
            _ConcatValues(1, 0f, -1f, 0f, 0f, 1f);
            _ConcatValues(2, 0f, 0f, -1f, 0f, 1f);
            _ConcatValues(3, 0f, 0f, 0f, 1f, 0f);
        }

        public void AdjustSaturation(float sat)
        {
            sat += 1f;

            float invSat = 1f - sat;
            float invLumR = invSat * LUMA_R;
            float invLumG = invSat * LUMA_G;
            float invLumB = invSat * LUMA_B;

            _ConcatValues(0, invLumR + sat, invLumG, invLumB, 0f, 0f);
            _ConcatValues(1, invLumR, invLumG + sat, invLumB, 0f, 0f);
            _ConcatValues(2, invLumR, invLumG, invLumB + sat, 0f, 0f);
            _ConcatValues(3, 0f, 0f, 0f, 1f, 0f);
        }

        public void AdjustContrast(float value)
        {
            float s = value + 1f;
            float o = 128f / 255f * (1f - s);

            _ConcatValues(0, s, 0f, 0f, 0f, o);
            _ConcatValues(1, 0f, s, 0f, 0f, o);
            _ConcatValues(2, 0f, 0f, s, 0f, o);
            _ConcatValues(3, 0f, 0f, 0f, 1f, 0f);
        }

        public void AdjustBrightness(float value)
        {
            _ConcatValues(0, 1f, 0f, 0f, 0f, value);
            _ConcatValues(1, 0f, 1f, 0f, 0f, value);
            _ConcatValues(2, 0f, 0f, 1f, 0f, value);
            _ConcatValues(3, 0f, 0f, 0f, 1f, 0f);
        }

        public void AdjustHue(float value)
        {
            value *= Mathf.PI;
            float cos = Mathf.Cos(value);
            float sin = Mathf.Sin(value);

            _ConcatValues(0, LUMA_R + (cos * (1f - LUMA_R)) + (sin * -LUMA_R), LUMA_G + (cos * -LUMA_G) + (sin * -LUMA_G), LUMA_B + (cos * -LUMA_B) + (sin * (1f - LUMA_B)), 0f, 0f);
            _ConcatValues(1, LUMA_R + (cos * -LUMA_R) + (sin * 0.143f), LUMA_G + (cos * (1f - LUMA_G)) + (sin * 0.14f), LUMA_B + (cos * -LUMA_B) + (sin * -0.283f), 0f, 0f);
            _ConcatValues(2, LUMA_R + (cos * -LUMA_R) + (sin * -(1f - LUMA_R)), LUMA_G + (cos * -LUMA_G) + (sin * LUMA_G), LUMA_B + (cos * (1f - LUMA_B)) + (sin * LUMA_B), 0f, 0f);
            _ConcatValues(3, 0f, 0f, 0f, 1f, 0f);
        }

        public void Tint(Color color, float amount = 1f)
        {
            float q = 1f - amount;
            float rA = amount * color.r;
            float gA = amount * color.g;
            float bA = amount * color.b;

            _ConcatValues(0, q + rA * LUMA_R, rA * LUMA_G, rA * LUMA_B, 0f, 0f);
            _ConcatValues(1, gA * LUMA_R, q + gA * LUMA_G, gA * LUMA_B, 0f, 0f);
            _ConcatValues(2, bA * LUMA_R, bA * LUMA_G, q + bA * LUMA_B, 0f, 0f);
            _ConcatValues(3, 0f, 0f, 0f, 1f, 0f);
        }

        public void Reset()
        {
            Array.Copy(IDENTITY, _matrix, _matrix.Length);
            UpdateMatrix();
        }

        public void ConcatValues(params float[] values)
        {
            int i = 0;
            for (int y = 0; y < 4; ++y)
            {
                for (int x = 0; x < 5; ++x)
                {
                    tmp[i + x] = values[i] * _matrix[x] +
                                 values[i + 1] * _matrix[x + 5] +
                                 values[i + 2] * _matrix[x + 10] +
                                 values[i + 3] * _matrix[x + 15] +
                                 (x == 4 ? values[i + 4] : 0f);
                }
                i += 5;
            }
            Array.Copy(tmp, _matrix, tmp.Length);
            UpdateMatrix();
        }

        internal void GetMatrixAndOffset(out Matrix4x4 matrix, out Vector4 offset)
        {
            matrix = new Matrix4x4();
            matrix.SetRow(0, new Vector4(_matrix[0], _matrix[1], _matrix[2], _matrix[3]));
            matrix.SetRow(1, new Vector4(_matrix[5], _matrix[6], _matrix[7], _matrix[8]));
            matrix.SetRow(2, new Vector4(_matrix[10], _matrix[11], _matrix[12], _matrix[13]));
            matrix.SetRow(3, new Vector4(_matrix[15], _matrix[16], _matrix[17], _matrix[18]));
            offset = new Vector4(_matrix[4], _matrix[9], _matrix[14], _matrix[19]);
        }

        private void _ConcatValues(int index, float f0, float f1, float f2, float f3, float f4)
        {
            int i = index * 5;
            for (int x = 0; x < 5; ++x)
            {
                tmp[i + x] = f0 * _matrix[x] + f1 * _matrix[x + 5] + f2 * _matrix[x + 10] + f3 * _matrix[x + 15] + (x == 4 ? f4 : 0f);
            }

            if (index == 3)
            {
                Array.Copy(tmp, _matrix, tmp.Length);
                UpdateMatrix();
            }
        }

        private void UpdateMatrix()
        {
            if (_target == null)
                return;

            GetMatrixAndOffset(out Matrix4x4 matrix, out Vector4 offset);

            NGraphics? targetGraphics = (_target is Image || _target is MovieClip)
                ? _target.graphics
                : _target.paintingGraphics;

            if (targetGraphics == null)
                return;

            targetGraphics.materialPropertyBlock.SetMatrix(ShaderConfig.ID_ColorMatrix, matrix);
            targetGraphics.materialPropertyBlock.SetVector(ShaderConfig.ID_ColorOffset, offset);
            targetGraphics.materialPropertyBlock.SetFloat(ShaderConfig.ID_ColorOption, 0f);
        }
    }
}
