#if UNITY_WEBGL && MINIGAME_SUBPLATFORM_WEIXIN
using UnityEngine.Networking;
using YooAsset;

/// <summary>
/// 微信小游戏预下载策略（v3 架构移植自 YooAsset 官方 Samples~/Mini Game）。
/// </summary>
internal sealed class WechatPreloadStrategy : IWebPreloadStrategy
{
    private readonly UnityWebRequestCreator _webRequestCreator;

    public WechatPreloadStrategy(UnityWebRequestCreator webRequestCreator)
    {
        _webRequestCreator = webRequestCreator;
    }

    /// <inheritdoc />
    public bool IsBundleCached(WebPreloadQueryArgs args)
    {
        // 注意：WX.GetCachePath 会产生严重的同步调用开销，因此不主动查询平台缓存。
        // 此处保守返回 false，允许预下载请求交由微信缓存机制自行处理。
        return false;
    }

    /// <inheritdoc />
    public UnityWebRequest CreatePreloadRequest(WebPreloadRequestArgs args)
    {
        UnityWebRequest request;
        if (_webRequestCreator != null)
            request = _webRequestCreator.Invoke(args.Url, UnityWebRequest.kHttpVerbGET);
        else
            request = new UnityWebRequest(args.Url, UnityWebRequest.kHttpVerbGET);

        if (request == null)
            throw new YooInternalException($"{nameof(UnityWebRequestCreator)} returned null.");

        request.disposeDownloadHandlerOnDispose = true;
        request.SetRequestHeader("wechatminigame-preload", "1");
        return request;
    }
}
#endif
