// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime.Resources;

using Xunit;

namespace XEngine.Runtime.Test;

public class UIEffectShaderTests
{
    [Fact]
    public void DefaultUIEffectShader_LoadsAndExposesExpectedEffectProperties()
    {
        Shader shader = Shader.LoadDefault(DefaultShader.UIEffect);

        Assert.NotNull(shader);
        Assert.Equal("UIEffect", shader.Name);
        var pass = Assert.Single(shader.Passes);
        Assert.Equal("UIEffect", pass.Name);

        using Material mat = GameCanvas.CreateUIEffectMaterial();
        Assert.NotNull(mat);
        mat.SetFloat("_ToneMode", 1f);
        mat.SetFloat("_ToneIntensity", 0.75f);
        mat.SetFloat("_ColorMode", 1f);
        mat.SetFloat("_ColorIntensity", 0.5f);
        mat.SetFloat("_BlurIntensity", 0.25f);
        mat.SetFloat("_TransitionMode", 2f);
        mat.SetFloat("_TransitionProgress", 0.4f);
    }
}
