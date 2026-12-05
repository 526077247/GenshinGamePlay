#if UNITY_WEBGL && MINIGAME_SUBPLATFORM_DOUYIN
using UnityEngine;
using UnityEngine.Networking;
using YooAsset;
using TTSDK;

/// <summary>
/// 抖音小游戏平台实现（v3 架构移植自 YooAsset 官方 Samples~/Mini Game）。
/// </summary>
internal class TiktokPlatform : IWebPlatformStrategy
{
    /// <inheritdoc/>
    public UnityWebRequest CreateAssetBundleRequest(WebAssetBundleRequestArgs args)
    {
        UnityWebRequest request = TTAssetBundle.GetAssetBundle(args.Url);
        request.disposeDownloadHandlerOnDispose = true;
        return request;
    }

    /// <inheritdoc/>
    public AssetBundle ExtractAssetBundle(UnityWebRequest request)
    {
        var downloadHandler = (DownloadHandlerTTAssetBundle)request.downloadHandler;
        return downloadHandler.assetBundle;
    }

    /// <inheritdoc/>
    public void UnloadAssetBundle(AssetBundle assetBundle, bool unloadAll)
    {
        assetBundle.TTUnload(unloadAll);
    }
}
#endif
