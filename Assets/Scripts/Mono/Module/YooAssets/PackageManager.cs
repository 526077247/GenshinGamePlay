using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using YooAsset;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TaoTie
{
    public class PackageManager
    {
        public static PackageManager Instance { get; } = new PackageManager();

        #region 资源包诊断（反射 YooAsset internal 接口，不修改包源码）

        private static readonly MethodInfo GetDiagnosticDataMethod;
        private static readonly FieldInfo BundleInfosField;
        private static readonly FieldInfo BundleNameField;
        private static readonly FieldInfo ReferenceCountField;
        private static readonly bool DiagnosticAvailable;

        static PackageManager()
        {
            try
            {
                GetDiagnosticDataMethod = typeof(ResourcePackage).GetMethod(
                    "GetDiagnosticData", BindingFlags.Instance | BindingFlags.NonPublic);
                if (GetDiagnosticDataMethod != null)
                {
                    var dataType = GetDiagnosticDataMethod.ReturnType;
                    BundleInfosField = dataType.GetField("BundleInfos", BindingFlags.Instance | BindingFlags.Public);
                    if (BundleInfosField != null && BundleInfosField.FieldType.IsGenericType)
                    {
                        var itemType = BundleInfosField.FieldType.GetGenericArguments()[0];
                        BundleNameField = itemType.GetField("BundleName", BindingFlags.Instance | BindingFlags.Public);
                        ReferenceCountField = itemType.GetField("ReferenceCount", BindingFlags.Instance | BindingFlags.Public);
                    }
                }

                DiagnosticAvailable = GetDiagnosticDataMethod != null && BundleInfosField != null && BundleNameField != null;
            }
            catch (Exception e)
            {
                Log.Error("PackageManager diagnostic init fail: " + e.Message);
                DiagnosticAvailable = false;
            }
        }

        /// <summary>
        /// 反射诊断接口是否可用
        /// </summary>
        public static bool IsDiagnosticAvailable => DiagnosticAvailable;

        /// <summary>
        /// 获取已加载的资源包名称（口径：只要加载器仍在字典中即算已加载，与老版本 GetLoadedBundleNames 一致）。
        /// 返回 null 表示反射失败，由调用方降级为保守策略。
        /// </summary>
        public static HashSet<string> GetLoadedBundleNames(params ResourcePackage[] packages)
        {
            return CollectBundleNames(packages, false);
        }

        /// <summary>
        /// 获取仍在使用的资源包名称（口径：仅 ReferenceCount > 0，可减少不必要的重启）。
        /// 返回 null 表示反射失败。
        /// </summary>
        public static HashSet<string> GetInUseBundleNames(params ResourcePackage[] packages)
        {
            return CollectBundleNames(packages, true);
        }

        private static HashSet<string> CollectBundleNames(ResourcePackage[] packages, bool onlyInUse)
        {
            if (!DiagnosticAvailable || packages == null)
                return null;

            try
            {
                var result = new HashSet<string>();
                foreach (var package in packages)
                {
                    if (package == null)
                        continue;

                    var data = GetDiagnosticDataMethod.Invoke(package, null);
                    var list = BundleInfosField.GetValue(data) as IList;
                    if (list == null)
                        continue;

                    foreach (var item in list)
                    {
                        if (item == null)
                            continue;
                        if (onlyInUse && ReferenceCountField != null)
                        {
                            var refCount = (int)ReferenceCountField.GetValue(item);
                            if (refCount <= 0)
                                continue;
                        }

                        var name = BundleNameField.GetValue(item) as string;
                        if (!string.IsNullOrEmpty(name))
                            result.Add(name);
                    }
                }

                return result;
            }
            catch (Exception e)
            {
                Log.Error("PackageManager.GetLoadedBundleNames fail: " + e.Message);
                return null;
            }
        }

        #endregion

        public CDNConfig CdnConfig;
        public PackageConfig Config;
        public ResourcePackage DefaultPackage;
        public BuildInPackageConfig BuildInPackageConfig;
        public EPlayMode PlayMode;

        private readonly Dictionary<string, ResourcePackage> packages = new Dictionary<string, ResourcePackage>();
        private InitializePackageOptions initializeParameters;

        public async ETTask Init(EPlayMode mode)
        {
            InitBuildInPackageVersion();
            PlayMode = mode;
            YooAssets.Initialize(Log.ILog);
            var package = await GetPackageAsync(Define.DefaultName);
            DefaultPackage = package;
            await UpdateConfig();
        }

        private void InitBuildInPackageVersion()
        {
            BuildInPackageConfig = Resources.Load<BuildInPackageConfig>("BuildInPackageConfig");
#if !UNITY_EDITOR
            if (BuildInPackageConfig == null) return;
            for (int i = 0; i < BuildInPackageConfig.PackageName.Count; i++)
            {
                var name = BuildInPackageConfig.PackageName[i];
                var ver = GetPackageVersion();
                if (ver < 0 || ver < BuildInPackageConfig.PackageVer[i])
                {
                    UnityEngine.PlayerPrefs.SetInt("PACKAGE_VERSION_" + name, BuildInPackageConfig.PackageVer[i]);
                }
            }
            UnityEngine.PlayerPrefs.Save();
#endif
        }

        private async ETTask InitPackage(EPlayMode mode, ResourcePackage package)
        {
            string packageName = package.PackageName;
#if UNITY_EDITOR
            // 编辑器下的模拟模式
            if (mode == EPlayMode.EditorSimulateMode)
            {
                if (initializeParameters == null)
                {
                    if (CdnConfig == null)
                    {
                        CdnConfig = Resources.Load<CDNConfig>("CDNConfig");
                    }

                    var buildResult = EditorSimulateBuildInvoker.Build(packageName, (int)EBundleType.VirtualAssetBundle);
                    var packageRoot = buildResult.PackageRootDirectory;
                    var initParameters = new EditorSimulateModeOptions();
                    initParameters.EditorFileSystemParameters =
                        FileSystemParameters.CreateDefaultEditorFileSystemParameters(packageRoot);
                    initializeParameters = initParameters;
                }

                var op = package.InitializePackageAsync(initializeParameters);
                await op;
                if (op.Status == EOperationStatus.Failed)
                {
                    Log.Error(op.Error);
                }
            }
            else
#endif
#if UNITY_WEBGL
            {
                if (initializeParameters == null)
                {
                    if (CdnConfig == null)
                    {
                        CdnConfig = Resources.Load<CDNConfig>("CDNConfig");
                    }

                    // 初始完整包版本来自打包时写入的 BuildInPackageConfig（不是 PlayerPrefs 当前版本）。
                    int buildInVer = BuildInPackageConfig != null
                        ? BuildInPackageConfig.GetBuildInPackageVersion(packageName)
                        : -1;
#if MINIGAME_SUBPLATFORM_DOUYIN
                    // 双 FS（!USE_CDN）：hash/bytes 按「请求版本 vs 初始包版本」决定包内/CDN；
                    // 单 FS（USE_CDN）：不做判定，全部 CDN。
                    IRemoteService remoteService = !Define.USE_CDN
                        ? new RemoteServices(CdnConfig, packageName, buildInVer.ToString())
                        : new RemoteServices(CdnConfig);
#elif !MINIGAME_SUBPLATFORM_WEIXIN && !MINIGAME_SUBPLATFORM_KUAISHOU && !MINIGAME_SUBPLATFORM_MINIHOST
                    // 普通 Web 双 FS：与抖音同规则。
                    IRemoteService remoteService = new RemoteServices(CdnConfig, packageName, buildInVer.ToString());
#else
                    // 微信/快手/B站等单 FS 平台：不判断包内，全部走 CDN。
                    IRemoteService remoteService = new RemoteServices(CdnConfig);
#endif
                    var initParameters = new WebPlayModeOptions();

#if MINIGAME_SUBPLATFORM_DOUYIN
                    // WebNetwork 始终配置：作为主 FS 处理版本/清单，并兜底 CDN bundle。
                    var webRemoteFileSystemParams =
                        TiktokFileSystemCreater.CreateFileSystemParameters(CdnConfig.GetChannel() + "_webgl",
                            remoteService);
                    webRemoteFileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, new WebDecryption());
                    initParameters.WebNetworkFileSystemParameters = webRemoteFileSystemParams;

                    // 非 CDN 模式再配 WebServer：catalog 命中的 bundle 从包内 streaming 加载。
                    if (!Define.USE_CDN)
                    {
                        var webServerFileSystemParams =
                            TiktokFileSystemCreater.CreateFileSystemParameters(CdnConfig.GetChannel() + "_webgl", null);
                        webServerFileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, new WebDecryption());
                        initParameters.WebServerFileSystemParameters = webServerFileSystemParams;
                    }
#elif MINIGAME_SUBPLATFORM_WEIXIN
                    var webRemoteFileSystemParams =
                        WechatFileSystemCreater.CreateFileSystemParameters(
                            $"{WeChatWASM.WX.env.USER_DATA_PATH}/__GAME_FILE_CACHE", remoteService);
                    webRemoteFileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, new WebDecryption());
                    initParameters.WebNetworkFileSystemParameters = webRemoteFileSystemParams;
#elif MINIGAME_SUBPLATFORM_KUAISHOU
                    // 快手小游戏：走 KSAssetBundle 平台策略，单 FS 全 CDN。
                    var webRemoteFileSystemParams =
                        KuaiShouFileSystemCreater.CreateFileSystemParameters(remoteService);
                    webRemoteFileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, new WebDecryption());
                    initParameters.WebNetworkFileSystemParameters = webRemoteFileSystemParams;
#else
                    var webRemoteFileSystemParams =
                        FileSystemParameters.CreateDefaultWebNetworkFileSystemParameters(remoteService);
                    webRemoteFileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, new WebDecryption());
                    initParameters.WebNetworkFileSystemParameters = webRemoteFileSystemParams;

#if !MINIGAME_SUBPLATFORM_MINIHOST
                    var webServerFileSystemParams =
                        FileSystemParameters.CreateDefaultWebServerFileSystemParameters();
                    webServerFileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, new WebDecryption());
                    initParameters.WebServerFileSystemParameters = webServerFileSystemParams;
#endif
#endif
                    initializeParameters = initParameters;

                }
                
                var op = package.InitializePackageAsync(initializeParameters);
                await op;
                if (op.Status == EOperationStatus.Failed)
                {
                    Log.Error(op.Error);
                }
            }
#else
            // 单机运行模式
            if (mode == EPlayMode.OfflinePlayMode)
            {
                if (initializeParameters == null)
                {
                    if (CdnConfig == null)
                    {
                        CdnConfig = Resources.Load<CDNConfig>("CDNConfig");
                    }
                    var buildinFileSystemParams =
                        FileSystemParameters.CreateDefaultBuiltinFileSystemParameters();
                    buildinFileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, new FileStreamDecryption());
                    if (BuildInPackageConfig != null && BuildInPackageConfig.PackageName.Contains(packageName))
                        buildinFileSystemParams.AddParameter(EFileSystemParameter.CopyBuiltinPackageManifest, true);
                    buildinFileSystemParams.AddParameter(EFileSystemParameter.InstallCleanupMode, EInstallCleanupMode.ClearAllManifestFiles);
                    var initParameters = new OfflinePlayModeOptions();
                    initParameters.BuiltinFileSystemParameters = buildinFileSystemParams;
                    initializeParameters = initParameters;
                }

                var op = package.InitializePackageAsync(initializeParameters);
                await op;
                if (op.Status == EOperationStatus.Failed)
                {
                    Log.Error(op.Error);
                }
            }
            // 联机运行模式
            else
            {
                if (initializeParameters == null)
                {
                    if (CdnConfig == null)
                    {
                        CdnConfig = Resources.Load<CDNConfig>("CDNConfig");
                    }

                    IRemoteService remoteService = new RemoteServices(CdnConfig);
                    var cacheFileSystemParams =
                        FileSystemParameters.CreateDefaultSandboxFileSystemParameters(remoteService);
                    cacheFileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, new FileStreamDecryption());
                    var buildinFileSystemParams =
                        FileSystemParameters.CreateDefaultBuiltinFileSystemParameters();
                    buildinFileSystemParams.AddParameter(EFileSystemParameter.AssetBundleDecryptor, new FileStreamDecryption());
                    if (BuildInPackageConfig != null && BuildInPackageConfig.PackageName.Contains(packageName))
                        buildinFileSystemParams.AddParameter(EFileSystemParameter.CopyBuiltinPackageManifest, true);
                    buildinFileSystemParams.AddParameter(EFileSystemParameter.InstallCleanupMode, EInstallCleanupMode.ClearAllManifestFiles);
                    var initParameters = new HostPlayModeOptions();
                    initParameters.BuiltinFileSystemParameters = buildinFileSystemParams;
                    initParameters.CacheFileSystemParameters = cacheFileSystemParams;
                    initializeParameters = initParameters;
                }

                var op = package.InitializePackageAsync(initializeParameters);
                await op;
                if (op.Status == EOperationStatus.Failed)
                {
                    Log.Error(op.Error);
                }
            }
#endif
            string version;
            if (mode == EPlayMode.EditorSimulateMode)
            {
                version = "Simulate";
            }
            else
            {
                //先用内置版本，等进去后再热更
                version = GetPackageVersion(packageName).ToString();
            }
            
            var manifestOp = package.LoadPackageManifestAsync(new LoadPackageManifestOptions(version, 0));
            await manifestOp;
            if (manifestOp.Status != EOperationStatus.Succeeded)
            {
                Log.Error("加载本地资源清单文件失败！\r\n" + manifestOp.Error);
            }
        }

        /// <summary>
        /// 异步获取包，必要时初始化
        /// </summary>
        /// <param name="package"></param>
        /// <returns></returns>
        public async ETTask<ResourcePackage> GetPackageAsync(string package)
        {
            if (package == null) package = Define.DefaultName;
            if (packages.TryGetValue(package, out var res))
            {
                return res;
            }

            res = YooAssets.CreatePackage(package);
            packages.Add(package, res);
            await InitPackage(PlayMode, res);
            return res;
        }

        /// <summary>
        /// 同步获取包，注意只能是已经初始化过的
        /// </summary>
        /// <param name="package"></param>
        /// <returns></returns>
        public ResourcePackage GetPackageSync(string package)
        {
            if (package == null) package = Define.DefaultName;
            if (packages.TryGetValue(package, out var res))
            {
                return res;
            }

            Log.Error("GetPackageSync fail package =" + package);
            GetPackageAsync(package).Coroutine();
            return null;
        }

        public async ETTask UpdateConfig()
        {
            var op = DefaultPackage.LoadAssetAsync("config.bytes");
            await op;
            var conf = op.GetAssetObject<TextAsset>().text;
            Config = JsonHelper.FromJson<PackageConfig>(conf);
            if (Config == null)
            {
                Log.Error("UpdateConfig Config == null");
            }

            op.Release();
        }

        public async ETTask UnloadUnusedAssets(string package)
        {
            if (package == null) package = Define.DefaultName;
            if (!packages.TryGetValue(package, out var packageInfo))
            {
                return;
            }

            var task = packageInfo.UnloadUnusedAssetsAsync(new UnloadUnusedAssetsOptions(10));
            await task;
            if (task.Status != EOperationStatus.Succeeded)
            {
                Log.Error("UnloadUnusedAssets fail \r\n" + task.Error);
            }
        }

        public async ETTask ForceUnloadAllAssets(string package)
        {
            if (package == null) package = Define.DefaultName;
            if (!packages.TryGetValue(package, out var packageInfo))
            {
                return;
            }

            var task = packageInfo.UnloadAllAssetsAsync(new UnloadAllAssetsOptions(false, false));
            await task;
            if (task.Status != EOperationStatus.Succeeded)
            {
                Log.Error("ForceUnloadAllAssets fail \r\n" + task.Error);
            }
        }

        public AssetHandle LoadAssetSync<T>(string path, string package) where T : UnityEngine.Object
        {
            var packageInfo = GetPackageSync(package);
            if (packageInfo == null) return null;
            return packageInfo.LoadAssetSync<T>(path);
        }

        public AssetHandle LoadAssetSync(AssetInfo assetInfo, string package)
        {
            var packageInfo = GetPackageSync(package);
            if (packageInfo == null) return null;
            return packageInfo.LoadAssetSync(assetInfo);
        }

        public AssetHandle LoadAssetAsync(AssetInfo assetInfo, string package)
        {
            var packageInfo = GetPackageSync(package);
            if (packageInfo == null) return null;
            return packageInfo.LoadAssetAsync(assetInfo);
        }

        public AssetHandle LoadAssetAsync<T>(string path, string package) where T : UnityEngine.Object
        {
            var packageInfo = GetPackageSync(package);
            if (packageInfo == null) return null;
            return packageInfo.LoadAssetAsync<T>(path);
        }

        public SceneHandle LoadSceneAsync(string path, LoadSceneMode mode, string package, bool suspendLoad = false)
        {
            var packageInfo = GetPackageSync(package);
            if (packageInfo == null) return null;
            // v3：suspendLoad 语义反转为 allowSceneActivation
            return packageInfo.LoadSceneAsync(path, mode, allowSceneActivation: !suspendLoad);
        }

        public ResourceDownloaderOperation CreateResourceDownloader(int downloadingMaxNumber, int failedTryAgain,
            int timeout, string package, string[] tags = null)
        {
            var packageInfo = GetPackageSync(package);
            if (packageInfo == null) return null;
            // v3：下载器改用 Options（timeout 由 EFileSystemParameter.DownloadWatchdogTimeout 配置）
            if (tags == null)
                return packageInfo.CreateResourceDownloader(new ResourceDownloaderOptions(downloadingMaxNumber, failedTryAgain));
            return packageInfo.CreateResourceDownloader(new ResourceDownloaderOptions(tags, downloadingMaxNumber, failedTryAgain));
        }

        public LoadPackageManifestOperation UpdatePackageManifestAsync(string packageVersion, int timeout,
            string package)
        {
            var packageInfo = GetPackageSync(package);
            if (packageInfo == null) return null;
            return packageInfo.LoadPackageManifestAsync(new LoadPackageManifestOptions(packageVersion, timeout));
        }

        public AssetInfo[] GetAssetInfos(string tag, string package)
        {
            var packageInfo = GetPackageSync(package);
            if (packageInfo == null) return Array.Empty<AssetInfo>();
            return packageInfo.GetAssetInfos(tag);
        }

        public int GetPackageVersion(string package = Define.DefaultName)
        {
            return UnityEngine.PlayerPrefs.GetInt("PACKAGE_VERSION_" + package, -1);
        }

    }
}