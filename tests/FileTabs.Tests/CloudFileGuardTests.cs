using System.IO;
using FileTabs;

namespace FileTabs.Tests;

public sealed class CloudFileGuardTests
{
    [Theory]
    // 三位任一位单独命中都算云端占位。
    [InlineData(CloudFileGuard.OfflineAttribute)]
    [InlineData(CloudFileGuard.RecallOnOpenAttribute)]
    [InlineData(CloudFileGuard.RecallOnDataAccessAttribute)]
    [InlineData(CloudFileGuard.OfflineAttribute | 0x20)] // 普通 Archive 位叠加
    [InlineData(CloudFileGuard.RecallOnOpenAttribute | CloudFileGuard.RecallOnDataAccessAttribute)]
    public void CloudAttributesAreDetected(int attributes)
        => Assert.True(CloudFileGuard.IsCloudPlaceholder(attributes));

    [Theory]
    [InlineData(0)]
    [InlineData((int)FileAttributes.ReadOnly)]
    [InlineData((int)(FileAttributes.Directory | FileAttributes.Archive))]
    [InlineData((int)FileAttributes.ReparsePoint)]
    [InlineData(unchecked((int)0x80000000))] // 最高位命中也不能被误判
    public void NormalAttributesAreNotCloudPlaceholders(int attributes)
        => Assert.False(CloudFileGuard.IsCloudPlaceholder(attributes));

    [Fact]
    public void FileAttributesOverloadMatchesIntOverload()
    {
        Assert.True(CloudFileGuard.IsCloudPlaceholder(FileAttributes.Offline));
        Assert.False(CloudFileGuard.IsCloudPlaceholder(FileAttributes.Normal));
        Assert.False(CloudFileGuard.IsCloudPlaceholder(FileAttributes.Directory));
    }

    [Fact]
    public void PathHelpersReturnFalseForMissingAndEmptyPaths()
    {
        Assert.False(CloudFileGuard.IsCloudPlaceholder(""));
        Assert.False(CloudFileGuard.IsCloudPlaceholder("   "));
        Assert.False(CloudFileGuard.IsCloudPlaceholder(
            Path.Combine(Path.GetTempPath(), $"filetabs-missing-{Guid.NewGuid():N}.bin")));
    }

    [Fact]
    public void OfflineAttributeOnDiskIsDetectedAndSkippedBySizeScan()
    {
        var root = Path.Combine(Path.GetTempPath(), $"filetabs-cloud-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var local = Path.Combine(root, "local.bin");
            var cloud = Path.Combine(root, "cloud.bin");
            File.WriteAllBytes(local, new byte[128]);
            File.WriteAllBytes(cloud, new byte[4096]);
            File.SetAttributes(cloud, File.GetAttributes(cloud) | FileAttributes.Offline);

            Assert.True(CloudFileGuard.IsCloudPlaceholder(cloud));
            Assert.False(CloudFileGuard.IsCloudPlaceholder(local));

            // 占位文件不计入递归大小；普通文件照常统计。
            Assert.Equal(128, FolderSizeCache.ComputeSize(root));
        }
        finally
        {
            try
            {
                File.SetAttributes(Path.Combine(root, "cloud.bin"), FileAttributes.Normal);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 清理属性失败时目录删除会一并失败，下面的删除被忽略。
            }
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录遗留不影响测试结论。
            }
        }
    }

    [Fact]
    public void PlaceholderDirectoryIsNotRecursed()
    {
        var root = Path.Combine(Path.GetTempPath(), $"filetabs-cloud-dir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var normal = Path.Combine(root, "normal");
            var cloud = Path.Combine(root, "cloud");
            Directory.CreateDirectory(normal);
            Directory.CreateDirectory(cloud);
            File.WriteAllBytes(Path.Combine(normal, "a.bin"), new byte[64]);
            File.WriteAllBytes(Path.Combine(cloud, "b.bin"), new byte[8192]);
            File.WriteAllBytes(Path.Combine(root, "top.bin"), new byte[16]);
            File.SetAttributes(cloud, File.GetAttributes(cloud) | FileAttributes.Offline);

            // 占位目录整棵跳过：只统计普通子树与根目录下的普通文件。
            Assert.Equal(80, FolderSizeCache.ComputeSize(root));
        }
        finally
        {
            try
            {
                File.SetAttributes(Path.Combine(root, "cloud"), FileAttributes.Normal);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 同上：属性清理失败只影响临时目录删除。
            }
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录遗留不影响测试结论。
            }
        }
    }
}
