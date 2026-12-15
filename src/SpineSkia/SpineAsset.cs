using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Threading;
using SkiaSharp;
using Spine;

namespace SpineSkia
{
    /// <summary>
    /// 可共享的只读 Spine 资产：SkeletonData、图集、多页贴图和逐页 Shader。
    /// 同一角色/皮肤的多个 <see cref="SpineInstance"/> 共用一份实例，避免重复解码和重建 Shader。
    /// </summary>
    public interface ISpineAsset : IDisposable
    {
        string Name { get; }
        SkeletonData Data { get; }
        Atlas Atlas { get; }
        IReadOnlyDictionary<string, SKBitmap> Pages { get; }
        SKRect SetupBounds { get; }
        SKPoint FootAnchor { get; }
        IReadOnlyList<string> AnimationNames { get; }
        bool IsDisposed { get; }
        int PageCount { get; }
        int AnimationCount { get; }
        SpineInstance CreateInstance();
        void RecomputeBounds();
        SpineAsset AddRef();
        void Release();
    }

    /// <summary>
    /// 共享资产的实现。默认由调用方持有 1 个引用（或由 <see cref="SpineAssetCache"/> 托管），
    /// 每个 <see cref="SpineInstance"/> 会额外 AddRef；最后一个引用释放时才会释放贴图、Shader 和 Page。
    /// </summary>
    public class SpineAsset : ISpineAsset
    {
        private readonly object _sync = new object();
        private readonly List<SpineTexturePage> _texturePages = new List<SpineTexturePage>();
        private readonly List<SKBitmap> _ownedBitmaps = new List<SKBitmap>();
        private readonly ConcurrentDictionary<int[], ushort[]> _triangleIndices =
            new ConcurrentDictionary<int[], ushort[]>();
        private readonly Dictionary<string, SKBitmap> _pageBitmaps;
        private int _refCount = 1;
        private int _ownerDisposed;
        private int _resourcesDisposed;

        public string Name { get; }
        public SkeletonData Data { get; }
        public Atlas Atlas { get; }
        public IReadOnlyDictionary<string, SKBitmap> Pages { get; }
        public SKRect SetupBounds { get; private set; }
        public SKPoint FootAnchor { get; set; }
        public IReadOnlyList<string> AnimationNames { get; }

        public bool IsDisposed => Volatile.Read(ref _refCount) <= 0;
        public int PageCount => _pageBitmaps.Count;
        public int AnimationCount => AnimationNames.Count;

        /// <summary>
        /// 用已经解析好的 SkeletonData/Atlas 和多页贴图构造共享资产。
        /// 成功构造后本对象接管 <paramref name="pages"/> 中所有位图的所有权；
        /// 构造失败时也会释放这些位图，调用方不要再 Dispose。此前的 AtlasPage.rendererObject
        /// 会被替换为内部逐页缓存对象。
        /// </summary>
        public SpineAsset(
            string name,
            SkeletonData data,
            Atlas atlas,
            IReadOnlyDictionary<string, SKBitmap> pages,
            IReadOnlyList<AtlasPage> atlasPages = null)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (atlas == null) throw new ArgumentNullException(nameof(atlas));
            if (pages == null) throw new ArgumentNullException(nameof(pages));

            Name = string.IsNullOrEmpty(name) ? "spine" : name;
            Data = data;
            Atlas = atlas;

            _pageBitmaps = new Dictionary<string, SKBitmap>(StringComparer.Ordinal);
            try
            {
                foreach (var pair in pages)
                {
                    if (pair.Key == null) throw new ArgumentException("图集页名称不能为空", nameof(pages));
                    var bitmap = pair.Value ?? throw new ArgumentException("图集页贴图不能为空: " + pair.Key, nameof(pages));
                    _pageBitmaps[pair.Key] = bitmap;
                    if (!ContainsBitmap(bitmap)) _ownedBitmaps.Add(bitmap);
                }

                Pages = new ReadOnlyDictionary<string, SKBitmap>(
                    new Dictionary<string, SKBitmap>(_pageBitmaps, StringComparer.Ordinal));

                if (atlasPages == null)
                {
                    var discovered = new List<AtlasPage>();
                    foreach (AtlasRegion region in atlas)
                    {
                        if (region.page != null && !discovered.Contains(region.page))
                            discovered.Add(region.page);
                    }
                    atlasPages = discovered;
                }

                foreach (var page in atlasPages)
                {
                    if (!_pageBitmaps.TryGetValue(page.name, out var bitmap))
                        throw new ArgumentException("图集页缺少贴图: " + page.name, nameof(pages));
                    var texturePage = new SpineTexturePage(page.name, bitmap,
                        page.width, page.height, MapAtlasFilter(page));
                    page.rendererObject = texturePage;
                    _texturePages.Add(texturePage);
                }

                var names = new List<string>();
                foreach (var animation in data.Animations) names.Add(animation.Name);
                AnimationNames = names;

                var setup = new Skeleton(data);
                setup.SetToSetupPose();
                setup.UpdateWorldTransform();
                SpineSetupBounds.Compute(setup, out var bounds, out var anchor);
                SetupBounds = bounds;
                FootAnchor = anchor;
            }
            catch
            {
                // 构造失败时，所有权已经在本对象手里，不能把未释放的贴图留给调用方。
                DisposeResourcesCore();
                throw;
            }
        }

        public virtual SpineAsset AddRef()
        {
            while (true)
            {
                int count = Volatile.Read(ref _refCount);
                if (count <= 0) throw new ObjectDisposedException(nameof(SpineAsset));
                if (Interlocked.CompareExchange(ref _refCount, count + 1, count) == count) return this;
            }
        }

        public virtual void Release()
        {
            int count = Interlocked.Decrement(ref _refCount);
            if (count == 0)
            {
                DisposeResources();
            }
            else if (count < 0)
            {
                throw new InvalidOperationException("SpineAsset 引用计数已经归零，不能重复 Release");
            }
        }

        public virtual SpineInstance CreateInstance()
        {
            EnsureAlive();
            return new SpineInstance(this);
        }

        public virtual void RecomputeSetupBounds()
        {
            EnsureAlive();
            var setup = new Skeleton(Data);
            setup.SetToSetupPose();
            setup.UpdateWorldTransform();
            SpineSetupBounds.Compute(setup, out var bounds, out var anchor);
            SetupBounds = bounds;
            FootAnchor = anchor;
        }

        public virtual void RecomputeBounds()
        {
            RecomputeSetupBounds();
        }

        public string[] GetPageNames()
        {
            var names = new string[_pageBitmaps.Count];
            _pageBitmaps.Keys.CopyTo(names, 0);
            return names;
        }

        public SKBitmap GetPageBitmap(string pageName)
        {
            if (pageName != null && _pageBitmaps.TryGetValue(pageName, out var bitmap)) return bitmap;
            return null;
        }

        public string GetAnimationName(int index)
        {
            return AnimationNames[index];
        }

        /// <summary>按附件三角形数组缓存索引；相同 SkeletonData 的所有实例共享。</summary>
        internal ushort[] GetTriangleIndices(int[] triangles)
        {
            if (triangles == null) throw new ArgumentNullException(nameof(triangles));
            return _triangleIndices.GetOrAdd(triangles, source =>
            {
                var indices = new ushort[source.Length];
                for (int i = 0; i < source.Length; i++) indices[i] = (ushort)source[i];
                return indices;
            });
        }

        /// <summary>按磁盘文件加载完整的单页/多页资产。</summary>
        public static SpineAsset FromFiles(string skeletonPath)
        {
            return FromFiles(skeletonPath, null, null, null);
        }

        public static SpineAsset FromFiles(string skeletonPath, string atlasPath)
        {
            return FromFiles(skeletonPath, atlasPath, null, null);
        }

        public static SpineAsset FromFiles(string skeletonPath, string atlasPath, string textureDirectory)
        {
            return FromFiles(skeletonPath, atlasPath, textureDirectory, null);
        }

        /// <summary>
        /// 加载资产。图集页默认按 atlas 同目录（或 <paramref name="textureDirectory"/>）解析；
        /// 也可以用 <paramref name="pageTexturePaths"/> 按 atlas page 名显式指定文件。
        /// </summary>
        public static SpineAsset FromFiles(
            string skeletonPath,
            string atlasPath,
            string textureDirectory,
            IReadOnlyDictionary<string, string> pageTexturePaths)
        {
            return FromFiles(skeletonPath, atlasPath, textureDirectory, pageTexturePaths, false);
        }

        public static SpineAsset FromFiles(
            string skeletonPath,
            string atlasPath,
            string textureDirectory,
            IReadOnlyDictionary<string, string> pageTexturePaths,
            bool premultipliedAlpha)
        {
            if (string.IsNullOrEmpty(skeletonPath)) throw new ArgumentNullException(nameof(skeletonPath));
            if (!File.Exists(skeletonPath)) throw new FileNotFoundException("找不到骨骼文件", skeletonPath);

            string skeletonFullPath = Path.GetFullPath(skeletonPath);
            string skeletonDirectory = Path.GetDirectoryName(skeletonFullPath) ?? ".";
            string baseName = Path.GetFileNameWithoutExtension(skeletonFullPath);

            atlasPath = atlasPath ?? Path.Combine(skeletonDirectory, baseName + ".atlas");
            if (!File.Exists(atlasPath)) throw new FileNotFoundException("找不到图集文件", atlasPath);
            string atlasFullPath = Path.GetFullPath(atlasPath);
            string atlasDirectory = Path.GetDirectoryName(atlasFullPath) ?? skeletonDirectory;
            string textureRoot = string.IsNullOrEmpty(textureDirectory)
                ? atlasDirectory
                : Path.GetFullPath(textureDirectory);

            string atlasText = File.ReadAllText(atlasFullPath);
            bool isJson = skeletonFullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            string jsonText = isJson ? File.ReadAllText(skeletonFullPath) : null;
            byte[] skeletonBytes = isJson ? null : File.ReadAllBytes(skeletonFullPath);
            CheckSkeletonVersion(skeletonBytes, jsonText);

            var bitmaps = new Dictionary<string, SKBitmap>(StringComparer.Ordinal);
            bool handedOff = false;
            try
            {
                Atlas atlas;
                List<AtlasPage> atlasPages;
                try
                {
                    atlas = ParseAtlas(atlasText, out atlasPages);
                }
                catch (Exception exception)
                {
                    throw new SpineLoadException(SpineLoadError.InvalidAtlas,
                        "解析图集失败: " + exception.Message, null, exception);
                }

                foreach (var page in atlasPages)
                {
                    if (bitmaps.ContainsKey(page.name)) continue;

                    string pagePath = ResolvePagePath(page.name, textureRoot, atlasDirectory, pageTexturePaths);
                    var bitmap = SKBitmap.Decode(pagePath);
                    if (bitmap == null)
                        throw new SpineLoadException(SpineLoadError.DecodeFailed,
                            "无法解码图集页: " + pagePath);
                    bitmaps[page.name] = bitmap;
                }

                bitmaps = NormalizeBitmaps(bitmaps, premultipliedAlpha);
                var data = ParseSkeletonData(atlas, skeletonBytes, jsonText);
                handedOff = true;
                return new SpineAsset(baseName, data, atlas, bitmaps, atlasPages);
            }
            catch
            {
                if (!handedOff) DisposeBitmaps(bitmaps);
                throw;
            }
        }

        public static SpineLoadResult TryFromFiles(string skeletonPath)
        {
            return TryFromFiles(skeletonPath, null, null, null, false);
        }

        public static SpineLoadResult TryFromFiles(string skeletonPath, string atlasPath)
        {
            return TryFromFiles(skeletonPath, atlasPath, null, null, false);
        }

        public static SpineLoadResult TryFromFiles(string skeletonPath, string atlasPath, string textureDirectory)
        {
            return TryFromFiles(skeletonPath, atlasPath, textureDirectory, null, false);
        }

        public static SpineLoadResult TryFromFiles(
            string skeletonPath,
            string atlasPath,
            string textureDirectory,
            IReadOnlyDictionary<string, string> pageTexturePaths)
        {
            return TryFromFiles(skeletonPath, atlasPath, textureDirectory, pageTexturePaths, false);
        }

        public static SpineLoadResult TryFromFiles(
            string skeletonPath,
            string atlasPath,
            string textureDirectory,
            IReadOnlyDictionary<string, string> pageTexturePaths,
            bool premultipliedAlpha)
        {
            try
            {
                return SpineLoadResult.Ok(FromFiles(skeletonPath, atlasPath, textureDirectory, pageTexturePaths, premultipliedAlpha));
            }
            catch (Exception exception)
            {
                return SpineLoadResult.FromException(exception);
            }
        }

        /// <summary>
        /// 兼容旧的单页 <see cref="SpineModel"/>。为了避免与 SpineModel 的释放产生双重释放，
        /// 这里复制位图，由资产独立拥有；旧调用方仍应释放 SpineModel。
        /// </summary>
        public static SpineAsset FromModel(SpineModel model)
        {
            return FromModel(model, false);
        }

        /// <summary>单页贴图流的便捷入口；skeleton 流自动识别 JSON/二进制。</summary>
        public static SpineAsset FromStreams(Stream skeleton, Stream atlas, Stream texture, string name = null)
        {
            using (var model = SpineModel.FromStreams(skeleton, atlas, texture, name))
                return FromModel(model);
        }

        public static SpineAsset FromModel(SpineModel model, bool premultipliedAlpha)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            CheckSkeletonVersion(model.SkeletonBytes, model.JsonText);

            Atlas atlas;
            List<AtlasPage> atlasPages;
            try
            {
                atlas = ParseAtlas(model.AtlasText, out atlasPages);
            }
            catch (Exception exception)
            {
                throw new SpineLoadException(SpineLoadError.InvalidAtlas,
                    "解析图集失败: " + exception.Message, null, exception);
            }

            var data = ParseSkeletonData(atlas, model.SkeletonBytes, model.JsonText);
            var texture = model.Texture.Copy() ?? throw new InvalidOperationException("无法复制 SpineModel 贴图");
            try
            {
                if (NeedsUnpremultiply(texture, premultipliedAlpha))
                {
                    var normalized = ConvertToStraightAlpha(texture, premultipliedAlpha);
                    texture.Dispose();
                    texture = normalized;
                }
            }
            catch
            {
                texture.Dispose();
                throw;
            }

            if (atlasPages.Count == 0)
            {
                texture.Dispose();
                texture = null;
            }

            var bitmaps = new Dictionary<string, SKBitmap>(StringComparer.Ordinal);
            foreach (var page in atlasPages) bitmaps[page.name] = texture;

            bool handedOff = false;
            try
            {
                handedOff = true;
                return new SpineAsset(model.Name, data, atlas, bitmaps, atlasPages);
            }
            catch
            {
                if (!handedOff) texture?.Dispose();
                throw;
            }
        }

        private static Atlas ParseAtlas(string atlasText, out List<AtlasPage> atlasPages)
        {
            var loader = new AtlasPageStubLoader();
            var atlas = new Atlas(new StringReader(atlasText), "", loader);
            atlasPages = loader.Pages;
            return atlas;
        }

        private static SkeletonData ReadSkeletonData(Atlas atlas, byte[] skeletonBytes, string jsonText)
        {
            if (jsonText != null)
            {
                using (var reader = new StringReader(jsonText))
                    return new SkeletonJson(atlas).ReadSkeletonData(reader);
            }

            using (var stream = new MemoryStream(skeletonBytes ?? throw new ArgumentNullException(nameof(skeletonBytes))))
                return new SkeletonBinary(atlas).ReadSkeletonData(stream);
        }

        private static SkeletonData ParseSkeletonData(Atlas atlas, byte[] skeletonBytes, string jsonText)
        {
            try
            {
                return ReadSkeletonData(atlas, skeletonBytes, jsonText);
            }
            catch (Exception exception)
            {
                throw new SpineLoadException(SpineLoadError.InvalidData,
                    "解析骨架失败: " + exception.Message, null, exception);
            }
        }

        private static void CheckSkeletonVersion(byte[] skeletonBytes, string jsonText)
        {
            string version = GetSkeletonVersion(skeletonBytes, jsonText);
            if (string.IsNullOrEmpty(version)) return;

            version = version.Trim();
            if (version == "3.8.75")
            {
                throw new SpineLoadException(
                    SpineLoadError.UnsupportedVersion,
                    "Spine 3.8.75 导出存在已知兼容问题；请使用 3.8.x（推荐 3.8.99）重新导出。",
                    version);
            }

            if (!version.StartsWith("3.8.", StringComparison.Ordinal))
            {
                throw new SpineLoadException(
                    SpineLoadError.UnsupportedVersion,
                    $"不支持的 Spine 数据版本 {version}；当前运行时只支持 3.8.x。",
                    version);
            }
        }

        private static string GetSkeletonVersion(byte[] skeletonBytes, string jsonText)
        {
            try
            {
                if (jsonText != null)
                {
                    using (var document = JsonDocument.Parse(jsonText))
                    {
                        if (document.RootElement.TryGetProperty("skeleton", out var skeleton) &&
                            skeleton.TryGetProperty("spine", out var spine) &&
                            spine.ValueKind == JsonValueKind.String)
                            return spine.GetString();
                    }
                    return null;
                }

                if (skeletonBytes == null) return null;
                using (var stream = new MemoryStream(skeletonBytes))
                    return SkeletonBinary.GetVersionString(stream);
            }
            catch (Exception exception)
            {
                throw new SpineLoadException(SpineLoadError.InvalidData,
                    "解析骨架版本失败: " + exception.Message, null, exception);
            }
        }

        private static bool NeedsUnpremultiply(SKBitmap bitmap, bool premultipliedAlpha)
        {
            if (bitmap.AlphaType == SKAlphaType.Opaque) return false;
            // false 时保留 Skia 解码结果（PNG decode 正常会得到 Premul），不改变既有渲染。
            // true 时表示文件内容是 PMA：PNG 解码已额外乘过一次 alpha，需要再反预乘回到 straight。
            return premultipliedAlpha;
        }

        private static SKFilterQuality MapAtlasFilter(AtlasPage page)
        {
            // Nearest -> None；Linear -> Medium；任何 MipMap 变体 -> High。
            int quality = Math.Max(FilterRank(page.minFilter), FilterRank(page.magFilter));
            return quality == 0 ? SKFilterQuality.None
                : quality == 1 ? SKFilterQuality.Medium
                : SKFilterQuality.High;
        }

        private static int FilterRank(TextureFilter filter)
        {
            switch (filter)
            {
                case TextureFilter.Nearest: return 0;
                case TextureFilter.Linear: return 1;
                default: return 2;
            }
        }

        private static SKBitmap ConvertToStraightAlpha(SKBitmap source, bool contentIsPremultiplied)
        {
            var info = new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            var target = new SKBitmap(info);
            try
            {
                using (var pixmap = source.PeekPixels())
                {
                    if (pixmap == null || !pixmap.ReadPixels(info, target.GetPixels(), target.RowBytes, 0, 0))
                        throw new InvalidOperationException("无法读取/转换图集贴图像素");
                }

                // PNG 解码时 Skia 会按 straight 处理；若文件内容本身是 PMA，
                // 读成 Unpremul 后得到的仍是文件里的预乘 RGB，需要再反预乘一次。
                if (contentIsPremultiplied)
                    UnpremultiplyPixels(target);

                return target;
            }
            catch
            {
                target.Dispose();
                throw;
            }
        }

        private static void UnpremultiplyPixels(SKBitmap bitmap)
        {
            var pixels = bitmap.Pixels;
            for (int i = 0; i < pixels.Length; i++)
            {
                var color = pixels[i];
                if (color.Alpha == 0)
                {
                    pixels[i] = new SKColor(0, 0, 0, 0);
                    continue;
                }
                if (color.Alpha == 255) continue;

                int alpha = color.Alpha;
                pixels[i] = new SKColor(
                    (byte)Math.Min(255, (color.Red * 255 + alpha / 2) / alpha),
                    (byte)Math.Min(255, (color.Green * 255 + alpha / 2) / alpha),
                    (byte)Math.Min(255, (color.Blue * 255 + alpha / 2) / alpha),
                    color.Alpha);
            }
            bitmap.Pixels = pixels;
        }

        private static Dictionary<string, SKBitmap> NormalizeBitmaps(
            Dictionary<string, SKBitmap> source, bool premultipliedAlpha)
        {
            var result = new Dictionary<string, SKBitmap>(StringComparer.Ordinal);
            var converted = new Dictionary<SKBitmap, SKBitmap>();

            try
            {
                foreach (var pair in source)
                {
                    var bitmap = pair.Value;
                    if (!NeedsUnpremultiply(bitmap, premultipliedAlpha))
                    {
                        result[pair.Key] = bitmap;
                        continue;
                    }

                    if (!converted.TryGetValue(bitmap, out var normalized))
                    {
                        normalized = ConvertToStraightAlpha(bitmap, premultipliedAlpha);
                        converted[bitmap] = normalized;
                    }
                    result[pair.Key] = normalized;
                }
            }
            catch
            {
                foreach (var normalized in converted.Values) normalized.Dispose();
                throw;
            }

            foreach (var original in converted.Keys) original.Dispose();
            return result;
        }

        private static string ResolvePagePath(
            string pageName,
            string textureRoot,
            string atlasDirectory,
            IReadOnlyDictionary<string, string> pageTexturePaths)
        {
            if (string.IsNullOrEmpty(pageName)) throw new ArgumentException("图集页名称不能为空", nameof(pageName));

            string path;
            if (pageTexturePaths != null && pageTexturePaths.TryGetValue(pageName, out var explicitPath))
            {
                path = Path.IsPathRooted(explicitPath) ? explicitPath : Path.Combine(textureRoot, explicitPath);
            }
            else
            {
                path = Path.Combine(textureRoot, pageName);
                if (!File.Exists(path))
                {
                    var fallback = Path.Combine(atlasDirectory, pageName);
                    if (File.Exists(fallback)) path = fallback;
                }
            }

            if (!File.Exists(path))
            {
                throw new SpineLoadException(
                    SpineLoadError.MissingPage,
                    "找不到图集页贴图: " + pageName + " (" + path + ")",
                    null,
                    new FileNotFoundException("找不到图集页贴图: " + pageName, path));
            }
            return path;
        }

        private bool ContainsBitmap(SKBitmap bitmap)
        {
            foreach (var owned in _ownedBitmaps)
                if (ReferenceEquals(owned, bitmap)) return true;
            return false;
        }

        private static void DisposeBitmaps(Dictionary<string, SKBitmap> bitmaps)
        {
            var disposed = new List<SKBitmap>();
            foreach (var bitmap in bitmaps.Values)
            {
                if (bitmap == null) continue;
                bool seen = false;
                foreach (var already in disposed)
                    if (ReferenceEquals(already, bitmap)) { seen = true; break; }
                if (seen) continue;
                bitmap.Dispose();
                disposed.Add(bitmap);
            }
        }

        private void DisposeResourcesCore()
        {
            if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0) return;

            lock (_sync)
            {
                foreach (var page in _texturePages) page.Dispose();
                _texturePages.Clear();

                foreach (var bitmap in _ownedBitmaps) bitmap.Dispose();
                _ownedBitmaps.Clear();
            }
        }

        protected virtual void DisposeResources()
        {
            DisposeResourcesCore();
        }

        protected void EnsureAlive()
        {
            if (IsDisposed) throw new ObjectDisposedException(nameof(SpineAsset));
        }

        public virtual void Dispose()
        {
            if (Interlocked.Exchange(ref _ownerDisposed, 1) != 0) return;
            // 调用方若已手工 Release 掉自己的引用，避免再次减成负数。
            if (Volatile.Read(ref _refCount) > 0) Release();
        }

        private sealed class AtlasPageStubLoader : TextureLoader
        {
            public readonly List<AtlasPage> Pages = new List<AtlasPage>();

            public void Load(AtlasPage page, string path)
            {
                Pages.Add(page);
            }

            public void Unload(object texture) { }
        }
    }
}
