using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SpineSkia;
using SpineSkia.WinForms;

namespace SpineSkia.WinForms.Tests
{
    internal static class Program
    {
        private static int _failures;

        private static void Check(bool condition, string name)
        {
            if (condition)
            {
                Console.WriteLine("PASS " + name);
                return;
            }

            _failures++;
            Console.WriteLine("FAIL " + name);
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                string model = Path.Combine(AppContext.BaseDirectory, "assets", "sample", "sample.json");
                using var view = new SpineView { Width = 400, Height = 520 };
                view.Load(model);

                view.Paused = true;
                var clockField = typeof(SpineView).GetField("_clock", BindingFlags.Instance | BindingFlags.NonPublic);
                var lastTicksField = typeof(SpineView).GetField("_lastTicks", BindingFlags.Instance | BindingFlags.NonPublic);
                var clock = (System.Diagnostics.Stopwatch)clockField.GetValue(view);
                Check(!clock.IsRunning, "pause stops the stopwatch");
                Check((long)lastTicksField.GetValue(view) == 0, "pause resets _lastTicks");
                view.Paused = false;
                Check(clock.IsRunning, "resume restarts the stopwatch");

                // 透明背景：直接设置私有字段避免 WinForms 对 BackColor alpha 的限制，再调用 OnPaintSurface。
                var backgroundColorField = typeof(SpineView).GetField("_backgroundColor", BindingFlags.Instance | BindingFlags.NonPublic);
                backgroundColorField.SetValue(view, Color.FromArgb(0, 0, 0, 0));
                view.Paused = true;

                var info = new SKImageInfo(400, 520, SKColorType.Rgba8888, SKAlphaType.Premul);
                using (var surface = SKSurface.Create(info))
                {
                    surface.Canvas.Clear(SKColors.Transparent);
                    var args = new SKPaintSurfaceEventArgs(surface, info);
                    var method = typeof(SpineView).GetMethod("OnPaintSurface",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    method.Invoke(view, new object[] { args });

                    using var image = surface.Snapshot();
                    using var bitmap = SKBitmap.FromImage(image);
                    var corner = bitmap.GetPixel(0, 0);
                    Check(corner.Alpha == 0, "transparent background stays transparent");

                    int semiTransparent = 0;
                    for (int y = 0; y < bitmap.Height; y++)
                        for (int x = 0; x < bitmap.Width; x++)
                        {
                            int alpha = bitmap.GetPixel(x, y).Alpha;
                            if (alpha > 0 && alpha < 255) semiTransparent++;
                        }
                    Check(semiTransparent > 0, "antialiased premultiplied pixels are present");
                }

                view.Unload();
                Check(view.Renderer == null, "Unload clears the renderer");
                var missing = view.TryLoad(Path.Combine(AppContext.BaseDirectory, "assets", "does-not-exist.skel"));
                Check(!missing.Success && missing.Error == SpineLoadError.FileNotFound, "TryLoad returns diagnostics");
            }
            catch (Exception exception)
            {
                _failures++;
                Console.WriteLine("FAIL unexpected exception: " + exception);
            }

            Console.WriteLine(_failures == 0 ? "ALL HOST TESTS PASSED" : $"{_failures} HOST TEST(S) FAILED");
            return _failures == 0 ? 0 : 1;
        }
    }
}
