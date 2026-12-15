using System;
using SkiaSharp;
using Spine;

namespace SpineSkia
{
    /// <summary>用某个 Skeleton 的当前 setup 姿态计算包围盒和脚底锚点。</summary>
    internal static class SpineSetupBounds
    {
        public static void Compute(Skeleton skeleton, out SKRect bounds, out SKPoint anchor)
        {
            var world = new float[1024];
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;

            foreach (var slot in skeleton.DrawOrder)
            {
                var attachment = slot.Attachment;
                if (attachment == null) continue;

                int vertexCount;
                if (attachment is RegionAttachment region)
                {
                    region.ComputeWorldVertices(slot.Bone, world, 0);
                    vertexCount = 4;
                }
                else if (attachment is MeshAttachment mesh)
                {
                    vertexCount = mesh.WorldVerticesLength / 2;
                    if (world.Length < mesh.WorldVerticesLength) world = new float[mesh.WorldVerticesLength];
                    mesh.ComputeWorldVertices(slot, world);
                }
                else
                {
                    continue;
                }

                for (int i = 0; i < vertexCount; i++)
                {
                    float x = world[i * 2];
                    float y = world[i * 2 + 1];
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }

            if (minX == float.MaxValue || minY == float.MaxValue)
            {
                bounds = new SKRect(0, 0, 100, 100);
                anchor = new SKPoint(50, 0);
                return;
            }

            bounds = new SKRect(minX, minY, maxX, maxY);
            anchor = new SKPoint((minX + maxX) / 2f, minY);
        }
    }
}
