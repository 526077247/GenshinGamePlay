using System;
using System.Collections.Generic;
using ProtoBuf;
using UnityEngine;
using YooAsset;

namespace TaoTie
{
    public class ConfigSceneGroupCategory: IManager
    {
        public static ConfigSceneGroupCategory Instance { get; private set; }

        #region IManager

        private Dictionary<ulong, ConfigSceneGroup> dict;
        private List<ConfigSceneGroup> list;

        public void Init()
        {
            Instance = this;
            list = new List<ConfigSceneGroup>();
            dict = new Dictionary<ulong, ConfigSceneGroup>();
        }

        public async ETTask LoadAsync()
        {
            var sceneGroups = PackageManager.Instance.GetAssetInfos("sceneGroup", null);
            for (int i = 0; i < sceneGroups.Length; i++)
            {
                if (sceneGroups[i].AssetPath.EndsWith("json") && Define.ConfigType != 0)
                {
                    continue;
                }
                if (sceneGroups[i].AssetPath.EndsWith("bytes") && Define.ConfigType != 1)
                {
                    continue;
                }
                var op = PackageManager.Instance.LoadAssetAsync(sceneGroups[i], null);
                await op;
                if (op.AssetObject is TextAsset textAsset)
                {
                    if (Define.ConfigType == 0)
                    {
                        var item = JsonHelper.FromJson<ConfigSceneGroup>(textAsset.text);
                        if(item.Disable) continue;
                        if (!dict.ContainsKey(item.Id))
                        {
                            list.Add(item);
                            dict[item.Id] = item;
                        }
                        else
                        {
                            Log.Error("ConfigSceneGroup id重复 "+item.Id);
                        }
                    }
                    else if (Define.ConfigType == 1)
                    {
                        try
                        {
                            var item = ProtobufHelper.FromBytes<ConfigSceneGroup>(textAsset.bytes);
                            if(item.Disable) continue;
                            if (!dict.ContainsKey(item.Id))
                            {
                                list.Add(item);
                                dict[item.Id] = item;
                            }
                            else
                            {
                                Log.Error("ConfigSceneGroup id重复 "+item.Id);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Error(sceneGroups[i].AssetPath+"\r\n"+ex);
                        }
                    }
                }
                op.Release();
            }
        }

        public void Destroy()
        {
            Instance = null;
            dict = null;
            list = null;
        }

        #endregion

        public ConfigSceneGroup Get(ulong id)
        {
            this.dict.TryGetValue(id, out ConfigSceneGroup item);

            if (item == null)
            {
                throw new Exception($"配置找不到，配置表名: {nameof (ConfigSceneGroup)}，配置id: {id}");
            }

            return item;
        }
        public Dictionary<ulong, ConfigSceneGroup> GetAll()
        {
            return dict;
        }
        public List<ConfigSceneGroup> GetAllList()
        {
            return list;
        }
    }
}