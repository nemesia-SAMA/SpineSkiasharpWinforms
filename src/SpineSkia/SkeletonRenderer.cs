using System;
using System.Collections.Generic;
using SkiaSharp;
using Spine;

namespace SpineSkia
{
    /// <summary>贴图方式。Triangles 是标准的逐三角形绘制；Affine 是原项目的近似画法，仅用于回归对比，不要用于生产。</summary>
    public enum DrawMode
    {
        Triangles,
        Affine,
    }

    /// <summary>
    /// 旧版单模型封装。内部由共享 <see cref="SpineAsset"/> + 每实例 <see cref="SpineInstance"/> 实现；
    /// 新场景代码应直接使用这两个类型，避免每个模型各自持有一份资产。
    /// </summary>
    public class SkeletonRenderer : IDisposable
    {
        private readonly SpineAsset _asset;
        private SpineInstance _instance;
        private SKRect _setupBounds;
        private SKPoint _footAnchor;
        private bool _disposed;

        public Skeleton Skeleton => _instance?.Skeleton;
        public AnimationState AnimationState => _instance?.AnimationState;
        public SpineModel Model { get; }
        public SpineAsset Asset => _asset;
        public SpineInstance Instance => _instance;
        public IReadOnlyList<string> AnimationNames => _asset.AnimationNames;
        public string AnimationName { get; private set; }

        public DrawMode Mode
        {
            get => _instance?.Mode ?? DrawMode.Triangles;
            set { if (_instance != null) _instance.Mode = value; }
        }

        public float Speed
        {
            get => _instance?.Speed ?? 1f;
            set { if (_instance != null) _instance.Speed = value; }
        }

        /// <summary>兼容旧版 Draw(width,height) 的取景参数；新版 Draw(canvas, modelToCanvas) 不使用它。</summary>
        public SpineFitOptions FitOptions { get; } = new SpineFitOptions();

        /// <summary>setup pose 的包围盒，单位是 Spine 世界坐标（Y 向上）。</summary>
        public SKRect SetupBounds => _setupBounds;

        /// <summary>setup pose 的脚底锚点，单位是 Spine 世界坐标；默认是 setup bounds 的底边中点。</summary>
        public SKPoint FootAnchor
        {
            get => _footAnchor;
            set => _footAnchor = value;
        }

        protected SkeletonRenderer(SpineAsset asset, SpineModel model, string animation, bool loop)
        {
            _asset = asset ?? throw new ArgumentNullException(nameof(asset));
            Model = model;
            _asset.AddRef();

            try
            {
                _instance = _asset.CreateInstance();
                _setupBounds = _asset.SetupBounds;
                _footAnchor = _asset.FootAnchor;
                AnimationName = string.IsNullOrEmpty(animation) ? PickIdleAnimation() : animation;
                if (AnimationName != null) _instance.SetAnimation(0, AnimationName, loop, -1f);
            }
            catch
            {
                _instance?.Dispose();
                _instance = null;
                _asset.Release();
                throw;
            }
        }

        public static SkeletonRenderer Create(SpineModel model, string animation = null, bool loop = true, float fitScale = 0.92f)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            var asset = SpineAsset.FromModel(model);
            try
            {
                return Create(asset, model, animation, loop, fitScale);
            }
            finally
            {
                // 把资产所有权交给返回值/缓存引用；失败时这里释放最后一个引用。
                asset.Release();
            }
        }

        /// <summary>用共享资产创建旧版封装；封装只增加引用，不会接管资产所有权。</summary>
        public static SkeletonRenderer Create(SpineAsset asset, string animation = null, bool loop = true, float fitScale = 0.92f)
        {
            return Create(asset, null, animation, loop, fitScale);
        }

        private static SkeletonRenderer Create(SpineAsset asset, SpineModel model, string animation, bool loop, float fitScale)
        {
            var renderer = new SkeletonRenderer(asset, model, animation, loop);
            if (fitScale > 0) renderer.FitOptions.FitScale = fitScale;
            return renderer;
        }

        /// <summary>按当前 skin 的 setup pose 重新计算本地取景包围盒；不会改动共享资产的 Bounds。</summary>
        public virtual void RecomputeSetupBounds()
        {
            ThrowIfDisposed();
            var setup = new Skeleton(_asset.Data);
            if (_instance.Skeleton.Skin != null) setup.SetSkin(_instance.Skeleton.Skin);
            setup.SetToSetupPose();
            setup.UpdateWorldTransform();
            SpineSetupBounds.Compute(setup, out var bounds, out var anchor);
            _setupBounds = bounds;
            _footAnchor = anchor;
        }

        public virtual void RecomputeBounds()
        {
            RecomputeSetupBounds();
        }

        public virtual void SetAnimation(string name, bool loop = true)
        {
            ThrowIfDisposed();
            if (string.IsNullOrEmpty(name)) return;
            _instance.SetAnimation(0, name, loop, -1f);
            AnimationName = name;
        }

        public virtual void Update(float deltaSeconds)
        {
            ThrowIfDisposed();
            _instance.Update(deltaSeconds);
        }

        public virtual void Draw(SKCanvas canvas, SKMatrix modelToCanvas, SpineDrawOptions options = null)
        {
            ThrowIfDisposed();
            _instance.Draw(canvas, modelToCanvas, options);
        }

        public virtual void Draw(SKCanvas canvas, SKMatrix modelToCanvas, bool clear)
        {
            ThrowIfDisposed();
            _instance.Draw(canvas, modelToCanvas, clear);
        }

        /// <summary>兼容旧调用：按 <see cref="FitOptions"/> 生成取景矩阵后绘制；不会清屏。</summary>
        public virtual void Draw(SKCanvas canvas, int width, int height)
        {
            if (canvas == null || width < 8 || height < 8) return;
            Draw(canvas, CreateFitMatrix(width, height), null);
        }

        /// <summary>兼容包装：允许临时指定取景参数；不会清屏。</summary>
        public virtual void Draw(SKCanvas canvas, int width, int height, SpineFitOptions fitOptions)
        {
            if (canvas == null || width < 8 || height < 8) return;
            Draw(canvas, CreateFitMatrix(width, height, fitOptions), null);
        }

        /// <summary>
        /// 用 setup bounds 和取景参数构造 model-to-canvas 矩阵。
        /// 这是保留旧行为的辅助方法；嵌入式场景应优先自己传矩阵。
        /// </summary>
        public virtual SKMatrix CreateFitMatrix(float width, float height, SpineFitOptions options = null)
        {
            if (width <= 0 || height <= 0) return SKMatrix.CreateIdentity();

            var fit = options ?? FitOptions;
            float border = Math.Max(0f, fit.Border);
            float usableWidth = width - border * 2f;
            float usableHeight = height - border * 2f;
            if (usableWidth <= 0 || usableHeight <= 0) return SKMatrix.CreateIdentity();

            float boundsWidth = _setupBounds.Width;
            float boundsHeight = _setupBounds.Height;
            if (boundsWidth <= 0 || boundsHeight <= 0) boundsWidth = boundsHeight = 1f;

            float fitScale = fit.FitScale > 0 ? fit.FitScale : 1f;
            float scaleX, scaleY;
            if (fit.PreserveAspectRatio)
            {
                scaleX = scaleY = Math.Min(usableWidth / boundsWidth, usableHeight / boundsHeight) * fitScale;
            }
            else
            {
                scaleX = usableWidth / boundsWidth * fitScale;
                scaleY = usableHeight / boundsHeight * fitScale;
            }

            float scaledWidth = boundsWidth * scaleX;
            float scaledHeight = boundsHeight * scaleY;

            float left = fit.HorizontalAlignment == SpineFitAlignment.Start
                ? border
                : fit.HorizontalAlignment == SpineFitAlignment.End
                    ? width - border - scaledWidth
                    : width / 2f - scaledWidth / 2f;

            float floorY;
            if (fit.VerticalAlignment == SpineFitAlignment.Start)
                floorY = border + scaledHeight;
            else if (fit.VerticalAlignment == SpineFitAlignment.Center)
                floorY = height / 2f + scaledHeight / 2f;
            else
                floorY = height - border - usableHeight * Math.Clamp(fit.BottomMargin, 0f, 1f);

            float transX = left - _setupBounds.Left * scaleX;
            float transY = floorY + _setupBounds.Top * scaleY;

            return new SKMatrix
            {
                ScaleX = scaleX,
                SkewX = 0,
                TransX = transX,
                SkewY = 0,
                ScaleY = -scaleY,
                TransY = transY,
                Persp0 = 0,
                Persp1 = 0,
                Persp2 = 1,
            };
        }

        private string PickIdleAnimation()
        {
            foreach (var name in _asset.AnimationNames)
            {
                if (name != null && (name.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0 || name.Contains("待机")))
                    return name;
            }
            return _asset.AnimationNames.Count > 0 ? _asset.AnimationNames[0] : null;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SkeletonRenderer));
        }

        public virtual void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _instance?.Dispose();
            _instance = null;
            _asset.Release();
        }
    }
}
