namespace SpineSkia
{
    /// <summary>取景时的对齐方式。</summary>
    public enum SpineFitAlignment
    {
        Start,
        Center,
        End,
    }

    /// <summary>
    /// 旧版 Draw(width,height) / SpineView 的取景参数。
    /// 默认值复现旧行为：0.92 缩放、水平居中、底部对齐、底部留 4%、无额外边框。
    /// 嵌入式绘制应优先使用自己的 model-to-canvas 矩阵。
    /// </summary>
    public sealed class SpineFitOptions
    {
        /// <summary>适配到可用区域后再乘的缩放系数。默认 0.92。</summary>
        public float FitScale { get; set; } = 0.92f;

        /// <summary>画布四边各预留的像素，用于边框/留白。默认 0。</summary>
        public float Border { get; set; }

        /// <summary>水平对齐。默认居中。</summary>
        public SpineFitAlignment HorizontalAlignment { get; set; } = SpineFitAlignment.Center;

        /// <summary>水平居中的便捷开关；false 时退到 Start。</summary>
        public bool CenterHorizontally
        {
            get => HorizontalAlignment == SpineFitAlignment.Center;
            set
            {
                if (value)
                    HorizontalAlignment = SpineFitAlignment.Center;
                else if (HorizontalAlignment == SpineFitAlignment.Center)
                    HorizontalAlignment = SpineFitAlignment.Start;
            }
        }

        /// <summary>垂直对齐。默认 End（底部）。</summary>
        public SpineFitAlignment VerticalAlignment { get; set; } = SpineFitAlignment.End;

        /// <summary>底部对齐时，可用高度中预留的底部留白比例。默认 0.04。</summary>
        public float BottomMargin { get; set; } = 0.04f;

        /// <summary>是否保持宽高比。默认 true。</summary>
        public bool PreserveAspectRatio { get; set; } = true;
    }
}
