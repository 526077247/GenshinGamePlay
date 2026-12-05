using System;
using System.Collections.Generic;
using UnityEngine;
using YooAsset;

namespace TaoTie
{
    public class OtherPackageUpdateProcess: UpdateProcess
    {
        private string[] PackageNames;
        public Func<ETTask<bool>> OnUpdateFail;
        public bool ForceUpdate = false;
        private PackageConfig Config => PackageManager.Instance.Config;
        private OtherPackageUpdateProcess(){}
        public OtherPackageUpdateProcess(params string[] packageNames)
        {
            PackageNames = packageNames;
        }
        public override async ETTask<UpdateRes> Process(UpdateTask task)
        {
            if (PackageNames == null || PackageNames.Length <= 0) return UpdateRes.Over;
            // 非网络运行模式下跳过。
            if (PackageManager.Instance.PlayMode == EPlayMode.WebPlayMode && 
                PackageManager.Instance.PlayMode == EPlayMode.HostPlayMode)
            {
                Log.Info("非网络运行模式");
                return UpdateRes.Over;
            }

            Log.Info("初始化分包");
            using (ListComponent<ETTask<ResourcePackage>> tasks = ListComponent<ETTask<ResourcePackage>>.Create())
            {
                for (int i = 0; i < PackageNames.Length; i++)
                {
                    tasks.Add(PackageManager.Instance.GetPackageAsync(PackageNames[i]));
                }
                await ETTaskHelper.WaitAll(tasks);
            }

            Log.Info("更新分包补丁清单");
            for (int i = 0; i < PackageNames.Length; i++)
            {
                await PackageManager.Instance.GetPackageAsync(PackageNames[i]);
                var maxVer = Config.GetPackageMaxVersion(PackageNames[i]);
                var version = PackageManager.Instance.GetPackageVersion(PackageNames[i]);
                if (version != maxVer)
                {
                    var op = PackageManager.Instance.UpdatePackageManifestAsync(maxVer.ToString(), task.TimeOut, null);
                    await op;
                    if(op.Status!= EOperationStatus.Succeeded)
                    {
                        Log.Error(op.Error);
                        return await UpdateFail(task, maxVer != version);
                    }
                }
            }
            
            Log.Info("创建分包补丁下载器.");
            ResourceDownloaderOperation downloader = null;
            for (int i = 0; i < PackageNames.Length; i++)
            {
                var temp = PackageManager.Instance.CreateResourceDownloader(task.DownloadingMaxNum, task.FailedTryAgain, task.TimeOut, PackageNames[i]);
                if (temp.TotalDownloadCount != 0)
                {
                    if (downloader == null)
                    {
                        downloader = temp;
                    }
                    else
                    {
                        downloader.Combine(temp);
                    }
                }
            }

            if (downloader == null || downloader.TotalDownloadCount == 0)
            {
                Log.Info("没有发现分包需要下载的资源");
                return UpdateRes.Over;
            }
            
            //获取需要更新的大小
            var size = downloader.TotalDownloadBytes;
            //提示给用户
            Log.Info("分包 downloadSize " + size);
            double sizeMb = size / (1024f * 1024f);
            Log.Info("CheckOtherPackageUpdate res size_mb is " + sizeMb);//不屏蔽
            if (sizeMb > 0 && sizeMb < 0.01) sizeMb = 0.01;
           

            var ct = I18NManager.Instance.I18NGetParamText(I18NKey.Update_Info, sizeMb.ToString("0.00"));
            var btnState = await task.ShowMsgBoxView(ct, I18NKey.Global_Btn_Confirm,
                ForceUpdate ? I18NKey.Btn_Exit : I18NKey.Update_Skip);
            if (!btnState)
            {
                if (ForceUpdate)
                {
                    BridgeHelper.Quit();
                    return UpdateRes.Quit;
                }

                //版本号设回去
                return await ResetVersion(task);
            }
            
            //开始进行更新
            task.SetDownloadSize(size,0);

            //更新资源
            var downloadedBundleNames = new HashSet<string>();
            downloader.DownloadFileStarted += (a) =>
            {
                downloadedBundleNames.Add(a.BundleName);
            };
            downloader.DownloadProgressChanged += (a) =>
            {
                task.SetDownloadSize(a.TotalDownloadBytes, a.CurrentDownloadBytes);
            };
            downloader.StartDownload();
            Log.Info("CheckOtherPackageUpdate DownloadContent begin");
            await downloader;

            if (downloader.Status != EOperationStatus.Succeeded)
            {
                Log.Error(downloader.Error);
                return await UpdateFail(task, true);
            }
            
            Log.Info("CheckOtherPackageUpdate DownloadContent Success");

            // 精确判断：本次更新的 bundle 中是否存在已加载（驻留内存）的 bundle。
            // 分包下载器 Combine 后事件会逐条触发，诊断需覆盖所有参与更新的包裹。
            var packageArray = new ResourcePackage[PackageNames.Length];
            for (int i = 0; i < PackageNames.Length; i++)
                packageArray[i] = PackageManager.Instance.GetPackageSync(PackageNames[i]);

            var loadedBundleNames = PackageManager.GetLoadedBundleNames(packageArray);
            bool needRestart = loadedBundleNames == null
                ? downloader.TotalDownloadCount > 0
                : loadedBundleNames.Overlaps(downloadedBundleNames);
            Log.Info($"CheckOtherPackageUpdate loaded bundles={loadedBundleNames?.Count ?? -1}, updated bundles={downloadedBundleNames.Count}");

            if (needRestart)
            {
                Log.Info("CheckOtherPackageUpdate Need Restart");
                return UpdateRes.Restart;
            }

            return UpdateRes.Over;
            
        }

        /// <summary>
        /// 下载失败
        /// </summary>
        /// <param name="task"></param>
        /// <returns></returns>
        private async ETTask<UpdateRes> UpdateFail(UpdateTask task, bool reset)
        {
            bool btnState;
            if (OnUpdateFail != null)
            {
                btnState = await OnUpdateFail();
            }
            else
            {
                btnState = await task.ShowMsgBoxView(I18NKey.Update_Get_Fail, I18NKey.Update_ReTry,
                    this.ForceUpdate ? I18NKey.Btn_Exit : I18NKey.Update_Skip);
            } 
            if (btnState)
            {
                return await this.Process(task);
            }
            else if(this.ForceUpdate)
            {
                BridgeHelper.Quit();
                return UpdateRes.Quit;
            }

            if(reset) return await ResetVersion(task);
            return UpdateRes.Over;
        }
        
        /// <summary>
        /// 版本号设回去
        /// </summary>
        /// <param name="task"></param>
        /// <returns></returns>
        private async ETTask<UpdateRes> ResetVersion(UpdateTask task)
        {
            bool res = true;
            for (int i = 0; i < PackageNames.Length; i++)
            {
                var version = PackageManager.Instance.GetPackageVersion(PackageNames[i]);
                if (version < 0) continue;
                var op = PackageManager.Instance
                    .UpdatePackageManifestAsync(version.ToString(), task.TimeOut, null);
                await op;
                if (op.Status != EOperationStatus.Succeeded)
                {
                    res &= op.Status == EOperationStatus.Succeeded;
                }
                else
                {
                    Log.Error(op.Error);
                }
                if (!res)
                {
                    break;
                }
            }

            if(!res)
            {
                //设回去失败
                var btnState =
                    await task.ShowMsgBoxView(I18NKey.Update_Get_Fail, I18NKey.Update_ReTry, I18NKey.Btn_Exit);
                if (btnState)
                {
                    return await Process(task);
                }
                else
                {
                    BridgeHelper.Quit();
                    return UpdateRes.Quit;
                }
            }
            return UpdateRes.Over;
        }
    }
}