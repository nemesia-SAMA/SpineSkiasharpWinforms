using System;
using SkiaSharp;

namespace SpineSkia
{
    /// <summary>
    /// 一张图集页的只读 GPU/CPU 采样资源。Bitmap/Image/Shader 由 SpineAsset 共享，
    /// 每个实例只引用，不重新创建。
    /// </summary>
    internal sealed class SpineTexturePage : IDisposable
    {
        public string Name { get; }
        public SKBitmap Bitmap { get; }
        public SKImage Image { get; }
        public SKShader Shader { get; }
        public SKFilterQuality FilterQuality { get; }
        public int PageWidth { get; }
        public int PageHeight { get; }
        public int Width => Bitmap.Width;
        public int Height => Bitmap.Height;

        public SpineTexturePage(string name, SKBitmap bitmap, int pageWidth, int pageHeight, SKFilterQuality filterQuality)
        {
            Name = name;
            Bitmap = bitmap ?? throw new ArgumentNullException(nameof(bitmap));
            PageWidth = pageWidth > 0 ? pageWidth : bitmap.Width;
            PageHeight = pageHeight > 0 ? pageHeight : bitmap.Height;
            FilterQuality = filterQuality;

            SKImage image = null;
            SKShader shader = null;
            try
            {
                image = SKImage.FromBitmap(bitmap) ?? throw new InvalidOperationException("无法从贴图创建 SKImage");
                shader = SKShader.CreateBitmap(bitmap, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp)
                    ?? throw new InvalidOperationException("无法从贴图创建 SKShader");
            }
            catch
            {
                shader?.Dispose();
                image?.Dispose();
                throw;
            }

            Image = image;
            Shader = shader;
        }

        public void Dispose()
        {
            Shader?.Dispose();
            Image?.Dispose();
        }
    }
}
