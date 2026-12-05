using System.IO;
using TaoTie;
using YooAsset.Editor;

namespace YooAsset
{
	
	[DisplayName("收集Unit")]
	public class CollectUnit : IAssetFilterRule
	{
		public string FindAssetType => EAssetFilterType.All.ToString();

		public bool IsCollectAsset(AssetFilterRuleData data)
		{
			if (data.AssetPath.Contains("/Edit/")) return false;
			var ext = Path.GetExtension(data.AssetPath);
			return ext == ".prefab" || (Define.ConfigType == 1?ext == ".bytes": ext == ".json") || ext == ".controller" || 
			       data.AssetPath.Contains("Common");
		}
	}
	
	[DisplayName("收集Unit依赖")]
	public class CollectUnitDepend : IAssetFilterRule
	{
		public string FindAssetType => EAssetFilterType.All.ToString();

		public bool IsCollectAsset(AssetFilterRuleData data)
		{
			if (data.AssetPath.Contains("/Edit/")) return false;
			var ext = Path.GetExtension(data.AssetPath);
			if(Define.ConfigType == 0 && ext == ".bytes") return false;
			return !(ext == ".prefab" || (Define.ConfigType == 1?ext == ".bytes": ext == ".json") || ext == ".controller" || 
			         data.AssetPath.Contains("Common"));
		}
	}
	
	[DisplayName("收集UI")]
	public class CollectUI : IAssetFilterRule
	{
		public string FindAssetType => EAssetFilterType.All.ToString();

		public bool IsCollectAsset(AssetFilterRuleData data)
		{
			if (data.AssetPath.Contains("/Animations/")) return false;
			if (data.AssetPath.Contains("/Atlas/")) return false;
			if (data.AssetPath.Contains("/Spine/")) return data.AssetPath.EndsWith("asset");
			return true;
		}
	}
	
	[DisplayName("收集UI依赖")]
	public class CollectUIDepend : IAssetFilterRule
	{
		public string FindAssetType => EAssetFilterType.All.ToString();

		public bool IsCollectAsset(AssetFilterRuleData data)
		{
			if (data.AssetPath.Contains("/Animations/")) return true;
			if (data.AssetPath.Contains("/Atlas/")) return true;
			if (data.AssetPath.Contains("/Spine/")) return !data.AssetPath.EndsWith("asset");
			return false;
		}
	}

	[DisplayName("收集EditorConfig")]
	public class CollectEditorConfig : IAssetFilterRule
	{
		public string FindAssetType => EAssetFilterType.All.ToString();

		public bool IsCollectAsset(AssetFilterRuleData data)
		{
			if(Define.ConfigType == 1)
				return data.AssetPath.EndsWith(".bytes");
			return data.AssetPath.EndsWith(".json");

		}
	}
}
