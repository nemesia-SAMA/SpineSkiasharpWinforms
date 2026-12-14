using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using SkiaSharp;

namespace SpineSkia.WinForms
{
    /// <summary>
    /// 一个 WinForms 控件：用 SkiaSharp 把 Spine 骨骼动画渲染成位图显示出来。
    /// 控件本身只负责“什么时候画、画多大”，真正的绘制在 <see cref="SkeletonRenderer"/> 里。
    /// </summary>
    public sealed class SpineView : Control
    {
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _clock = new Stopwatch();

        private SkeletonRenderer _renderer;
        private SpineModel _ownedModel;
        private Bitmap _bitmap;
        private long _lastTicks;
        private Color _backgroundColor = Color.FromArgb(30, 30, 38);

        public SpineView()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.Opaque |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw, true);

            BackColor = _backgroundColor;

            _timer = new System.Windows.Forms.Timer { Interval = 33 };
            _timer.Tick += OnTick;
        }

        /// <summary>渲染用背景色（同时用作控件背景）。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Color BackgroundColor
        {
            get => _backgroundColor;
            set
            {
                _backgroundColor = value;
                BackColor = value;
                if (_renderer != null) _renderer.Background = ToSkColor(value);
                Invalidate();
            }
        }

        /// <summary>内部渲染器，可用来切动画、改绘制模式。</summary>
        public SkeletonRenderer Renderer => _renderer;

        /// <summary>暂停/继续刷新。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Paused
        {
            get => !_timer.Enabled;
            set
            {
                if (value) _timer.Stop();
                else if (_renderer != null) _timer.Start();
            }
        }

        /// <summary>动画播放速度倍率。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public float AnimationSpeed
        {
            get => _renderer?.Speed ?? 1f;
            set
            {
                if (_renderer != null) _renderer.Speed = value;
            }
        }

        /// <summary>绘制方式（三角形 / 仿射）。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public DrawMode Mode
        {
            get => _renderer?.Mode ?? DrawMode.Triangles;
            set
            {
                if (_renderer != null) _renderer.Mode = value;
            }
        }

        /// <summary>加载模型并开始播放。<paramref name="animation"/> 为空时自动找 idle/待机。</summary>
        public void Load(SpineModel model, string animation = null)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));

            Stop();
            DisposeRenderer();

            _ownedModel = null;
            _renderer = SkeletonRenderer.Create(model, animation);
            _renderer.Background = ToSkColor(BackgroundColor);
            _lastTicks = 0;
            _clock.Restart();
            _timer.Start();
            Invalidate();
        }

        /// <summary>从磁盘加载（.skel/.atlas/.png 同目录同名），控件负责释放模型。</summary>
        public void Load(string skeletonPath, string atlasPath = null, string texturePath = null, string animation = null)
        {
            var model = SpineModel.FromFiles(skeletonPath, atlasPath, texturePath);
            try
            {
                Load(model, animation);
                _ownedModel = model;
            }
            catch
            {
                model.Dispose();
                throw;
            }
        }

        /// <summary>卸载模型并停止刷新。</summary>
        public void Unload()
        {
            Stop();
            DisposeRenderer();
        }

        /// <summary>立刻推进 0 秒并重绘一帧（截图 / 自动化测试用）。</summary>
        public void RenderNow()
        {
            if (_renderer == null) return;
            _renderer.Update(0);
            Render();
        }

        private void Stop()
        {
            _timer.Stop();
            _clock.Stop();
        }

        private void DisposeRenderer()
        {
            _renderer?.Dispose();
            _renderer = null;
            _ownedModel?.Dispose();
            _ownedModel = null;
            _bitmap?.Dispose();
            _bitmap = null;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_renderer == null) return;

            long now = _clock.ElapsedTicks;
            if (_lastTicks == 0) _lastTicks = now;
            float dt = (float)((now - _lastTicks) / (double)Stopwatch.Frequency);
            _lastTicks = now;

            _renderer.Update(dt);
            Render();
        }

        private void Render()
        {
            int w = PixelWidth;
            int h = PixelHeight;

            using (var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul)))
            {
                _renderer.Draw(surface.Canvas, w, h);

                using (var image = surface.Snapshot())
                using (var skBitmap = SKBitmap.FromImage(image))
                {
                    var next = ToGdiBitmap(skBitmap);
                    var old = _bitmap;
                    _bitmap = next;
                    old?.Dispose();
                }
            }

            Invalidate();
        }

        private int PixelWidth => Math.Max(1, (int)Math.Round(Width * DeviceDpi / 96.0));
        private int PixelHeight => Math.Max(1, (int)Math.Round(Height * DeviceDpi / 96.0));

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            if (_bitmap != null) e.Graphics.DrawImage(_bitmap, 0, 0, Width, Height);
        }

        private static Bitmap ToGdiBitmap(SKBitmap skBitmap)
        {
            int w = skBitmap.Width, h = skBitmap.Height;
            var bitmap = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var data = bitmap.LockBits(
                new Rectangle(0, 0, w, h),
                System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);

            int srcStride = skBitmap.RowBytes;
            int rowBytes = w * 4;
            var row = new byte[rowBytes];
            IntPtr srcPtr = skBitmap.GetPixels();

            try
            {
                for (int y = 0; y < h; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(srcPtr, y * srcStride), row, 0, rowBytes);
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }

            return bitmap;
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
