#if UNITY_WEBGL && MINIGAME_SUBPLATFORM_DOUYIN
using YooAsset;

/// <summary>
/// 抖音小游戏文件系统创建器（v3 架构移植自 YooAsset 官方 Samples~/Mini Game）。
/// 项目平台宏：MINIGAME_SUBPLATFORM_DOUYIN
/// </summary>
public static class TiktokFileSystemCreater
{
    public static FileSystemParameters CreateFileSystemParameters(IRemoteService remoteService)
    {
        return CreateBaseFileSystemParameters(remoteService);
    }

    public static FileSystemParameters CreateFileSystemParameters(IRemoteService remoteService, IBundleDecryptor assetBundleDecryptor)
    {
        var fileSystemParams = CreateBaseFileSystemParameters(remoteService);
        fileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, assetBundleDecryptor);
        return fileSystemParams;
    }

    public static FileSystemParameters CreateFileSystemParameters(IRemoteService remoteService, IBundleDecryptor assetBundleDecryptor, IBundleDecryptor rawBundleDecryptor)
    {
        var fileSystemParams = CreateBaseFileSystemParameters(remoteService);
        fileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, assetBundleDecryptor);
        fileSystemParams.AddParameter(EFileSystemParameter.RawBundleDecryptor, rawBundleDecryptor);
        return fileSystemParams;
    }

    /// <summary>
    /// 兼容项目原有调用的重载：packageRoot 在 v3 由 SDK 管理，此处仅保留签名。
    /// remoteService 传 null 时代表使用内置 WebServer（非 CDN 模式）。
    /// </summary>
    public static FileSystemParameters CreateFileSystemParameters(string packageRoot, IRemoteService remoteService)
    {
        if (remoteService == null)
        {
            // 非 CDN：使用内置 WebServer 文件系统，仍套用抖音平台策略以复用 TTAssetBundle 加载。
            var fileSystemParams = FileSystemParameters.CreateDefaultWebServerFileSystemParameters();
            fileSystemParams.AddParameter(EFileSystemParameter.WebPlatformStrategy, new TiktokPlatform());
            return fileSystemParams;
        }
        return CreateBaseFileSystemParameters(remoteService);
    }

    private static FileSystemParameters CreateBaseFileSystemParameters(IRemoteService remoteService)
    {
        var fileSystemParams = FileSystemParameters.CreateDefaultWebNetworkFileSystemParameters(remoteService, true);
        fileSystemParams.AddParameter(EFileSystemParameter.WebPlatformStrategy, new TiktokPlatform());
        return fileSystemParams;
    }
}
#endif
