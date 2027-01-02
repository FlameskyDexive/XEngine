using Silk.NET.Vulkan;

using XEngine.Runtime.Backends.Vulkan;

using Xunit;

namespace XEngine.Runtime.Test;

public sealed class VulkanDepthBlitTests
{
    [Theory]
    [InlineData(0, 0, 800, 600, 0, 0, 800, 600, 1u, 1u, true)]
    [InlineData(16, 32, 416, 332, 0, 0, 400, 300, 1u, 1u, true)]
    [InlineData(0, 0, 800, 600, 0, 0, 800, 600, 4u, 4u, true)]
    [InlineData(0, 0, 800, 600, 0, 0, 400, 300, 1u, 1u, false)]
    [InlineData(0, 0, 800, 600, 0, 600, 800, 0, 1u, 1u, false)]
    [InlineData(0, 0, 800, 600, 800, 0, 0, 600, 1u, 1u, false)]
    [InlineData(0, 0, 800, 600, 0, 0, 800, 600, 4u, 1u, false)]
    public void ShouldUseDirectDepthCopy_SelectsCopyImageForUnscaledMatchingExtents(
        int srcX, int srcY, int srcWidth, int srcHeight,
        int dstX, int dstY, int dstWidth, int dstHeight,
        uint sourceSamples, uint destinationSamples,
        bool expected)
    {
        Assert.Equal(expected, VulkanCommandTranslator.ShouldUseDirectDepthCopy(
            srcX, srcY, srcWidth, srcHeight,
            dstX, dstY, dstWidth, dstHeight,
            sourceSamples, destinationSamples));
    }

    [Fact]
    public void ShaderReadOnlyDepthPreTransferSync_IncludesPriorDepthAttachmentWrites()
    {
        VulkanCommandTranslator.GetDepthTransferSourceSync(
            ImageLayout.ShaderReadOnlyOptimal,
            out AccessFlags access,
            out PipelineStageFlags stage);

        Assert.True((access & AccessFlags.ShaderReadBit) != 0);
        Assert.True((access & AccessFlags.DepthStencilAttachmentWriteBit) != 0);
        Assert.True((stage & PipelineStageFlags.VertexShaderBit) != 0);
        Assert.True((stage & PipelineStageFlags.FragmentShaderBit) != 0);
        Assert.True((stage & PipelineStageFlags.EarlyFragmentTestsBit) != 0);
        Assert.True((stage & PipelineStageFlags.LateFragmentTestsBit) != 0);
    }

    [Fact]
    public void ShaderReadOnlyDepthPostTransferSync_TargetsShaderReadsOnly()
    {
        VulkanCommandTranslator.GetDepthTransferDestinationSync(
            ImageLayout.ShaderReadOnlyOptimal,
            out AccessFlags access,
            out PipelineStageFlags stage);

        Assert.Equal(AccessFlags.ShaderReadBit, access);
        Assert.Equal(PipelineStageFlags.VertexShaderBit | PipelineStageFlags.FragmentShaderBit, stage);
    }
}
