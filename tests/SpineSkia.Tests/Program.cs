using System;
using System.IO;
using System.Linq;
using System.Reflection;
using SkiaSharp;
using Spine;
using SpineSkia;

namespace SpineSkia.Tests
{
    internal static class Program
    {
        private static int _failures;

        private static string Asset(string relative)
        {
            return Path.Combine(AppContext.BaseDirectory, "assets", relative);
        }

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

        private static void Test(string name, Action action)
        {
            try
            {
                action();
                Console.WriteLine("PASS " + name);
            }
            catch (Exception exception)
            {
                _failures++;
                Console.WriteLine("FAIL " + name + ": " + exception);
            }
        }

        private static SKBitmap Render(SpineAsset asset, Action<SpineInstance> configure = null,
            int width = 400, int height = 520)
        {
            using var instance = asset.CreateInstance();
            if (asset.AnimationNames.Contains("idle")) instance.SetAnimation(0, "idle", true, 0f);
            configure?.Invoke(instance);
            instance.Update(0f);

            var bounds = asset.SetupBounds;
            float scale = Math.Min(width / bounds.Width, height / bounds.Height) * 0.92f;
            float centerX = (bounds.Left + bounds.Right) / 2f;
            var matrix = new SKMatrix
            {
                ScaleX = scale,
                ScaleY = -scale,
                TransX = width / 2f - centerX * scale,
                TransY = height - height * 0.04f + bounds.Top * scale,
                Persp2 = 1,
            };

            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            surface.Canvas.Clear(new SKColor(30, 30, 38));
            instance.Draw(surface.Canvas, matrix);
            using var image = surface.Snapshot();
            return SKBitmap.FromImage(image);
        }

        private static bool Same(SKBitmap a, SKBitmap b)
        {
            if (a.Width != b.Width || a.Height != b.Height) return false;
            for (int y = 0; y < a.Height; y++)
                for (int x = 0; x < a.Width; x++)
                    if (a.GetPixel(x, y) != b.GetPixel(x, y)) return false;
            return true;
        }

        private static int NonBackground(SKBitmap bitmap)
        {
            var background = bitmap.GetPixel(0, 0);
            int count = 0;
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                {
                    var color = bitmap.GetPixel(x, y);
                    if (color.Red != background.Red || color.Green != background.Green || color.Blue != background.Blue)
                        count++;
                }
            return count;
        }

        private static void Main()
        {
            Test("sample asset: pages, animations, instances and shared shader", () =>
            {
                using var asset = SpineAsset.FromFiles(Asset("sample/sample.json"));
                Check(asset.PageCount == 1, "sample has one atlas page");
                Check(asset.AnimationNames.Contains("idle"), "sample has idle animation");
                Check(asset.SetupBounds.Width > 0 && asset.SetupBounds.Height > 0, "setup bounds are valid");
                Check(asset.AnimationCount > 0 && asset.GetAnimationName(0) != null, "animation accessor works");

                using var first = asset.CreateInstance();
                using var second = asset.CreateInstance();
                first.SetAnimation(0, "idle", true, 0.2f);
                second.SetAnimation(0, "idle", true, 0f);
                for (int i = 0; i < 10; i++)
                {
                    first.Update(0.01f);
                    second.Update(0.03f);
                }

                var head1 = first.Skeleton.FindBone("head");
                var head2 = second.Skeleton.FindBone("head");
                Check(head1.WorldY != head2.WorldY, "instances have independent poses");
                Check(Math.Abs(first.AnimationState.GetCurrent(0).MixDuration - 0.2f) < 0.0001f, "mix duration is applied");

                first.Skeleton.FindSlot("head").R = 0.25f;
                Check(second.Skeleton.FindSlot("head").R != 0.25f, "slot color is per instance");

                using var multiTrack = asset.CreateInstance();
                multiTrack.SetMix("idle", "idle", 0.1f);
                multiTrack.SetAnimation(0, "idle", true, 0f);
                multiTrack.SetAnimation(1, "idle", true, 0f);
                Check(multiTrack.AnimationState.GetCurrent(1) != null, "multi-track animation is available");
                Check(multiTrack.GetCurrentAnimationName(1) == "idle", "track animation name is available");
            });

            Test("shared shader reference is reused across draws", () =>
            {
                using var asset = SpineAsset.FromFiles(Asset("sample/sample.json"));
                var field = typeof(SpineAsset).GetField("_texturePages", BindingFlags.Instance | BindingFlags.NonPublic);
                var pages = (System.Collections.IList)field.GetValue(asset);
                var page = pages[0];
                var shaderProperty = page.GetType().GetProperty("Shader");
                var shader = shaderProperty.GetValue(page);
                using (Render(asset)) { }
                Check(ReferenceEquals(shader, shaderProperty.GetValue(page)), "shader is not rebuilt per frame");
            });

            Test("color stack: skeleton, slot and attachment colors all affect output", () =>
            {
                using var asset = SpineAsset.FromFiles(Asset("sample/sample.json"));
                using var baseline = Render(asset);
                using var skeletonTint = Render(asset, instance => instance.Skeleton.R = 0f);
                using var slotTint = Render(asset, instance => instance.Skeleton.FindSlot("head").R = 0f);
                using var attachmentTint = Render(asset, instance =>
                {
                    var attachment = (RegionAttachment)instance.Skeleton.FindSlot("head").Attachment;
                    attachment.R = 0f;
                });
                Check(!Same(baseline, skeletonTint), "skeleton alpha/color is applied");
                Check(!Same(baseline, slotTint), "slot color is applied");
                Check(!Same(baseline, attachmentTint), "attachment color is applied");
            });

            Test("clipping attachment clips rendered pixels", () =>
            {
                using var baselineAsset = SpineAsset.FromFiles(Asset("sample/sample.json"));
                using var clipAsset = SpineAsset.FromFiles(Asset("clip/sample.json"));
                using var baseline = Render(baselineAsset);
                using var clipped = Render(clipAsset);
                int baselinePixels = NonBackground(baseline);
                int clippedPixels = NonBackground(clipped);
                Check(baselinePixels > 0 && clippedPixels > 0, "both images render");
                Check(clippedPixels != baselinePixels && clippedPixels < baselinePixels,
                    "clipping reduces rendered pixels");
            });

            Test("multi-page atlas uses both pages", () =>
            {
                using var asset = SpineAsset.FromFiles(Asset("multipage/sample.json"));
                Check(asset.PageCount == 2, "two atlas pages are loaded");
                using var bitmap = Render(asset);
                int red = 0;
                for (int y = 0; y < bitmap.Height; y++)
                    for (int x = 0; x < bitmap.Width; x++)
                    {
                        var c = bitmap.GetPixel(x, y);
                        if (c.Red > 170 && c.Green < 80 && c.Blue < 80) red++;
                    }
                Check(red > 0, "page2 texture is sampled");
            });

            Test("atlas rotation matches non-rotated source", () =>
            {
                using var originalAsset = SpineAsset.FromFiles(Asset("rotate/orig/model.json"));
                using var rotatedAsset = SpineAsset.FromFiles(Asset("rotate/ccw/model.json"));
                using var original = Render(originalAsset);
                using var rotated = Render(rotatedAsset);
                Check(Same(original, rotated), "rotated atlas produces the same pixels");
            });

            Test("atlas nearest/linear filter changes sampling", () =>
            {
                using var nearestAsset = SpineAsset.FromFiles(Asset("filter/nearest/model.json"));
                using var linearAsset = SpineAsset.FromFiles(Asset("filter/linear/model.json"));
                using var nearest = Render(nearestAsset);
                using var linear = Render(linearAsset);
                Check(!Same(nearest, linear), "filter setting affects rendered pixels");
            });

            Test("PMA texture is un-premultiplied at load time", () =>
            {
                string path = Asset("pma/sample.json");
                using (var normal = SpineAsset.FromFiles(path))
                {
                    var pixel = normal.GetPageBitmap("sample.png").GetPixel(10, 10);
                    Check(pixel.Red == 128 && pixel.Green == 0 && pixel.Blue == 0 && pixel.Alpha == 128,
                        "straight input stays unchanged");
                }

                using (var pma = SpineAsset.FromFiles(path, null, null, null, true))
                {
                    var pixel = pma.GetPageBitmap("sample.png").GetPixel(10, 10);
                    Check(pixel.Red == 255 && pixel.Green == 0 && pixel.Blue == 0 && pixel.Alpha == 128,
                        "PMA input becomes straight red");
                }
            });

            Test("skin switching changes rendered output", () =>
            {
                using var asset = SpineAsset.FromFiles(Asset("skin/sample.json"));
                var assetBounds = asset.SetupBounds;
                using var before = Render(asset);
                using var after = Render(asset, instance => instance.SetSkin("alt"));
                Check(!Same(before, after), "alt skin changes output");
                Check(asset.SetupBounds == assetBounds, "shared asset bounds are not mutated by SetSkin");

                using var instance = asset.CreateInstance();
                instance.SetAnimation(0, "idle", true, 0f);
                instance.Update(0.2f);
                instance.SetSkin("alt");
                Check(instance.GetCurrentAnimationName(0) == "idle", "current animation is preserved/replayed");
                Check(instance.SetupBounds.Width > 0 && instance.SetupBounds.Height > 0, "instance bounds are recomputed");
                Check(instance.SetupBounds != assetBounds, "alt-skin weapon expands instance setup bounds");
            });

            Test("animation events are queued and drained", () =>
            {
                using var asset = SpineAsset.FromFiles(Asset("events/sample.json"));
                using var instance = asset.CreateInstance();
                instance.SetAnimation(0, "idle", true, 0f);
                for (int i = 0; i < 10; i++) instance.Update(0.1f);
                var events = instance.DrainEvents();
                Check(events.Length == 1 && events[0].Data.Name == "step", "one step event fired");
                Check(instance.DrainEvents().Length == 0, "events are drained");
            });

            Test("version 3.8.75 returns a clear diagnostic", () =>
            {
                var result = SpineAsset.TryFromFiles(Asset("version/sample.json"));
                Check(!result.Success, "load fails");
                Check(result.Error == SpineLoadError.UnsupportedVersion, "error is UnsupportedVersion");
                Check(result.SpineVersion == "3.8.75", "detected version is reported");
                Check(result.Message != null && result.Message.Contains("3.8.75"), "message names the version");
                Check(result.ExceptionType == typeof(SpineLoadException).FullName, "exception type is reported");
            });

            Test("missing file returns FileNotFound diagnostic", () =>
            {
                var result = SpineAsset.TryFromFiles(Asset("does-not-exist/model.skel"));
                Check(!result.Success && result.Error == SpineLoadError.FileNotFound, "missing file is diagnosed");
            });

            Test("missing atlas page returns MissingPage diagnostic", () =>
            {
                var result = SpineAsset.TryFromFiles(Asset("missing_page/sample.json"));
                Check(!result.Success && result.Error == SpineLoadError.MissingPage, "missing page is diagnosed");
                Check(result.Message != null && result.Message.Contains("missing.png"), "page name is in the message");
            });

            Test("malformed atlas returns InvalidAtlas diagnostic", () =>
            {
                var result = SpineAsset.TryFromFiles(Asset("bad_atlas/sample.json"));
                Check(!result.Success && result.Error == SpineLoadError.InvalidAtlas, "bad atlas is diagnosed");
                Check(result.Message != null && result.Message.Contains("图集"), "message says atlas");
            });

            Test("SkeletonBounds hit test works in model space", () =>
            {
                using var asset = SpineAsset.FromFiles(Asset("hit/sample.json"));
                using var instance = asset.CreateInstance();
                instance.Update(0f);
                Check(instance.HitTest(0, 0), "world-space point inside bounding box hits");
                Check(!instance.HitTest(100, 100), "point outside bounding box misses");
                instance.UpdateBounds();
                Check(instance.Bounds.ContainsPoint(0, 0) != null, "SkeletonBounds.ContainsPoint is available");

                var modelToCanvas = new SKMatrix
                {
                    ScaleX = 1f, ScaleY = -1f, TransX = 200f, TransY = 300f, Persp2 = 1,
                };
                if (modelToCanvas.TryInvert(out var canvasToModel))
                {
                    var world = canvasToModel.MapPoint(new SKPoint(200f, 300f));
                    Check(instance.HitTest(world.X, world.Y), "scene inverse transform can hit");
                }
                else
                {
                    Check(false, "inverse matrix should exist");
                }
            });

            Test("two instances draw on one canvas without clearing each other", () =>
            {
                using var asset = SpineAsset.FromFiles(Asset("sample/sample.json"));
                using var first = asset.CreateInstance();
                using var second = asset.CreateInstance();
                first.SetAnimation(0, "idle", true, 0f);
                second.SetAnimation(0, "idle", true, 0f);
                first.Update(0f);
                second.Update(0f);

                var firstMatrix = new SKMatrix
                {
                    ScaleX = 0.5f, ScaleY = -0.5f, TransX = 100f, TransY = 350f, Persp2 = 1,
                };
                var secondMatrix = new SKMatrix
                {
                    ScaleX = 0.5f, ScaleY = -0.5f, TransX = 250f, TransY = 450f, Persp2 = 1,
                };
                using var surface = SKSurface.Create(new SKImageInfo(400, 520, SKColorType.Rgba8888, SKAlphaType.Premul));
                surface.Canvas.Clear(new SKColor(30, 30, 38));
                first.Draw(surface.Canvas, firstMatrix, false);
                second.Draw(surface.Canvas, secondMatrix, false);
                using var image = surface.Snapshot();
                using var bitmap = SKBitmap.FromImage(image);
                var background = bitmap.GetPixel(0, 0);
                int left = 0, right = 0;
                for (int y = 0; y < bitmap.Height; y++)
                    for (int x = 0; x < bitmap.Width; x++)
                    {
                        var c = bitmap.GetPixel(x, y);
                        if (c.Red == background.Red && c.Green == background.Green && c.Blue == background.Blue) continue;
                        if (x < 200) left++; else right++;
                    }
                Check(left > 0 && right > 0, "both instances are visible on the shared canvas");
            });

            Test("legacy Draw(width,height) remains as a non-clearing compatibility wrapper", () =>
            {
                using var model = SpineModel.FromFiles(Asset("sample/sample.json"));
                using var renderer = SkeletonRenderer.Create(model);
                using var surface = SKSurface.Create(new SKImageInfo(400, 520, SKColorType.Rgba8888, SKAlphaType.Premul));
                surface.Canvas.Clear(SKColors.Red);
                renderer.Draw(surface.Canvas, 400, 520);
                using var image = surface.Snapshot();
                using var bitmap = SKBitmap.FromImage(image);
                Check(bitmap.GetPixel(0, 0) == new SKColor(255, 0, 0, 255), "legacy wrapper does not clear");
                renderer.RecomputeBounds();
                Check(renderer.SetupBounds.Width > 0, "RecomputeBounds alias works");
            });

            Test("FromStreams recognizes JSON skeleton streams", () =>
            {
                using var skeleton = File.OpenRead(Asset("sample/sample.json"));
                using var atlas = File.OpenRead(Asset("sample/sample.atlas"));
                using var texture = File.OpenRead(Asset("sample/sample.png"));
                using var model = SpineModel.FromStreams(skeleton, atlas, texture, "json-stream");
                Check(model.JsonText != null && model.SkeletonBytes == null, "JSON stream is detected");
                using var asset = SpineAsset.FromModel(model);
                Check(asset.PageCount == 1 && asset.AnimationNames.Contains("idle"), "stream asset loads");

                using var skeleton2 = File.OpenRead(Asset("sample/sample.json"));
                using var atlas2 = File.OpenRead(Asset("sample/sample.atlas"));
                using var texture2 = File.OpenRead(Asset("sample/sample.png"));
                using var asset2 = SpineAsset.FromStreams(skeleton2, atlas2, texture2, "json-stream-asset");
                Check(asset2.AnimationNames.Contains("idle"), "SpineAsset.FromStreams loads JSON");
            });

            Test("MaxDeltaTime=0 disables the realtime clamp for offline rendering", () =>
            {
                using var asset = SpineAsset.FromFiles(Asset("sample/sample.json"));
                using var instance = asset.CreateInstance();
                instance.MaxDeltaTime = 0f;
                instance.SetAnimation(0, "idle", true, 0f);
                instance.Update(1f);
                Check(instance.AnimationState.GetCurrent(0).TrackTime > 0.9f, "one second is not clamped to 0.25");
            });

            Test("asset reference counting and cache lifetime", () =>
            {
                using var cache = new SpineAssetCache();
                var asset = cache.GetOrAdd("sample", () => SpineAsset.FromFiles(Asset("sample/sample.json")));
                using (var instance = asset.CreateInstance())
                {
                    cache.Remove("sample");
                    Check(!asset.IsDisposed, "asset stays alive while instance exists");
                }
                Check(asset.IsDisposed, "asset is disposed after last reference");
            });

            Test("frozen loader contract creates shared asset and instance", () =>
            {
                Check(SpineApiContract.Version == 1, "contract version is frozen");
                var loader = new SpineAssetLoader();
                var result = loader.TryLoadAsset(new SpineAssetManifestEntry
                {
                    SkeletonPath = Asset("sample/sample.json"),
                });
                Check(result.Success && result.Asset != null, "LoadAsset/TryLoadAsset contract works");
                using (var asset = result.Asset)
                using (var instance = SpineInstance.CreateInstance(asset))
                {
                    Check(instance.Asset == asset, "CreateInstance accepts shared asset");
                }
            });

            Console.WriteLine(_failures == 0 ? "ALL TESTS PASSED" : $"{_failures} TEST(S) FAILED");
            Environment.ExitCode = _failures == 0 ? 0 : 1;
        }
    }
}
