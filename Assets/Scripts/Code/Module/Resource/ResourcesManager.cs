using System.Collections.Generic;
using YooAsset;
using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TaoTie
{
    /// <summary>
    /// <para>资源管理系统：提供资源加载管理</para>
    /// <para>注意：</para>
    /// <para>1、只提供异步接口，即使内部使用的是同步操作，对外来说只有异步</para>
    /// <para>2、对于串行执行一连串的异步操作，建议使用协程（用同步形式的代码写异步逻辑），回调方式会使代码难读</para>
    /// <para>3、理论上做到逻辑层脚本对AB名字是完全透明的，所有资源只有packagePath的概念，这里对路径进行处理</para>
    /// </summary>
    public class ResourcesManager : IManager, IManager<IPackageFinder>
    {
        public static ResourcesManager Instance { get; private set; }
        private Dictionary<object, AssetHandle> temp;
        private List<AssetHandle> cachedAssetOperationHandles;
        private List<AssetHandle> persistentAssetOperationHandles;
        public IPackageFinder packageFinder { get; private set; }
        private HashSet<AssetHandle> loadingOp;
        private SceneHandle preloadScene;
        
        #region override

        public void Init()
        {
            Instance = this;
            if(packageFinder==null)packageFinder = new DefaultPackageFinder();
            temp = new Dictionary<object, AssetHandle>(512);
            cachedAssetOperationHandles = new List<AssetHandle>(512);
            persistentAssetOperationHandles = new List<AssetHandle>(4);
            loadingOp = new HashSet<AssetHandle>();
        }

        public void Init(IPackageFinder finder)
        {
            packageFinder = finder;
            Init();
        }

        public void Destroy()
        {
            Instance = null;
            ClearAssetsCache();
        }

        #endregion

        /// <summary>
        /// 是否有加载任务正在进行
        /// </summary>
        /// <returns></returns>
        public bool IsProcessRunning()
        {
            return loadingOp.Count > 0;
        }
        /// <summary>
        /// 是否有预加载场景正在进行
        /// </summary>
        /// <returns></returns>
        public bool IsPreloadScene()
        {
            return preloadScene != null;
        }
        
        /// <summary>
        /// 从Resources加载资源
        /// </summary>
        /// <param name="path"></param>
        /// <param name="callback"></param>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        public ETTask<T> LoadAsyncFromResources<T>(string path, Action<T> callback = null)
            where T : UnityEngine.Object
        {
            ETTask<T> res = ETTask<T>.Create(true);
            if (string.IsNullOrEmpty(path))
            {
                Log.Error("path is empty");
                callback?.Invoke(null);
                res.SetResult(null);
                return res;
            }

            path = path.Replace(Define.ResourcesName + "/","");
            if (path.Contains("."))
                path = path.Split(".")[0];
            var op = Resources.LoadAsync<T>(path);
            
            op.completed += (_) =>
            {
                var obj = op.asset as T;
                callback?.Invoke(obj);
                res.SetResult(obj);
            };
            return res;

        }

        /// <summary>
        /// 异步加载Asset
        /// </summary>
        /// <param name="path"></param>
        /// <param name="callback"></param>
        /// <param name="package"></param>
        /// <param name="isPersistent">是否常驻内存</param>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        public ETTask<T> LoadAsync<T>(string path, Action<T> callback = null, string package = null, bool isPersistent = false)
            where T : UnityEngine.Object
        {
#if UNITY_WEBGL && UNITY_EDITOR
            if (preloadScene != null)
            {
                Log.Error("Webgl平台preloadScene之后直到Scene彻底加载完成，都不能进行加载资源会卡住，PC上会进行检测");
            }
#endif
            ETTask<T> res = ETTask<T>.Create(true);
            if (string.IsNullOrEmpty(path))
            {
                Log.Error("path is empty");
                callback?.Invoke(null);
                res.SetResult(null);
                return res;
            }

            if (package == null)
            {
                package = packageFinder.GetPackageName(path);
            }

            if (package == Define.ResourcesName)
            {
                return LoadAsyncFromResources(path, callback);
            }
            
            var handle = PackageManager.Instance.LoadAssetAsync<T>(path, package);
            if (handle == null)
            {
                Log.Error(package + "加载资源前未初始化！" + path);
                res.SetResult(null);
                callback?.Invoke(null);
                return res;
            }

            loadingOp.Add(handle);
            handle.Completed += (op) =>
            {
                var obj = op.AssetObject as T;
                loadingOp.Remove(op);
                if (obj != null && !temp.ContainsKey(obj))
                {
                    temp.Add(op.AssetObject, op);
                    if(isPersistent)
                        persistentAssetOperationHandles.Add(op);
                    else
                        cachedAssetOperationHandles.Add(op);
                }
                else
                {
                    op.Release();
                }
                callback?.Invoke(obj);
                res.SetResult(obj);
            };
            return res;

        }

        /// <summary>
        /// 异步加载Asset，返回ETTask
        /// </summary>
        /// <param name="path"></param>
        /// <param name="callback"></param>
        /// <param name="package"></param>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        public ETTask LoadTask<T>(string path, Action<T> callback = null, string package = null)
            where T : UnityEngine.Object
        {
#if UNITY_WEBGL && UNITY_EDITOR
            if (preloadScene != null)
            {
                Log.Error("Webgl 平台preloadScene之后直到Scene彻底加载完成，都不能加载资源，PC上会进行检测");
            }
#endif
            ETTask task = ETTask.Create(true);
            if (package == null)
            {
                package = packageFinder.GetPackageName(path);
            }

            if (package == Define.ResourcesName)
            {
                LoadAsyncFromResources<T>(path, (data) =>
                {
                    callback?.Invoke(data);
                    task.SetResult();
                }).Coroutine();
                return task;
            }
            LoadAsync<T>(path, (data) =>
            {
                callback?.Invoke(data);
                task.SetResult();
            }, package).Coroutine();
            return task;
        }

        /// <summary>
        /// 加载场景
        /// </summary>
        /// <param name="path"></param>
        /// <param name="isAdditive"></param>
        /// <param name="package"></param>
        /// <returns></returns>
        public ETTask<SceneHandle> LoadSceneAsync(string path, bool isAdditive, string package = null)
        {
            ETTask<SceneHandle> res = ETTask<SceneHandle>.Create(true);
            if (string.IsNullOrEmpty(path))
            {
                Log.Error("path err : " + path);
                res.SetResult(null);
                return res;
            }
            
            if (preloadScene != null && path == preloadScene.GetAssetInfo().Address)
            {
                preloadScene.Completed += (op) => { res.SetResult(op); };
                preloadScene.AllowSceneActivation();
                return res;
            }

            if (package == null)
            {
                package = packageFinder.GetPackageName(path);
            }

            var handle = PackageManager.Instance.LoadSceneAsync(path,
                isAdditive ? LoadSceneMode.Additive : LoadSceneMode.Single, package);
            if (handle == null)
            {
                Log.Error(package + "加载资源前未初始化！" + path);
                res.SetResult(null);
                return res;
            }

            handle.Completed += (op) => { res.SetResult(op); };
            return res;
        }
        
        /// <summary>
        /// 预加载场景。不能取消，只能等场景加载完成
        /// </summary>
        /// <param name="path"></param>
        /// <param name="isAdditive"></param>
        /// <param name="package"></param>
        /// <returns></returns>
        public SceneHandle PreLoadScene(string path, bool isAdditive, string package = null)
        {
            if (string.IsNullOrEmpty(path))
            {
                Log.Error("path err : " + path);
                return null;
            }

            if (preloadScene != null)
            {
                if (preloadScene.GetAssetInfo().Address == path) return preloadScene;
                Log.Error("already preload scene:  " + preloadScene.GetAssetInfo().Address);
                preloadScene.AllowSceneActivation();
            }

            if (package == null)
            {
                package = packageFinder.GetPackageName(path);
            }

            var handle = PackageManager.Instance.LoadSceneAsync(path,
                isAdditive ? LoadSceneMode.Additive : LoadSceneMode.Single, package, true);
            if (handle == null)
            {
                Log.Error(package + "加载资源前未初始化！" + path);
                return null;
            }
            handle.Completed += (op) =>
            {
                if (op == preloadScene)
                {
                    preloadScene = null;
                }
                else
                {
                    op.UnloadSceneAsync();
                }
            };
            preloadScene = handle;
            return handle;
        }
        
        /// <summary>
        /// 清理所有load出来的非持久资源
        /// </summary>
        /// <param name="ignoreClearAssets">不需要清除的</param>
        public void CleanUp(List<UnityEngine.Object> ignoreClearAssets = null)
        {
            HashSetComponent<AssetHandle> ignore = null;
            if (ignoreClearAssets != null)
            {
                ignore = HashSetComponent<AssetHandle>.Create();
                for (int i = 0; i < ignoreClearAssets.Count; i++)
                {
                    ignore.Add(temp[ignoreClearAssets[i]]);
                }
            }

            for (int i = cachedAssetOperationHandles.Count - 1; i >= 0; i--)
            {
                if (ignore == null || !ignore.Contains(cachedAssetOperationHandles[i]))
                {
                    temp.Remove(cachedAssetOperationHandles[i].AssetObject);
                    cachedAssetOperationHandles[i].Release();
                    cachedAssetOperationHandles.RemoveAt(i);
                }
            }
            ignore?.Dispose();
        }
        /// <summary>
        /// 清理所有load出来的资源
        /// </summary>
        public void ClearAssetsCache()
        {
            for (int i = cachedAssetOperationHandles.Count - 1; i >= 0; i--)
            {
                temp.Remove(cachedAssetOperationHandles[i].AssetObject);
                cachedAssetOperationHandles[i].Release();
                cachedAssetOperationHandles.RemoveAt(i);
            }
            
            for (int i = persistentAssetOperationHandles.Count - 1; i >= 0; i--)
            {
                temp.Remove(persistentAssetOperationHandles[i].AssetObject);
                persistentAssetOperationHandles[i].Release();
                persistentAssetOperationHandles.RemoveAt(i);
            }
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        /// <param name="pooledGo"></param>
        public void ReleaseAsset(UnityEngine.Object pooledGo)
        {
            if (temp.TryGetValue(pooledGo, out var op))
            {
                op.Release();
                temp.Remove(pooledGo);
                cachedAssetOperationHandles.Remove(op);
                persistentAssetOperationHandles.Remove(op);
            }
        }

        /// <summary>
        /// 同步加载json配置
        /// </summary>
        /// <param name="path"></param>
        /// <returns></returns>
        public async ETTask<string> LoadConfigJsonAsync(string path)
        {
            if (string.IsNullOrEmpty(path)) return default;
            path += ".json";
            var file = await LoadAsync<TextAsset>(path);
            try
            {
                var text = file.text;
                ReleaseAsset(file);
                return text;
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }

            return null;
        }
        
        /// <summary>
        /// 同步加载二进制配置
        /// </summary>
        /// <param name="path"></param>
        /// <returns></returns>
        public async ETTask<byte[]> LoadConfigBytesAsync(string path)
        {
            if (string.IsNullOrEmpty(path)) return default;
            path += ".bytes";
            var file = await LoadAsync<TextAsset>(path);
            try
            {
                var bytes = file.bytes;
                ReleaseAsset(file);
                return bytes;
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
            return null;
        }
        
        /// <summary>
        /// Shader预热
        /// </summary>
        public async ETTask ShaderWarmUp()
        {
            ShaderVariantCollection svc = 
                await LoadAsync<ShaderVariantCollection>("RenderAssets/ShaderVariants.shadervariants");
            if (svc == null) return;
            svc.WarmUp();
            ReleaseAsset(svc);
            //等1帧，释放后立即切场景，可能导致部分机型crash
            await UnityLifeTimeHelper.WaitNextUpdateFinish();
        }
    }
}