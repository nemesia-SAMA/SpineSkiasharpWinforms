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
                Console.WriteLine("  --fit-scale <n>     取景缩放系数（默认 0.92）");
                Console.WriteLine("  --margin <n>        底部留白比例（默认 0.04）");
                Console.WriteLine("  --border <px>       取景四周留白（默认 0）");
                Console.WriteLine("  --halign start|center|end   水平对齐（默认 center）");
                Console.WriteLine("  --valign start|center|end   垂直对齐（默认 end）");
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
            var fitOptions = new SpineFitOptions();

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
                    case "--fit-scale": fitOptions.FitScale = float.Parse(args[++i], CultureInfo.InvariantCulture); break;
                    case "--margin": fitOptions.BottomMargin = float.Parse(args[++i], CultureInfo.InvariantCulture); break;
                    case "--border": fitOptions.Border = float.Parse(args[++i], CultureInfo.InvariantCulture); break;
                    case "--halign": fitOptions.HorizontalAlignment = ParseAlignment(args[++i]); break;
                    case "--valign": fitOptions.VerticalAlignment = ParseAlignment(args[++i]); break;
                    default:
                        Console.Error.WriteLine("未知参数: " + args[i]);
                        return 2;
                }
            }

            if (frames < 1) frames = 1;
            Directory.CreateDirectory(outDir);

            using (var asset = SpineAsset.FromFiles(skeletonPath))
            using (var renderer = SkeletonRenderer.Create(asset, animation))
            {
                renderer.Mode = mode;
                // 离线按 --fps 精确推进；不做实时场景的 0.25s 防跳帧钳制。
                renderer.Instance.MaxDeltaTime = 0f;

                Console.WriteLine($"model: {asset.Name}  pages: {asset.PageCount}  bounds: {asset.SetupBounds.Width:0.##}x{asset.SetupBounds.Height:0.##}");
                Console.WriteLine($"animations: {string.Join(", ", renderer.AnimationNames)}");
                Console.WriteLine($"playing: {renderer.AnimationName ?? "(setup pose)"}  mode: {mode}");

                string baseName = Path.GetFileNameWithoutExtension(skeletonPath);
                for (int f = 0; f < frames; f++)
                {
                    if (f > 0) renderer.Update(1f / fps);

                    using (var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)))
                    {
                        surface.Canvas.Clear(background);
                        renderer.Draw(surface.Canvas, renderer.CreateFitMatrix(width, height, fitOptions));
                        using (var image = surface.Snapshot())
                        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
                        {
                            string path = Path.Combine(outDir, $"{baseName}_{f:000}.png");
                            using (var stream = File.Create(path)) data.SaveTo(stream);
                            Console.WriteLine("wrote " + path);
                        }
                    }
                }
            }

            return 0;
        }

        private static SpineFitAlignment ParseAlignment(string value)
        {
            if (string.Equals(value, "start", StringComparison.OrdinalIgnoreCase)) return SpineFitAlignment.Start;
            if (string.Equals(value, "center", StringComparison.OrdinalIgnoreCase)) return SpineFitAlignment.Center;
            if (string.Equals(value, "end", StringComparison.OrdinalIgnoreCase)) return SpineFitAlignment.End;
            throw new ArgumentException("无效对齐方式: " + value);
        }
    }
}
