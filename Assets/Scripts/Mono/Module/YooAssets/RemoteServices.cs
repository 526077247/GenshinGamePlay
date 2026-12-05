using System;
using System.Collections.Generic;
using TaoTie;
using UnityEngine;
using YooAsset;

namespace YooAsset
{
    public class RemoteServices : IRemoteService
    {
        public static RemoteServices Instance { get; private set; }
        public bool whiteMode = false;
        private CDNConfig conf;
        private string rename;

        // 双 FS 平台（包内 WebServer + CDN WebNetwork）的规则：
        //   请求版本 == 打包写入的初始完整包版本 → hash/bytes 读包内；
        //   请求版本 != 初始版本（热更后）       → hash/bytes 走 CDN。
        // 判定基准是 BuildInPackageConfig 里的初始版本，不是 PlayerPrefs 的当前版本。
        // 单 FS 平台（微信等，仅 WebNetwork）不做判定，hash/bytes/bundle 全部 CDN。
        // builtin bundle 不经这里：它由 WebServerFileSystem 按 BuiltinCatalog 命中后直接从
        // StreamingAssets 加载（TiktokPlatform + TTAssetBundle）。
        private readonly bool useDualFileSystem;
        private readonly string builtinManifestRoot;
        private readonly string builtinHashFileName;
        private readonly string builtinManifestFileName;

        /// <summary>
        /// 单 FS 平台：不做版本判定，全部走 CDN
        /// </summary>
        public RemoteServices(CDNConfig config) : this(config, null, null)
        {
        }

        /// <summary>
        /// 双 FS 平台构造
        /// </summary>
        /// <param name="config">CDN 配置</param>
        /// <param name="packageName">资源包名称，用于拼接包内根目录</param>
        /// <param name="builtinVersion">打包时写入 BuildInPackageConfig 的初始完整包版本</param>
        public RemoteServices(CDNConfig config, string packageName, string builtinVersion)
        {
            conf = config;
            Instance = this;
            rename = conf.GetChannel();
            useDualFileSystem = !string.IsNullOrEmpty(packageName) && !string.IsNullOrEmpty(builtinVersion);
            if (useDualFileSystem)
            {
                builtinManifestRoot = $"{Application.streamingAssetsPath}/" +
                                      $"{YooAssetConfiguration.GetYooFolderName()}/{packageName}";
                builtinHashFileName = YooAssetConfiguration.GetPackageHashFileName(packageName, builtinVersion);
                builtinManifestFileName = YooAssetConfiguration.GetManifestBinaryFileName(packageName, builtinVersion);
            }
        }

        // v3：由两个固定 URL 改为按优先级返回候选地址列表
        public IReadOnlyList<string> GetRemoteUrls(string fileName)
        {
            // 只比较初始版本的 hash/bytes 文件名，等价于「请求版本 == 初始包版本」。
            // 热更版本 hash/bytes → 文件名带热更版本号，不匹配 → 走 CDN；
            // bundle → 文件名不同，走 CDN（包内 bundle 由 WebServer 按 catalog 命中，不经这里）。
            // .version 已无运行时请求（版本决策由热更流程接管），若将来有请求则落到 CDN 分支。
            if (useDualFileSystem &&
                (fileName == builtinHashFileName || fileName == builtinManifestFileName))
            {
                // WebGL 下本地文件路径即为可用 URL，与 v2 的 ConvertToWWWPath 行为一致。
                return new string[] { $"{builtinManifestRoot}/{fileName}" };
            }

            var subPath = $"/{rename}_{PlatformUtil.GetStrPlatformIgnoreEditor()}/{fileName}";
            if (whiteMode)
            {
                return new string[] {conf.TestUpdateListUrl + subPath};
            }
            return new string[] {conf.DefaultHostServer + subPath, conf.FallbackHostServer + subPath};
        }
    }
}
