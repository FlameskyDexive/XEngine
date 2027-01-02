using XEngine.Runtime;

namespace XEngine.Dots.VoxelWorld.Editor;

/// <summary>Editor helper for bootstrapping a DOTS Large-World Voxel Demo scene host.</summary>
public static class DotsVoxelWorldMenu
{
    public const string MenuPath = "Tools/DOTS Voxel World/Create Large-World Demo Host";

    public static DotsVoxelWorldHost CreateHost(VoxelWorldTier tier = VoxelWorldTier.PlayableDefault)
    {
        var host = new DotsVoxelWorldHost(tier, VoxelWorldGenConfig.Default, enableGpuRendering: true);
        host.InitializeGpuResources();
        return host;
    }
}
