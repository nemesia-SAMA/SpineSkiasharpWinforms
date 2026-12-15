using System;
using System.IO;
using System.Text;
using SkiaSharp;

namespace SpineSkia
{
    /// <summary>
    /// 一份 Spine 模型的三件套：贴图、图集描述、二进制骨架。
    /// 与游戏/UI 无关，可单独用于任意 SkiaSharp 宿主。
    /// </summary>
    public sealed class SpineModel : IDisposable
    {
        public string Name { get; }
        public SKBitmap Texture { get; }
        public string AtlasText { get; }
        public byte[] SkeletonBytes { get; }
        /// <summary>非空表示这是 JSON 格式的骨架（.json），否则用二进制 .skel。</summary>
        public string JsonText { get; }

        public SpineModel(string name, SKBitmap texture, string atlasText, byte[] skeletonBytes, string jsonText = null)
        {
            Name = string.IsNullOrEmpty(name) ? "spine" : name;
            Texture = texture ?? throw new ArgumentNullException(nameof(texture));
            AtlasText = atlasText ?? throw new ArgumentNullException(nameof(atlasText));
            if (skeletonBytes == null && jsonText == null)
                throw new ArgumentNullException(nameof(skeletonBytes), "必须提供 .skel 或 .json 之一");
            SkeletonBytes = skeletonBytes;
            JsonText = jsonText;
        }

        /// <summary>
        /// 从磁盘加载。atlas/贴图省略时按同名规则查找（贴图名优先取 .atlas 里的第一行）。
        /// </summary>
        public static SpineModel FromFiles(string skeletonPath, string atlasPath = null, string texturePath = null)
        {
            if (string.IsNullOrEmpty(skeletonPath)) throw new ArgumentNullException(nameof(skeletonPath));
            if (!File.Exists(skeletonPath)) throw new FileNotFoundException("找不到骨骼文件", skeletonPath);

            string dir = Path.GetDirectoryName(Path.GetFullPath(skeletonPath));
            string baseName = Path.GetFileNameWithoutExtension(skeletonPath);

            atlasPath = atlasPath ?? Path.Combine(dir, baseName + ".atlas");
            if (!File.Exists(atlasPath)) throw new FileNotFoundException("找不到图集文件", atlasPath);

            string atlasText = File.ReadAllText(atlasPath);
            texturePath = texturePath ?? ResolveTexture(dir, baseName, atlasText);
            if (!File.Exists(texturePath)) throw new FileNotFoundException("找不到贴图文件", texturePath);

            var bitmap = SKBitmap.Decode(texturePath);
            if (bitmap == null) throw new InvalidDataException("无法解码贴图: " + texturePath);

            bool isJson = skeletonPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            try
            {
                return isJson
                    ? new SpineModel(baseName, bitmap, atlasText, null, File.ReadAllText(skeletonPath))
                    : new SpineModel(baseName, bitmap, atlasText, File.ReadAllBytes(skeletonPath));
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        public static SpineModel FromStreams(Stream skeleton, Stream atlas, Stream texture, string name = null)
        {
            if (skeleton == null) throw new ArgumentNullException(nameof(skeleton));
            if (atlas == null) throw new ArgumentNullException(nameof(atlas));
            if (texture == null) throw new ArgumentNullException(nameof(texture));

            using (var ms = new MemoryStream())
            {
                skeleton.CopyTo(ms);
                var bitmap = SKBitmap.Decode(texture);
                if (bitmap == null) throw new InvalidDataException("无法解码贴图流");
                try
                {
                    string atlasText;
                    using (var reader = new StreamReader(atlas, Encoding.UTF8, true, 1024, true))
                        atlasText = reader.ReadToEnd();

                    byte[] bytes = ms.ToArray();
                    string jsonText = TryDecodeJson(bytes);
                    return new SpineModel(name, bitmap, atlasText,
                        jsonText == null ? bytes : null, jsonText);
                }
                catch
                {
                    bitmap.Dispose();
                    throw;
                }
            }
        }

        private static string TryDecodeJson(byte[] bytes)
        {
            int index = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) index = 3;
            while (index < bytes.Length && (bytes[index] == 0x20 || bytes[index] == 0x09 ||
                                            bytes[index] == 0x0A || bytes[index] == 0x0D))
                index++;
            if (index >= bytes.Length || bytes[index] != (byte)'{') return null;
            return Encoding.UTF8.GetString(bytes);
        }

        // 图集第一页的文件名写在 .atlas 的第一行（可能带空白行）。
        private static string ResolveTexture(string dir, string baseName, string atlasText)
        {
            foreach (var raw in atlasText.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.IndexOf(':') >= 0) break;
                if (line.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    var candidate = Path.Combine(dir, line);
                    if (File.Exists(candidate)) return candidate;
                }
                break;
            }
            return Path.Combine(dir, baseName + ".png");
        }

        public void Dispose()
        {
            Texture?.Dispose();
        }
    }
}
