using System;
using System.Collections.Generic;
using System.IO;
using SkiaSharp;
using Spine;

namespace SpineSkia
{
    /// <summary>贴图方式。Triangles 是标准的逐三角形绘制，Affine 是原项目的近似画法（保留用于对比）。</summary>
    public enum DrawMode
    {
        Triangles,
        Affine,
    }

    /// <summary>
    /// 把 <see cref="Skeleton"/> 的当前姿态画到 <see cref="SKCanvas"/> 上。
    /// 不依赖 WinForms：任何能拿到 SKCanvas 的宿主都能用。
    /// </summary>
    public sealed class SkeletonRenderer : IDisposable
    {
        private static readonly int[] QuadTriangles = { 0, 1, 2, 2, 3, 0 };

        private readonly SKImage _image;
        private readonly Atlas _atlas;
        private readonly SkeletonData _data;
        private readonly float _fitScale;

        private float[] _world = new float[1024];
        private SKPoint[] _positions = new SKPoint[256];
        private SKPoint[] _texCoords = new SKPoint[256];
        private SKColor[] _colors = new SKColor[256];

        private float _boundsMinX, _boundsMinY, _boundsMaxX, _boundsMaxY;
        private float _scale = 1f, _centerX, _floorY;

        public Skeleton Skeleton { get; }
        public AnimationState AnimationState { get; }
        public SpineModel Model { get; }
        public IReadOnlyList<string> AnimationNames { get; }
        public string AnimationName { get; private set; }
        public DrawMode Mode { get; set; } = DrawMode.Triangles;
        public float Speed { get; set; } = 1f;
        public SKColor Background { get; set; } = new SKColor(30, 30, 38);

        private SkeletonRenderer(SpineModel model, string animation, bool loop, float fitScale)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            _fitScale = fitScale <= 0 ? 0.92f : fitScale;

            _image = SKImage.FromBitmap(model.Texture);
            _atlas = new Atlas(new StringReader(model.AtlasText), "", new SkiaTextureLoader(model.Texture));
            _data = model.JsonText != null
                ? new SkeletonJson(_atlas).ReadSkeletonData(new StringReader(model.JsonText))
                : new SkeletonBinary(_atlas).ReadSkeletonData(new MemoryStream(model.SkeletonBytes));

            Skeleton = new Skeleton(_data);
            Skeleton.SetToSetupPose();
            Skeleton.UpdateWorldTransform();
            ComputeBounds();

            AnimationState = new AnimationState(new AnimationStateData(_data));
            var names = new List<string>();
            foreach (var a in _data.Animations) names.Add(a.Name);
            AnimationNames = names;

            AnimationName = string.IsNullOrEmpty(animation) ? PickIdleAnimation() : animation;
            if (AnimationName != null) AnimationState.SetAnimation(0, AnimationName, loop);
            AnimationState.Apply(Skeleton);
            Skeleton.UpdateWorldTransform();
        }

        public static SkeletonRenderer Create(SpineModel model, string animation = null, bool loop = true, float fitScale = 0.92f)
        {
            return new SkeletonRenderer(model, animation, loop, fitScale);
        }

        public void SetAnimation(string name, bool loop = true)
        {
            if (string.IsNullOrEmpty(name)) return;
            AnimationName = name;
            AnimationState.SetAnimation(0, name, loop);
            AnimationState.Apply(Skeleton);
            Skeleton.UpdateWorldTransform();
        }

        /// <summary>推进动画。<paramref name="deltaSeconds"/> 已按 Speed 缩放前的真实秒数。</summary>
        public void Update(float deltaSeconds)
        {
            if (deltaSeconds < 0) deltaSeconds = 0;
            // 防止窗口拖动/断点后一次跳太多
            if (deltaSeconds > 0.25f) deltaSeconds = 0.25f;
            AnimationState.Update(deltaSeconds * Speed);
            AnimationState.Apply(Skeleton);
            Skeleton.UpdateWorldTransform();
        }

        public void Draw(SKCanvas canvas, int width, int height)
        {
            if (canvas == null) return;
            if (width <= 0 || height <= 0) return;
            canvas.Clear(Background);
            if (width < 8 || height < 8) return;

            UpdateFit(width, height);

            using (var paint = new SKPaint { IsAntialias = true })
            using (var shader = SKShader.CreateBitmap(Model.Texture, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp))
            {
                paint.Shader = shader;

                foreach (var slot in Skeleton.DrawOrder)
                {
                    var attachment = slot.Attachment;
                    if (attachment == null) continue;

                    if (attachment is RegionAttachment region)
                    {
                        var atlasRegion = region.RendererObject as AtlasRegion;
                        if (atlasRegion == null) continue;
                        region.ComputeWorldVertices(slot.Bone, _world, 0);
                        DrawSlot(canvas, paint, slot, atlasRegion, region.UVs, _world, 4, QuadTriangles, width, height);
                    }
                    else if (attachment is MeshAttachment mesh)
                    {
                        var atlasRegion = mesh.RendererObject as AtlasRegion;
                        if (atlasRegion == null) continue;
                        int vertexCount = mesh.WorldVerticesLength / 2;
                        if (_world.Length < mesh.WorldVerticesLength) _world = new float[mesh.WorldVerticesLength];
                        mesh.ComputeWorldVertices(slot, _world);
                        DrawSlot(canvas, paint, slot, atlasRegion, mesh.UVs, _world, vertexCount, mesh.Triangles, width, height);
                    }
                }
            }
        }

        private void DrawSlot(SKCanvas canvas, SKPaint paint, Slot slot, AtlasRegion atlasRegion,
            float[] uvs, float[] world, int vertexCount, int[] triangles, int width, int height)
        {
            if (uvs == null || triangles == null || vertexCount <= 0) return;
            if (Mode == DrawMode.Affine)
            {
                DrawAffine(canvas, atlasRegion, uvs, world, vertexCount, width, height);
                return;
            }

            EnsureCapacity(vertexCount);
            float tw = Model.Texture.Width, th = Model.Texture.Height;
            var tint = Tint(slot);

            for (int i = 0; i < vertexCount; i++)
            {
                _positions[i] = new SKPoint(
                    width / 2f + (world[i * 2] - _centerX) * _scale,
                    _floorY - (world[i * 2 + 1] - _boundsMinY) * _scale);
                _texCoords[i] = new SKPoint(uvs[i * 2] * tw, uvs[i * 2 + 1] * th);
                _colors[i] = tint;
            }

            // 索引必须精确到本次的三角形数量：多传的索引会引用到上一次的顶点，画出乱线。
            var indices = new ushort[triangles.Length];
            for (int i = 0; i < triangles.Length; i++) indices[i] = (ushort)triangles[i];

            paint.BlendMode = MapBlendMode(slot.Data.BlendMode);
            using (var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, _positions, _texCoords, _colors, indices))
            {
                canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
            }
            paint.BlendMode = SKBlendMode.SrcOver;
        }

        private void DrawAffine(SKCanvas canvas, AtlasRegion atlasRegion, float[] uvs, float[] world, int vertexCount, int width, int height)
        {
            if (vertexCount < 3) return;
            float tw = Model.Texture.Width, th = Model.Texture.Height;

            var src = new SKPoint[3];
            var dst = new SKPoint[3];
            for (int i = 0; i < 3; i++)
            {
                src[i] = new SKPoint(uvs[i * 2] * tw, uvs[i * 2 + 1] * th);
                dst[i] = new SKPoint(
                    width / 2f + (world[i * 2] - _centerX) * _scale,
                    _floorY - (world[i * 2 + 1] - _boundsMinY) * _scale);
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
            using (var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium })
            {
                canvas.DrawImage(_image, 0, 0, paint);
            }
            canvas.Restore();
        }

        private static SKColor Tint(Slot slot)
        {
            float a = slot.A;
            return new SKColor(
                (byte)Math.Clamp(slot.R * 255f, 0f, 255f),
                (byte)Math.Clamp(slot.G * 255f, 0f, 255f),
                (byte)Math.Clamp(slot.B * 255f, 0f, 255f),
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

        private void EnsureCapacity(int vertexCount)
        {
            if (_positions.Length < vertexCount)
            {
                _positions = new SKPoint[vertexCount];
                _texCoords = new SKPoint[vertexCount];
                _colors = new SKColor[vertexCount];
            }
        }

        private void UpdateFit(int width, int height)
        {
            float bw = _boundsMaxX - _boundsMinX;
            float bh = _boundsMaxY - _boundsMinY;
            if (bw <= 0 || bh <= 0) bw = bh = 1;

            _scale = Math.Min(width / bw, height / bh) * _fitScale;
            _centerX = (_boundsMinX + _boundsMaxX) / 2f;
            _floorY = height - height * 0.04f;
        }

        // 用 setup pose 算包围盒，避免动画播放时画面忽大忽小。
        private void ComputeBounds()
        {
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (var slot in Skeleton.DrawOrder)
            {
                var attachment = slot.Attachment;
                if (attachment == null) continue;

                int vertexCount;
                if (attachment is RegionAttachment region)
                {
                    region.ComputeWorldVertices(slot.Bone, _world, 0);
                    vertexCount = 4;
                }
                else if (attachment is MeshAttachment mesh)
                {
                    vertexCount = mesh.WorldVerticesLength / 2;
                    if (_world.Length < mesh.WorldVerticesLength) _world = new float[mesh.WorldVerticesLength];
                    mesh.ComputeWorldVertices(slot, _world);
                }
                else
                {
                    continue;
                }

                for (int i = 0; i < vertexCount; i++)
                {
                    float x = _world[i * 2];
                    float y = _world[i * 2 + 1];
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }

            if (minX == float.MaxValue || minY == float.MaxValue)
            {
                _boundsMinX = _boundsMinY = 0;
                _boundsMaxX = _boundsMaxY = 100;
                return;
            }

            _boundsMinX = minX;
            _boundsMinY = minY;
            _boundsMaxX = maxX;
            _boundsMaxY = maxY;
        }

        private string PickIdleAnimation()
        {
            foreach (var a in _data.Animations)
            {
                if (a.Name != null && (a.Name.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0 || a.Name.Contains("待机")))
                    return a.Name;
            }
            return _data.Animations.Count > 0 ? _data.Animations.Items[0].Name : null;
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

        public void Dispose()
        {
            _image?.Dispose();
        }
    }
}
