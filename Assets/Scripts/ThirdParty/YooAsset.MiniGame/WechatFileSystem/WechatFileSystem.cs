#if UNITY_WEBGL && MINIGAME_SUBPLATFORM_WEIXIN
using YooAsset;
using WeChatWASM;

/// <summary>
/// 微信小游戏文件系统创建器（v3 架构移植自 YooAsset 官方 Samples~/Mini Game）。
/// 项目平台宏：MINIGAME_SUBPLATFORM_WEIXIN
/// </summary>
public static class WechatFileSystemCreater
{
    private static string DefaultWXCacheRoot => $"{WX.env.USER_DATA_PATH}/__GAME_FILE_CACHE";

    public static FileSystemParameters CreateFileSystemParameters(IRemoteService remoteService)
    {
        return CreateFileSystemParameters(DefaultWXCacheRoot, remoteService, null, null);
    }

    public static FileSystemParameters CreateFileSystemParameters(IRemoteService remoteService, IBundleDecryptor assetBundleDecryptor)
    {
        return CreateFileSystemParameters(DefaultWXCacheRoot, remoteService, assetBundleDecryptor, null);
    }

    public static FileSystemParameters CreateFileSystemParameters(IRemoteService remoteService, IBundleDecryptor assetBundleDecryptor, IBundleDecryptor rawBundleDecryptor)
    {
        return CreateFileSystemParameters(DefaultWXCacheRoot, remoteService, assetBundleDecryptor, rawBundleDecryptor);
    }

    public static FileSystemParameters CreateFileSystemParameters(string packageRoot, IRemoteService remoteService)
    {
        return CreateFileSystemParameters(packageRoot, remoteService, null, null);
    }

    public static FileSystemParameters CreateFileSystemParameters(string packageRoot, IRemoteService remoteService, IBundleDecryptor assetBundleDecryptor)
    {
        return CreateFileSystemParameters(packageRoot, remoteService, assetBundleDecryptor, null);
    }

    public static FileSystemParameters CreateFileSystemParameters(string packageRoot, IRemoteService remoteService, IBundleDecryptor assetBundleDecryptor, IBundleDecryptor rawBundleDecryptor, UnityWebRequestCreator webRequestCreator = null)
    {
        string fileSystemClass = $"{nameof(WechatFileSystem)},YooAsset.MiniGame";
        var fileSystemParams = new FileSystemParameters(fileSystemClass, packageRoot);
        fileSystemParams.AddParameter(EFileSystemParameter.RemoteService, remoteService);
        fileSystemParams.AddParameter(EFileSystemParameter.DisableUnityWebCache, true);
        fileSystemParams.AddParameter(EFileSystemParameter.WebPlatformStrategy, new WechatPlatformStrategy());
        fileSystemParams.AddParameter(EFileSystemParameter.WebPreloadStrategy, new WechatPreloadStrategy(webRequestCreator));

        if (webRequestCreator != null)
            fileSystemParams.AddParameter(EFileSystemParameter.UnityWebRequestCreator, webRequestCreator);
        if (assetBundleDecryptor != null)
            fileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, assetBundleDecryptor);
        if (rawBundleDecryptor != null)
            fileSystemParams.AddParameter(EFileSystemParameter.RawBundleDecryptor, rawBundleDecryptor);
        return fileSystemParams;
    }
}

/// <summary>
/// 微信小游戏文件系统，继承 v3 WebNetworkFileSystem 以定制缓存清理。
/// </summary>
internal class WechatFileSystem : WebNetworkFileSystem
{
    private string _wxCacheRoot;

    /// <inheritdoc />
    public override FSClearCacheOperation ClearCacheAsync(FSClearCacheOptions options)
    {
        if (options.ClearMethod == ClearCacheMethods.ClearAllBundleFiles)
        {
            var operation = new WXFSClearAllBundleFilesOperation(this);
            return operation;
        }
        else if (options.ClearMethod == ClearCacheMethods.ClearUnusedBundleFiles)
        {
            var operation = new WXFSClearUnusedBundleFilesAsync(this, options.Manifest);
            return operation;
        }
        else
        {
            string error = $"Invalid clear method : {options.ClearMethod}";
            var operation = new FSClearCacheCompleteOperation(error);
            return operation;
        }
    }

    /// <inheritdoc />
    public override void OnCreate(string packageName, string packageRoot)
    {
        _wxCacheRoot = packageRoot;
        base.OnCreate(packageName, packageRoot);
    }

    internal string GetWXCacheRoot()
    {
        return _wxCacheRoot;
    }
}
#endif
