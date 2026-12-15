using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace SpineSkia.WinForms
{
    /// <summary>
    /// WinForms 薄宿主。它只负责时间推进、让 SKControl 提供 SKCanvas，并把画布交给
    /// <see cref="SkeletonRenderer"/> 绘制；不再自建 SKSurface、不 Snapshot、不转 GDI。
    /// </summary>
    public class SpineView : SKControl
    {
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _clock = new Stopwatch();

        private SkeletonRenderer _renderer;
        private SpineModel _ownedModel;
        private long _lastTicks;
        private bool _paused;
        private Color _backgroundColor = Color.FromArgb(30, 30, 38);
        private Color _borderColor = Color.Empty;
        private int _borderWidth;

        public SpineView()
        {
            BackColor = _backgroundColor;
            _timer = new System.Windows.Forms.Timer { Interval = 33 };
            _timer.Tick += OnTick;
        }

        /// <summary>宿主清屏色；core 不持有背景色。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Color BackgroundColor
        {
            get => _backgroundColor;
            set
            {
                _backgroundColor = value;
                BackColor = value;
                Invalidate();
            }
        }

        /// <summary>取景参数（缩放、对齐、底部留白、取景边框内缩）。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public SpineFitOptions FitOptions { get; } = new SpineFitOptions();

        /// <summary>控件可视边框颜色；BorderWidth &gt; 0 时在 SKCanvas 上绘制。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Color BorderColor
        {
            get => _borderColor;
            set
            {
                _borderColor = value;
                Invalidate();
            }
        }

        /// <summary>控件可视边框宽度（逻辑像素）。默认 0。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int BorderWidth
        {
            get => _borderWidth;
            set
            {
                _borderWidth = Math.Max(0, value);
                Invalidate();
            }
        }

        /// <summary>内部渲染器，可用来切动画、改绘制模式。</summary>
        public SkeletonRenderer Renderer => _renderer;

        /// <summary>暂停/继续刷新。暂停时会停表并清空 _lastTicks，恢复时不会把暂停时间当作 delta。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Paused
        {
            get => _paused;
            set
            {
                if (_paused == value) return;
                _paused = value;
                if (value)
                {
                    _timer.Stop();
                    _clock.Stop();
                    _lastTicks = 0;
                }
                else if (_renderer != null)
                {
                    _lastTicks = 0;
                    _clock.Start();
                    _timer.Start();
                }
            }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public float AnimationSpeed
        {
            get => _renderer?.Speed ?? 1f;
            set { if (_renderer != null) _renderer.Speed = value; }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public DrawMode Mode
        {
            get => _renderer?.Mode ?? DrawMode.Triangles;
            set { if (_renderer != null) _renderer.Mode = value; }
        }

        /// <summary>加载模型并开始播放。<paramref name="animation"/> 为空时自动找 idle/待机。</summary>
        public void Load(SpineModel model, string animation = null)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            AttachRenderer(SkeletonRenderer.Create(model, animation), null);
        }

        /// <summary>加载共享资产；视图只持有引用，不接管资产所有权。</summary>
        public void Load(SpineAsset asset, string animation = null)
        {
            if (asset == null) throw new ArgumentNullException(nameof(asset));
            AttachRenderer(SkeletonRenderer.Create(asset, animation), null);
        }

        /// <summary>从磁盘加载（.skel/.atlas/.png 同目录同名），控件负责释放模型。</summary>
        public void Load(string skeletonPath, string atlasPath = null, string texturePath = null, string animation = null)
        {
            var model = SpineModel.FromFiles(skeletonPath, atlasPath, texturePath);
            try
            {
                AttachRenderer(SkeletonRenderer.Create(model, animation), model);
            }
            catch
            {
                model.Dispose();
                throw;
            }
        }

        /// <summary>加载失败时返回诊断结果而不是抛异常。</summary>
        public SpineLoadResult TryLoad(string skeletonPath, string atlasPath = null, string texturePath = null, string animation = null)
        {
            try
            {
                Load(skeletonPath, atlasPath, texturePath, animation);
                return SpineLoadResult.Ok(_renderer.Asset);
            }
            catch (Exception exception)
            {
                return SpineLoadResult.FromException(exception);
            }
        }

        /// <summary>卸载模型并停止刷新。</summary>
        public void Unload()
        {
            Stop();
            DisposeRenderer();
            _lastTicks = 0;
            Invalidate();
        }

        /// <summary>立刻推进 0 秒并请求一次同步重绘（截图/自动化测试用）。</summary>
        public void RenderNow()
        {
            if (_renderer == null) return;
            _renderer.Update(0);
            Invalidate();
            Refresh();
        }

        private void AttachRenderer(SkeletonRenderer renderer, SpineModel ownedModel)
        {
            Stop();
            DisposeRenderer();

            _renderer = renderer;
            _ownedModel = ownedModel;
            _lastTicks = 0;
            _clock.Restart();
            if (_paused) _clock.Stop();
            else _timer.Start();
            Invalidate();
        }

        private void Stop()
        {
            _timer.Stop();
            _clock.Stop();
            _lastTicks = 0;
        }

        private void DisposeRenderer()
        {
            _renderer?.Dispose();
            _renderer = null;
            _ownedModel?.Dispose();
            _ownedModel = null;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_renderer == null) return;

            long now = _clock.ElapsedTicks;
            if (_lastTicks == 0) _lastTicks = now;
            float dt = (float)((now - _lastTicks) / (double)Stopwatch.Frequency);
            _lastTicks = now;

            _renderer.Update(dt);
            Invalidate();
        }

        protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
        {
            base.OnPaintSurface(e);

            var canvas = e.Surface.Canvas;
            canvas.Clear(ToSkColor(BackgroundColor));

            if (_renderer != null)
            {
                var matrix = _renderer.CreateFitMatrix(e.Info.Width, e.Info.Height, FitOptions);
                _renderer.Draw(canvas, matrix);
            }

            if (_borderWidth > 0 && _borderColor.A > 0 && e.Info.Width > 0 && e.Info.Height > 0)
            {
                using (var paint = new SKPaint
                {
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = _borderWidth,
                    Color = ToSkColor(_borderColor),
                    IsAntialias = false,
                })
                {
                    float half = _borderWidth / 2f;
                    canvas.DrawRect(new SKRect(half, half, e.Info.Width - half, e.Info.Height - half), paint);
                }
            }
        }

        private static SKColor ToSkColor(Color c) => new SKColor(c.R, c.G, c.B, c.A);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Tick -= OnTick;
                _timer.Dispose();
                DisposeRenderer();
                _clock.Stop();
            }

            base.Dispose(disposing);
        }
    }
}
