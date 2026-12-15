using SkiaSharp;

namespace SpineSkia
{
    /// <summary>单次绘制选项。默认不碰画布已有内容。</summary>
    public sealed class SpineDrawOptions
    {
        /// <summary>绘制前是否清空画布。默认 false，由宿主决定；清屏颜色由 ClearColor 提供。</summary>
        public bool Clear { get; set; }

        /// <summary>Clear=true 时使用的颜色。默认透明。</summary>
        public SKColor ClearColor { get; set; } = new SKColor(0, 0, 0, 0);
    }
}
