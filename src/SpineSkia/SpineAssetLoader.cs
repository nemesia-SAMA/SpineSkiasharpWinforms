using System;
using System.Collections.Generic;

namespace SpineSkia
{
    /// <summary>
    /// 场景层/工具层传入的资产描述。这里只持有路径和加载选项，不解析 manifest 文件；
    /// manifest 的解析、缓存 key 和皮肤选择仍由场景/工具层负责。
    /// </summary>
    public class SpineAssetManifestEntry
    {
        public string SkeletonPath { get; set; }
        public string AtlasPath { get; set; }
        public string TextureDirectory { get; set; }
        public IReadOnlyDictionary<string, string> PageTexturePaths { get; set; }
        public bool PremultipliedAlpha { get; set; }
    }

    public interface ISpineAssetLoader
    {
        SpineAsset LoadAsset(SpineAssetManifestEntry entry);
        SpineLoadResult TryLoadAsset(SpineAssetManifestEntry entry);
    }

    /// <summary>把 manifest 条目解析成共享 SpineAsset 的稳定入口。</summary>
    public class SpineAssetLoader : ISpineAssetLoader
    {
        public virtual SpineAsset LoadAsset(SpineAssetManifestEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (string.IsNullOrEmpty(entry.SkeletonPath))
                throw new ArgumentException("SkeletonPath 不能为空", nameof(entry));

            return SpineAsset.FromFiles(entry.SkeletonPath, entry.AtlasPath,
                entry.TextureDirectory, entry.PageTexturePaths, entry.PremultipliedAlpha);
        }

        public virtual SpineLoadResult TryLoadAsset(SpineAssetManifestEntry entry)
        {
            try
            {
                return SpineLoadResult.Ok(LoadAsset(entry));
            }
            catch (Exception exception)
            {
                return SpineLoadResult.FromException(exception);
            }
        }
    }
}
