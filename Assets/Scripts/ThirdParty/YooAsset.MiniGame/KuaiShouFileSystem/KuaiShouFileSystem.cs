#if UNITY_WEBGL && (UNITY_WEBGL_KS || MINIGAME_SUBPLATFORM_KUAISHOU)
using YooAsset;

/// <summary>
/// 快手小游戏文件系统创建器（v3 架构移植自 YooAsset 官方 Samples~/Mini Game）。
/// 项目平台宏：UNITY_WEBGL && (UNITY_WEBGL_KS || MINIGAME_SUBPLATFORM_KUAISHOU)
/// </summary>
public static class KuaiShouFileSystemCreater
{
    public static FileSystemParameters CreateFileSystemParameters(IRemoteService remoteService)
    {
        var fileSystemParams = CreateBaseFileSystemParameters(remoteService);
        return fileSystemParams;
    }

    /// <summary>
    /// 兼容项目原有调用的重载：packageRoot 在 v3 由 SDK 管理，此处仅保留签名。
    /// </summary>
    public static FileSystemParameters CreateFileSystemParameters(string packageRoot, IRemoteService remoteService)
    {
        return CreateFileSystemParameters(remoteService);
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

    private static FileSystemParameters CreateBaseFileSystemParameters(IRemoteService remoteService)
    {
        var fileSystemParams = FileSystemParameters.CreateDefaultWebNetworkFileSystemParameters(remoteService, true);
        fileSystemParams.AddParameter(EFileSystemParameter.WebPlatformStrategy, new KuaiShouPlatform());
        return fileSystemParams;
    }
}
#endif
