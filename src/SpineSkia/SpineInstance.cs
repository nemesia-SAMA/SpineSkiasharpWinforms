using System;
using System.Collections.Generic;
using SkiaSharp;
using Spine;

namespace SpineSkia
{
    /// <summary>一个可独立播放、变形、命中的 Spine 实例。</summary>
    public interface ISpineInstance : IDisposable
    {
        SpineAsset Asset { get; }
        Skeleton Skeleton { get; }
        AnimationState AnimationState { get; }
        AnimationStateData AnimationData { get; }
        SkeletonBounds Bounds { get; }
        SKRect SetupBounds { get; }
        SKPoint FootAnchor { get; }
        bool IsDisposed { get; }
        DrawMode Mode { get; set; }
        float Speed { get; set; }
        float MaxDeltaTime { get; set; }
        event Action<SpineInstance, Event> AnimationEvent;

        void Update(float deltaSeconds);
        void SetAnimation(int track, string name, bool loop, float mix);
        void SetAnimation(string name, bool loop = true);
        void SetAnimation(string name);
        void SetMix(string fromName, string toName, float duration);
        string GetCurrentAnimationName(int track);
        void SetSkin(string skinName);
        void RecomputeSetupBounds();
        void RecomputeBounds();
        void UpdateBounds();
        void Draw(SKCanvas canvas, SKMatrix modelToCanvas);
        void Draw(SKCanvas canvas, SKMatrix modelToCanvas, SpineDrawOptions options);
        void Draw(SKCanvas canvas, SKMatrix modelToCanvas, bool clear);
        bool HitTest(float x, float y);
        Event[] DrainEvents();
    }

    /// <summary>
    /// 每实例可变状态：Skeleton、AnimationState、颜色、顶点缓冲和命中边界。
    /// 贴图、Shader、Atlas 和 SkeletonData 来自共享的 <see cref="SpineAsset"/>；
    /// Dispose 只释放本实例状态并释放对资产的引用，不会直接释放共享资源。
    /// </summary>
    public class SpineInstance : ISpineInstance
    {
        private static readonly int[] QuadTriangles = { 0, 1, 2, 2, 3, 0 };

        private readonly SpineAsset _asset;
        private readonly SkeletonClipping _clipper = new SkeletonClipping();
        private readonly List<Event> _events = new List<Event>();
        private readonly Dictionary<int, VertexBuffer> _vertexBuffers = new Dictionary<int, VertexBuffer>();
        private readonly Dictionary<int, ushort[]> _dynamicIndexBuffers = new Dictionary<int, ushort[]>();
        private float[] _world = new float[1024];
        private SKPaint _paint;
        private SKPaint _affinePaint;
        private SKRect _setupBounds;
        private SKPoint _footAnchor;
        private bool _disposed;

        public SpineAsset Asset => _asset;
        public Skeleton Skeleton { get; }
        public AnimationState AnimationState { get; }
        public AnimationStateData AnimationData { get; }
        public SkeletonBounds Bounds { get; }
        public bool IsDisposed => _disposed;
        public DrawMode Mode { get; set; } = DrawMode.Triangles;
        public float Speed { get; set; } = 1f;

        /// <summary>单次 Update 允许推进的最大秒数；&lt;= 0 表示不限制。默认 0.25。</summary>
        public float MaxDeltaTime { get; set; } = 0.25f;

        /// <summary>动画事件实时回调；Event 对象来自当前 TrackEntry 的 EventTimeline。</summary>
        public event Action<SpineInstance, Event> AnimationEvent;

        /// <summary>DrainEvents 队列上限；默认 256，0 表示不排队（只触发回调）。</summary>
        public int MaxQueuedEvents { get; set; } = 256;

        /// <summary>当前 skin 的 setup bounds（每实例维护，切换 skin 后自动重算）。</summary>
        public SKRect SetupBounds => _setupBounds;
        /// <summary>当前 skin 的脚底锚点（每实例维护）。</summary>
        public SKPoint FootAnchor => _footAnchor;

        public SpineInstance(SpineAsset asset)
        {
            _asset = asset ?? throw new ArgumentNullException(nameof(asset));
            _asset.AddRef();

            try
            {
                Skeleton = new Skeleton(asset.Data);
                AnimationData = new AnimationStateData(asset.Data);
                AnimationState = new AnimationState(AnimationData);
                Skeleton.SetToSetupPose();
                Skeleton.UpdateWorldTransform();
                _setupBounds = asset.SetupBounds;
                _footAnchor = asset.FootAnchor;
                Bounds = new SkeletonBounds();
                _paint = new SKPaint { IsAntialias = true };
                _affinePaint = new SKPaint { FilterQuality = SKFilterQuality.Medium };
                AnimationState.Event += OnAnimationEvent;
            }
            catch
            {
                _paint?.Dispose();
                _affinePaint?.Dispose();
                _asset.Release();
                throw;
            }
        }

        public static SpineInstance CreateInstance(SpineAsset asset)
        {
            return new SpineInstance(asset);
        }

        public virtual void Update(float deltaSeconds)
        {
            ThrowIfDisposed();
            if (deltaSeconds < 0) deltaSeconds = 0;
            if (MaxDeltaTime > 0 && deltaSeconds > MaxDeltaTime) deltaSeconds = MaxDeltaTime;

            AnimationState.Update(deltaSeconds * Speed);
            AnimationState.Apply(Skeleton);
            Skeleton.UpdateWorldTransform();
        }

        /// <summary>切换动画。mix 为负表示保留 TrackEntry 的默认混合时长。</summary>
        public virtual void SetAnimation(int track, string name, bool loop, float mix)
        {
            ThrowIfDisposed();
            if (name == null) throw new ArgumentNullException(nameof(name));

            var entry = AnimationState.SetAnimation(track, name, loop);
            if (mix >= 0) entry.MixDuration = mix;
            AnimationState.Apply(Skeleton);
            Skeleton.UpdateWorldTransform();
        }

        public virtual void SetAnimation(string name, bool loop = true)
        {
            SetAnimation(0, name, loop, -1f);
        }

        public virtual void SetAnimation(string name)
        {
            SetAnimation(0, name, true, -1f);
        }

        public virtual void SetMix(string fromName, string toName, float duration)
        {
            ThrowIfDisposed();
            AnimationData.SetMix(fromName, toName, duration);
        }

        public virtual void SetSkin(string skinName)
        {
            ThrowIfDisposed();
            if (skinName == null) throw new ArgumentNullException(nameof(skinName));
            Skeleton.SetSkin(skinName);
            Skeleton.SetSlotsToSetupPose();
            Skeleton.UpdateWorldTransform();
            AnimationState.Apply(Skeleton);
            Skeleton.UpdateWorldTransform();
            RecomputeSetupBounds();
        }

        /// <summary>按当前 skin 重新计算本实例的 setup bounds，不修改共享资产。</summary>
        public virtual void RecomputeSetupBounds()
        {
            ThrowIfDisposed();
            var setup = new Skeleton(_asset.Data);
            if (Skeleton.Skin != null) setup.SetSkin(Skeleton.Skin);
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

        /// <summary>取出并清空已经触发的动画事件；适合跨语言调用（Java/JNI）侧轮询。</summary>
        public virtual Event[] DrainEvents()
        {
            ThrowIfDisposed();
            if (_events.Count == 0) return Array.Empty<Event>();
            var result = _events.ToArray();
            _events.Clear();
            return result;
        }

        public virtual string GetCurrentAnimationName(int track)
        {
            ThrowIfDisposed();
            return AnimationState.GetCurrent(track)?.Animation?.Name;
        }

        public virtual void UpdateBounds()
        {
            ThrowIfDisposed();
            Bounds.Update(Skeleton, true);
        }

        /// <summary>按模型/Spine 世界坐标做 bounding box 命中测试（不是屏幕坐标）。</summary>
        public virtual bool HitTest(float x, float y)
        {
            UpdateBounds();
            return Bounds.ContainsPoint(x, y) != null;
        }

        /// <summary>
        /// 把当前姿态画到 canvas。默认不清屏、不自动取景；
        /// modelToCanvas 由宿主决定。Shader 和图集页来自共享资产缓存。
        /// </summary>
        public virtual void Draw(SKCanvas canvas, SKMatrix modelToCanvas, SpineDrawOptions options = null)
        {
            ThrowIfDisposed();
            if (canvas == null) return;
            if (options != null && options.Clear) canvas.Clear(options.ClearColor);

            canvas.Save();
            try
            {
                var matrix = modelToCanvas;
                canvas.Concat(ref matrix);
                _clipper.ClipEnd();

                foreach (var slot in Skeleton.DrawOrder)
                {
                    var attachment = slot.Attachment;
                    if (attachment == null)
                    {
                        _clipper.ClipEnd(slot);
                        continue;
                    }

                    if (attachment is ClippingAttachment clipping)
                    {
                        _clipper.ClipStart(slot, clipping);
                        continue;
                    }

                    if (attachment is RegionAttachment region)
                    {
                        var atlasRegion = region.RendererObject as AtlasRegion;
                        var texturePage = atlasRegion?.page?.rendererObject as SpineTexturePage;
                        if (texturePage == null)
                        {
                            _clipper.ClipEnd(slot);
                            continue;
                        }

                        region.ComputeWorldVertices(slot.Bone, _world, 0);
                        var tint = Tint(Skeleton, slot, region);
                        if (_clipper.IsClipping)
                        {
                            _clipper.ClipTriangles(_world, 8, QuadTriangles, QuadTriangles.Length, region.UVs);
                            DrawClipped(canvas, slot, texturePage, atlasRegion, tint);
                        }
                        else
                        {
                            DrawSlot(canvas, slot, texturePage, atlasRegion, region.UVs, _world, 4,
                                _asset.GetTriangleIndices(QuadTriangles), tint);
                        }
                    }
                    else if (attachment is MeshAttachment mesh)
                    {
                        var atlasRegion = mesh.RendererObject as AtlasRegion;
                        var texturePage = atlasRegion?.page?.rendererObject as SpineTexturePage;
                        if (texturePage == null)
                        {
                            _clipper.ClipEnd(slot);
                            continue;
                        }

                        int vertexCount = mesh.WorldVerticesLength / 2;
                        if (_world.Length < mesh.WorldVerticesLength) _world = new float[mesh.WorldVerticesLength];
                        mesh.ComputeWorldVertices(slot, _world);
                        var tint = Tint(Skeleton, slot, mesh);
                        if (_clipper.IsClipping)
                        {
                            _clipper.ClipTriangles(_world, mesh.WorldVerticesLength, mesh.Triangles,
                                mesh.Triangles.Length, mesh.UVs);
                            DrawClipped(canvas, slot, texturePage, atlasRegion, tint);
                        }
                        else
                        {
                            DrawSlot(canvas, slot, texturePage, atlasRegion, mesh.UVs, _world, vertexCount,
                                _asset.GetTriangleIndices(mesh.Triangles), tint);
                        }
                    }

                    _clipper.ClipEnd(slot);
                }
                _clipper.ClipEnd();
            }
            finally
            {
                canvas.Restore();
            }
        }

        public virtual void Draw(SKCanvas canvas, SKMatrix modelToCanvas)
        {
            Draw(canvas, modelToCanvas, null);
        }

        /// <summary>clear=false 等价于 options=null；clear=true 用默认透明色清屏。</summary>
        public virtual void Draw(SKCanvas canvas, SKMatrix modelToCanvas, bool clear)
        {
            Draw(canvas, modelToCanvas, clear ? new SpineDrawOptions { Clear = true } : null);
        }

        private void DrawClipped(SKCanvas canvas, Slot slot, SpineTexturePage texturePage, AtlasRegion atlasRegion,
            SKColor tint)
        {
            if (_clipper.ClippedVertices.Count == 0 || _clipper.ClippedTriangles.Count == 0) return;

            var indices = GetDynamicIndices(_clipper.ClippedTriangles.Items, _clipper.ClippedTriangles.Count);
            DrawSlot(canvas, slot, texturePage, atlasRegion,
                _clipper.ClippedUVs.Items,
                _clipper.ClippedVertices.Items,
                _clipper.ClippedVertices.Count / 2,
                indices,
                tint);
        }

        private void DrawSlot(SKCanvas canvas, Slot slot, SpineTexturePage texturePage, AtlasRegion atlasRegion,
            float[] uvs, float[] world, int vertexCount, ushort[] indices, SKColor tint)
        {
            if (uvs == null || indices == null || indices.Length == 0 || vertexCount <= 0) return;
            if (Mode == DrawMode.Affine)
            {
                DrawAffine(canvas, texturePage, atlasRegion, uvs, world, vertexCount);
                return;
            }

            var buffer = GetVertexBuffer(vertexCount);
            float tw = texturePage.PageWidth, th = texturePage.PageHeight;

            for (int i = 0; i < vertexCount; i++)
            {
                buffer.Positions[i] = new SKPoint(world[i * 2], world[i * 2 + 1]);
                buffer.TexCoords[i] = new SKPoint(uvs[i * 2] * tw, uvs[i * 2 + 1] * th);
                buffer.Colors[i] = tint;
            }

            _paint.Shader = texturePage.Shader;
            _paint.FilterQuality = texturePage.FilterQuality;
            _paint.BlendMode = MapBlendMode(slot.Data.BlendMode);
            using (var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles,
                buffer.Positions, buffer.TexCoords, buffer.Colors, indices))
            {
                canvas.DrawVertices(vertices, SKBlendMode.Modulate, _paint);
            }
            _paint.BlendMode = SKBlendMode.SrcOver;
        }

        private void DrawAffine(SKCanvas canvas, SpineTexturePage texturePage, AtlasRegion atlasRegion,
            float[] uvs, float[] world, int vertexCount)
        {
            if (vertexCount < 3) return;
            float tw = texturePage.PageWidth, th = texturePage.PageHeight;

            var src = new SKPoint[3];
            var dst = new SKPoint[3];
            for (int i = 0; i < 3; i++)
            {
                src[i] = new SKPoint(uvs[i * 2] * tw, uvs[i * 2 + 1] * th);
                dst[i] = new SKPoint(world[i * 2], world[i * 2 + 1]);
            }

            var matrix = ComputeAffine(src[0], src[1], src[2], dst[0], dst[1], dst[2]);
            var clipRect = SKRect.Create(
                atlasRegion.u * tw + 0.5f,
                atlasRegion.v * th + 0.5f,
                (atlasRegion.u2 - atlasRegion.u) * tw - 1f,
                (atlasRegion.v2 - atlasRegion.v) * th - 1f);

            canvas.Save();
            canvas.Concat(ref matrix);
            canvas.ClipRect(clipRect);
            _affinePaint.FilterQuality = texturePage.FilterQuality;
            canvas.DrawImage(texturePage.Image, 0, 0, _affinePaint);
            canvas.Restore();
        }

        private static SKColor Tint(Skeleton skeleton, Slot slot, Attachment attachment)
        {
            float r = skeleton.R * slot.R;
            float g = skeleton.G * slot.G;
            float b = skeleton.B * slot.B;
            float a = skeleton.A * slot.A;

            if (attachment is RegionAttachment region)
            {
                r *= region.R;
                g *= region.G;
                b *= region.B;
                a *= region.A;
            }
            else if (attachment is MeshAttachment mesh)
            {
                r *= mesh.R;
                g *= mesh.G;
                b *= mesh.B;
                a *= mesh.A;
            }

            return new SKColor(
                (byte)Math.Clamp(r * 255f, 0f, 255f),
                (byte)Math.Clamp(g * 255f, 0f, 255f),
                (byte)Math.Clamp(b * 255f, 0f, 255f),
                (byte)Math.Clamp(a * 255f, 0f, 255f));
        }

        private static SKBlendMode MapBlendMode(Spine.BlendMode mode)
        {
            switch (mode)
            {
                case Spine.BlendMode.Additive: return SKBlendMode.Plus;
                case Spine.BlendMode.Multiply: return SKBlendMode.Multiply;
                case Spine.BlendMode.Screen: return SKBlendMode.Screen;
                default: return SKBlendMode.SrcOver;
            }
        }

        private VertexBuffer GetVertexBuffer(int vertexCount)
        {
            if (!_vertexBuffers.TryGetValue(vertexCount, out var buffer))
            {
                buffer = new VertexBuffer(vertexCount);
                _vertexBuffers.Add(vertexCount, buffer);
            }
            return buffer;
        }

        private ushort[] GetDynamicIndices(int[] triangles, int triangleCount)
        {
            if (!_dynamicIndexBuffers.TryGetValue(triangleCount, out var indices))
            {
                indices = new ushort[triangleCount];
                _dynamicIndexBuffers.Add(triangleCount, indices);
            }
            for (int i = 0; i < triangleCount; i++) indices[i] = (ushort)triangles[i];
            return indices;
        }

        private static SKMatrix ComputeAffine(SKPoint s0, SKPoint s1, SKPoint s2, SKPoint d0, SKPoint d1, SKPoint d2)
        {
            float denom = s0.X * (s1.Y - s2.Y) + s1.X * (s2.Y - s0.Y) + s2.X * (s0.Y - s1.Y);
            if (Math.Abs(denom) < 1e-6f) return SKMatrix.CreateIdentity();

            float a = (d0.X * (s1.Y - s2.Y) + d1.X * (s2.Y - s0.Y) + d2.X * (s0.Y - s1.Y)) / denom;
            float b = (d0.X * (s2.X - s1.X) + d1.X * (s0.X - s2.X) + d2.X * (s1.X - s0.X)) / denom;
            float c = d0.X - a * s0.X - b * s0.Y;
            float d = (d0.Y * (s1.Y - s2.Y) + d1.Y * (s2.Y - s0.Y) + d2.Y * (s0.Y - s1.Y)) / denom;
            float e = (d0.Y * (s2.X - s1.X) + d1.Y * (s0.X - s2.X) + d2.Y * (s1.X - s0.X)) / denom;
            float f = d0.Y - d * s0.X - e * s0.Y;

            return new SKMatrix
            {
                ScaleX = a,
                SkewX = b,
                TransX = c,
                SkewY = d,
                ScaleY = e,
                TransY = f,
                Persp0 = 0,
                Persp1 = 0,
                Persp2 = 1,
            };
        }

        private void OnAnimationEvent(TrackEntry entry, Event e)
        {
            if (MaxQueuedEvents > 0 && _events.Count < MaxQueuedEvents) _events.Add(e);
            AnimationEvent?.Invoke(this, e);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SpineInstance));
        }

        private sealed class VertexBuffer
        {
            public readonly SKPoint[] Positions;
            public readonly SKPoint[] TexCoords;
            public readonly SKColor[] Colors;

            public VertexBuffer(int vertexCount)
            {
                Positions = new SKPoint[vertexCount];
                TexCoords = new SKPoint[vertexCount];
                Colors = new SKColor[vertexCount];
            }
        }

        public virtual void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            AnimationState.Event -= OnAnimationEvent;
            _clipper.ClipEnd();
            _events.Clear();
            _vertexBuffers.Clear();
            _dynamicIndexBuffers.Clear();
            _paint?.Dispose();
            _affinePaint?.Dispose();
            _paint = null;
            _affinePaint = null;
            _asset.Release();
        }
    }
}
