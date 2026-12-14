using SkiaSharp;
using Spine;

namespace SpineSkia
{
    /// <summary>把一张 SkiaSharp 位图交给 Spine 图集，代替各平台自带的纹理加载器。</summary>
    internal sealed class SkiaTextureLoader : TextureLoader
    {
        private readonly SKBitmap _texture;

        public SkiaTextureLoader(SKBitmap texture)
        {
            _texture = texture;
        }

        public void Load(AtlasPage page, string path)
        {
            page.rendererObject = _texture;
        }

        public void Unload(object texture)
        {
        }
    }
}
