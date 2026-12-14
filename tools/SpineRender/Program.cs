using System;
using System.Globalization;
using System.IO;
using SkiaSharp;
using SpineSkia;

namespace SpineSkia.Render
{
    /// <summary>
    /// 无窗口渲染器：把 Spine 模型渲成 PNG。
    /// 用来验证绘制结果，也方便生成 README 配图 / 序列帧。
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length == 0 || args[0] == "-h" || args[0] == "--help")
            {
                Console.WriteLine("用法: SpineRender <model.skel> [选项]");
                Console.WriteLine("  --out <dir>        输出目录（默认为当前目录）");
                Console.WriteLine("  --frames <n>       渲染帧数（默认 1）");
                Console.WriteLine("  --fps <n>          帧间隔（默认 30）");
                Console.WriteLine("  --anim <name>      指定动画（默认自动选 idle/待机）");
                Console.WriteLine("  --mode triangles|affine   绘制方式（默认 triangles）");
                Console.WriteLine("  --size <WxH>       画布尺寸（默认 400x520）");
                Console.WriteLine("  --bg <RRGGBB>      背景色（默认 1E1E26）");
                return 1;
            }

            string skeletonPath = args[0];
            string outDir = ".";
            int frames = 1;
            float fps = 30f;
            string animation = null;
            var mode = DrawMode.Triangles;
            int width = 400, height = 520;
            var background = new SKColor(30, 30, 38);

            for (int i = 1; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--out": outDir = args[++i]; break;
                    case "--frames": frames = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                    case "--fps": fps = float.Parse(args[++i], CultureInfo.InvariantCulture); break;
                    case "--anim": animation = args[++i]; break;
                    case "--mode": mode = args[++i] == "affine" ? DrawMode.Affine : DrawMode.Triangles; break;
                    case "--size":
                        var parts = args[++i].Split('x');
                        width = int.Parse(parts[0], CultureInfo.InvariantCulture);
                        height = int.Parse(parts[1], CultureInfo.InvariantCulture);
                        break;
                    case "--bg":
                        var hex = args[++i];
                        background = new SKColor(
                            byte.Parse(hex.Substring(0, 2), NumberStyles.HexNumber),
                            byte.Parse(hex.Substring(2, 2), NumberStyles.HexNumber),
                            byte.Parse(hex.Substring(4, 2), NumberStyles.HexNumber));
                        break;
                    default:
                        Console.Error.WriteLine("未知参数: " + args[i]);
                        return 2;
                }
            }

            if (frames < 1) frames = 1;
            Directory.CreateDirectory(outDir);

            using (var model = SpineModel.FromFiles(skeletonPath))
            using (var renderer = SkeletonRenderer.Create(model, animation))
            {
                renderer.Mode = mode;
                renderer.Background = background;

                Console.WriteLine($"model: {model.Name}  texture: {model.Texture.Width}x{model.Texture.Height}");
                Console.WriteLine($"animations: {string.Join(", ", renderer.AnimationNames)}");
                Console.WriteLine($"playing: {renderer.AnimationName ?? "(setup pose)"}  mode: {mode}");

                string baseName = Path.GetFileNameWithoutExtension(skeletonPath);
                for (int f = 0; f < frames; f++)
                {
                    if (f > 0) renderer.Update(1f / fps);

                    using (var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)))
                    {
                        renderer.Draw(surface.Canvas, width, height);
                        using (var image = surface.Snapshot())
                        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
                        {
                            string path = Path.Combine(outDir, $"{baseName}_{f:000}.png");
                            using (var stream = File.OpenWrite(path)) data.SaveTo(stream);
                            Console.WriteLine("wrote " + path);
                        }
                    }
                }
            }

            return 0;
        }
    }
}
