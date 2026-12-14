# 明日方舟基建小人渲染器（提取版）原理分析与可复用性评估

> 评估对象：`spine-skia-winforms` 仓库（Spine 3.8 + SkiaSharp + WinForms 的提取版）。
> 评估目标：判断它能否作为“明日方舟基建小人”的渲染/拼接基础，以及需要补哪些层。
> 结论先行：**它是一个干净的“Spine 3.8 → SkiaSharp 单模型渲染内核”，不是基建场景渲染器。**
> 作为内核复用价值高（约 70%）；作为“基建小人拼接/房间场景”只能算 30–40% 的起点，缺口主要在场景层、素材适配和动画状态机，而不在骨骼/网格绘制。

---

## 1. 一句话结论

这个仓库把 Spine 运行时和 Skia 光栅化之间最难啃的一层做对了：**骨骼姿态 → 世界顶点 → 三角形 + UV + 索引 → `SKVertices` → `DrawVertices`**，并处理了 setup pose 取景、slot 颜色、混合模式、网格变形和 WinForms 高 DPI。

但它刻意只做“一个 skeleton 画到一张画布”，因此：

- **可以直接复用**：`SpineModel`、`SkeletonRenderer` 的 Triangles 路径、`SkiaTextureLoader`（单页前提）、`SpineRender` CLI。
- **需要改造**：`Draw` 的“清屏 + 自动铺满画布”、单页图集、裁剪、颜色栈、动画映射、`SpineView` 的 GDI 回读。
- **基本没有**：多小人/家具/房间的场景层、动画状态机、交互、素材清单与解包管线。
- **建议放弃**：`Affine` 模式（原项目遗留的 GDI+ 近似画法），除非只用于回归对比。

---

## 2. 代码地图

| 层 | 位置 | 职责 | 复用判断 |
|---|---|---|---|
| Spine 运行时 | `runtime/spine-csharp-3.8/` | 解析 `.skel/.json/.atlas`、骨骼/约束/动画/蒙皮 | 高；版本匹配舟游 3.8.99，但受 Spine 许可约束 |
| 纹理适配 | `src/SpineSkia/SkiaTextureLoader.cs` | 把一张 `SKBitmap` 塞给 `AtlasPage` | 高；但单页假设 |
| 模型 DTO | `src/SpineSkia/SpineModel.cs` | 贴图 + atlas 文本 + skel/json 字节 | 中高；需多页、素材清单 |
| 渲染核心 | `src/SpineSkia/SkeletonRenderer.cs` | 姿态推进、顶点、取景、Skia 绘制 | 高；需拆“取景/清屏/场景变换” |
| WinForms 宿主 | `src/SpineSkia.WinForms/SpineView.cs` | 定时器、DPI、Skia→GDI 位图 | 低到中；适合预览，不适合生产场景 |
| CLI | `tools/SpineRender/Program.cs` | 无窗口渲 PNG | 高；适合做 golden image/序列帧 |
| Demo | `samples/SpineBoyDemo/Program.cs` | 打开/拖拽/切动画/截图 | 仅演示 |

依赖方向是干净的：`SpineSkia` 不引用 WinForms，`SKCanvas` 是唯一绘制入口，所以核心可以被 Avalonia/WPF/MAUI/控制台复用；WinForms 只是宿主之一。

---

## 3. 渲染原理

### 3.1 数据加载

`SpineModel.FromFiles`（`SpineModel.cs:34`）：

1. 骨架文件决定目录和 baseName。
2. 默认找同名 `.atlas`，读文本。
3. 从 atlas 第一行找第一张 `.png`；找不到就退回 `baseName.png`。
4. `SKBitmap.Decode` 解码贴图。
5. `.json` 走 `SkeletonJson`，否则走 `SkeletonBinary`。

`SkiaTextureLoader.Load`（`SkiaTextureLoader.cs:16`）对**每一个** `AtlasPage` 都返回同一张 `SKBitmap`；`SkeletonRenderer` 在绘制时也始终把 `Model.Texture` 绑成 shader。这就是“图集按单页处理”的实现方式：简单，但多页图集会把第二页的 UV 采到第一页的像素上。

### 3.2 姿态推进

`SkeletonRenderer.Update`（`SkeletonRenderer.cs:88`）：

```
dt = clamp(dt, 0, 0.25)
AnimationState.Update(dt * Speed)
AnimationState.Apply(Skeleton)
Skeleton.UpdateWorldTransform()
```

`UpdateWorldTransform` 负责：

- 骨骼层级、局部/世界变换；
- IK、Transform、Path 约束；
- 皮肤要求的骨骼/约束；
- slot 的 attachment 选择；
- mesh 的 deform 在 `ComputeWorldVertices` 时才应用。

`AnimationState` 只使用 track 0，默认 mix 为 0；`SetAnimation`（`:78`）直接切换，因此不同动画之间是硬切，没有过渡。对“预览一个动画”没问题，对“Default → Move → Sit”的基建行为不够。

### 3.3 顶点生成

`Draw`（`:98`）遍历 `Skeleton.DrawOrder`，分两类：

**RegionAttachment**（`:117`）

- `region.ComputeWorldVertices(slot.Bone, _world, 0)` 算 4 个世界顶点；
- UV 用 `region.UVs`（已经按 atlas 的 rotate 处理）；
- 三角形索引固定 `{0,1,2, 2,3,0}`。

**MeshAttachment**（`:124`）

- 顶点数 = `mesh.WorldVerticesLength / 2`；
- `mesh.ComputeWorldVertices(slot, _world)` 应用骨骼权重和 deform；
- UV 用 `mesh.UVs`，索引用 `mesh.Triangles`。

两条路径输出的都是 Spine 世界坐标（Y 向上），单位是骨架单位，不是像素。

### 3.4 取景（Viewer Camera）

`ComputeBounds`（`:247`）在构造时对 **setup pose** 扫一遍 Region/Mesh，得到 AABB；`UpdateFit`（`:235`）每帧算：

```
scale   = min(width / boundsWidth, height / boundsHeight) * 0.92
centerX = (minX + maxX) / 2
floorY  = height * 0.96

screenX = width/2 + (worldX - centerX) * scale
screenY = floorY - (worldY - minY) * scale     // Y 翻转
```

设计意图很清楚：

- 用 setup pose 而不是当前动画帧，避免角色呼吸/挥手时画面忽大忽小；
- 底部对齐 + 4% 边距，单角色预览好看；
- 居中和铺满，适合“一个控件显示一个模型”。

代价也很明确：**每换一个模型/画布尺寸，就重新算一套缩放和位置**。这对“一个模型一个窗口”是优点，对“一个房间里摆 20 个小人、共享同一套世界坐标”是硬伤。

### 3.5 光栅化

`DrawSlot`（`:137`）对每个附件：

1. 把世界顶点映射到屏幕坐标；
2. UV × 贴图尺寸得到像素纹理坐标；
3. 每个顶点颜色 = `Tint(slot)`（slot 的 RGBA）；
4. 索引转 `ushort[]`；
5. `SKVertices.CreateCopy(...)`；
6. `canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint)`。

`paint.Shader` 是整张图的 `SKShader`；`SKBlendMode.Modulate` 让顶点色与贴图相乘；`paint.BlendMode` 再按 slot 的 Spine 混合模式映射到 Skia：

| Spine | Skia |
|---|---|
| Normal | `SrcOver` |
| Additive | `Plus` |
| Multiply | `Multiply` |
| Screen | `Screen` |

这是标准的“逐附件一次 draw call”实现，正确性足够，但没有批处理；每个附件都会 new 一个 `SKVertices` 和一个 `ushort[]`。

### 3.6 Affine 模式（原项目遗留）

`DrawAffine`（`:172`）用前 3 个顶点解一个 3×3 仿射矩阵（`ComputeAffine`，`:306`），把整张贴图变换过去，再用 atlas region 的 `u/v/u2/v2` 做 `ClipRect`。

它只对 **RegionAttachment** 近似正确；对 MeshAttachment，前 3 个顶点决定不了整张网格的形变，会错位。代码里也保留了“Affine 是原版”的注释，说明原项目大概率是 GDI+ 逐附件 `DrawImage` + 矩阵的写法，这个提取版用 `Triangles` 替换了它。**新项目不应再走 Affine。**

### 3.7 WinForms 宿主

`SpineView`（`SpineView.cs`）：

- 30 fps 定时器（`:35`），`Stopwatch` 算 dt；
- `Render`（`:167`）每帧创建 `SKSurface`（DPI 像素尺寸）→ `Draw` → `Snapshot` → `SKBitmap.FromImage` → GDI `Bitmap`（`:198`）；
- `OnPaint` 把 GDI 位图绘制到控件（`:192`）；
- `Dispose` 停 Timer、释放 renderer/model/bitmap（`:230`）。

这条路径简单、能跑，但每帧至少两次全画布拷贝（Skia 快照 → SKBitmap → GDI Bitmap），并且 `Draw` 自带清屏和自动取景，所以它本质上是“单模型预览控件”。

---

## 4. 关键设计取舍

| 选择 | 好处 | 代价 |
|---|---|---|
| 单页图集 | 代码极简，一张 `SKBitmap` 走天下 | 多页图集直接错；舟游部分立绘/特效素材会踩 |
| 只叠加 slot 颜色 | 不需要处理 skeleton/attachment 颜色栈 | 全局淡入淡出、附件 tint 不生效 |
| setup pose 包围盒 | 播放稳定，不抖 | 动画中才出现的附件/武器可能被裁；换 skin 后不更新 |
| 每个模型自动 fit | 单模型预览开箱即用 | 多角色比例/位置不可控，无法共享世界坐标 |
| 每附件一个 `SKVertices` | 实现直接、正确 | 多角色时分配和 draw call 偏多 |
| Affine 保留 | 可和原项目对比 | 网格错位，易误用 |
| 不接 clipping | 代码少 | 有遮罩的素材会画穿 |
| GDI 回读 | 不依赖 `SkiaSharp.Views.WindowsForms` | 每帧多拷贝，透明/预乘 alpha 需小心 |

---

## 5. 可复用性评分

| 维度 | 评分 | 说明 |
|---|---:|---|
| 代码可读性 | 8.5/10 | 小、直白、注释到位；坑点有说明 |
| 分层与解耦 | 8/10 | core 不依赖 WinForms，`SKCanvas` 入口干净 |
| Spine 3.8 兼容 | 9/10 | 与舟游 3.8.99 匹配；注意 3.8.75 会被运行时拒绝 |
| 单模型渲染正确性 | 7.5/10 | Region/Mesh/UV/索引/混合基本正确；缺 clipping/颜色栈 |
| 素材兼容 | 6/10 | 单页、无 PMA、无多页、无加密包；舟游需解包 |
| 场景/拼接能力 | 2/10 | 没有场景图、没有多实例、`Draw` 会清屏 |
| 动画控制 | 6/10 | track 0、循环、速度够用；缺 mix/事件/状态机 |
| 单模型性能 | 8/10 | 一个 chibi 没问题 |
| 多角色性能 | 4/10 | 每帧 Surface/快照/GDI 拷贝 + 每附件分配 |
| 工程化 | 6/10 | 无测试、无接口、无素材清单；但代码小，易补 |
| 许可合规 | 需处理 | Spine runtime 许可 + 舟游素材版权 |

**综合判断**：

- 当“Spine 3.8 → SkiaSharp 的渲染内核”：**7.5/10，可复用**。
- 当“明日方舟基建小人拼接/场景渲染器”：**3.5–4/10，只能作为起点**。
- 当“模型查看器/序列帧导出/回归验证工具”：**8.5/10，很好用**。

---

## 6. 和“明日方舟基建小人”的具体差距

### 6.1 素材层

- **版本**：舟游角色 Spine 普遍是 3.8.99，这里运行时是 3.8，匹配；`SkeletonJson`/`SkeletonBinary` 会拒绝 `3.8.75`，但舟游不是这个版本，问题不大。
- **文件形态**：这里只吃散装 `.skel/.atlas/.png`；舟游素材在 Unity AssetBundle 里，需要 ArkUnpacker/AssetStudio/UnityPy 之类先解包。这一步不在仓库里，且是实际项目的一半工作量。
- **多页图集**：`SkiaTextureLoader.Load` 对每页都返回同一张图；`Draw` 也始终用 `Model.Texture`。只要素材有第二页，UV 就会采错。舟游基建小人多数是单页，但皮肤/特效/立绘不一定。
- **页面尺寸**：代码用 `Model.Texture.Width/Height` 算 UV 像素坐标，而不是 `atlasRegion.page.width/height`；如果 PNG 尺寸和 atlas 声明不一致，也会错。
- **纹理过滤**：atlas 里的 `filter: Linear,Linear` 被解析了但没用；`SKShader.CreateBitmap` 没有显式采样质量，放大时可能偏硬。
- **PMA**：如果素材是预乘 alpha 导出，当前没有处理；普通 straight alpha 没问题。
- **许可**：Spine runtime 需要每个用户有 Spine Editor 授权；舟游素材版权归鹰角，不能随仓库分发。仓库的 `THIRD-PARTY-NOTICES.md` 已经写明这一点。

### 6.2 动画层

舟游基建小人的动画集合通常是（社区素材整理中常见的）：

```
Default / Interact / Move / Relax / Sit / Sleep
```

而 `PickIdleAnimation`（`SkeletonRenderer.cs:296`）只匹配 `idle` 或 `待机`：

```csharp
if (a.Name.IndexOf("idle", OrdinalIgnoreCase) >= 0 || a.Name.Contains("待机"))
    return a.Name;
return _data.Animations.Items[0].Name;   // 退回第一个
```

`Default` 不匹配，所以会退回“第一个动画”。如果素材里 `Default` 恰好排第一，看起来正常；否则会播错。对基建场景，应该用显式映射，而不是猜。

其他缺口：

- **过渡**：`AnimationStateData` 默认 mix = 0，`SetAnimation` 是硬切；没有 `SetMix` 封装。
- **事件**：没有订阅 `AnimationState.Event`；交互/音效/特效触发需要它。
- **多 track**：只操作 track 0；如果要做表情/道具叠加，需要多 track。
- **状态机**：没有“待机 → 走动 → 坐下 → 睡觉 → 交互”的状态与优先级。
- **皮肤**：`Skeleton.SetSkin` 没有封装；如果素材按 skin 组织（而不是每个皮肤一套 `.skel`），需要它，并且切换后要重算 bounds、重放 setup pose。
- **动画名映射**：`Default` 是 idle，`Move` 是走，`Sit`/`Sleep` 是家具状态；需要一份 manifest。

### 6.3 场景/拼接层

这是最大的缺口。当前 `SkeletonRenderer.Draw`（`:98`）的签名是：

```csharp
public void Draw(SKCanvas canvas, int width, int height)
```

它内部会：

1. `canvas.Clear(Background)`；
2. `UpdateFit(width, height)` 把模型铺满画布并底部对齐；
3. 用画布尺寸算屏幕坐标。

这意味着：

- **不能把两个小人画到同一张画布**：第二个会把第一个清掉；
- **不能精确摆位**：每个模型都按自己的 setup 包围盒缩放/居中，比例和脚底位置不统一；
- **不能做房间**：没有相机、没有地板锚点、没有 y-sort、没有家具/阴影/前景层；
- **不能透明叠加**：`SpineView` 是 `Opaque`，`Background` 会清屏。

“拼接”如果指：

1. **多个小人 + 家具 + 背景拼成一个基建房间**：需要新增 `BaseScene`/`BaseCharacter` 层，当前代码没有；
2. **把多个 skeleton 的部件拼成一个角色**：当前一个 `SkeletonRenderer` 只对应一个 `SkeletonData`，没有跨 skeleton 的骨骼/插槽合并；要么在 Spine Editor 里合并工程，要么在场景层用多个 skeleton 对齐渲染；
3. **在同一个 skeleton 内换附件/皮肤**：底层 `Skeleton` 暴露了，理论上可以 `SetAttachment`/`SetSkin`，但没有封装、没有 bounds 重算、没有 UI/清单。

### 6.4 渲染完整性

- **ClippingAttachment 未接**：运行时里有 `SkeletonClipping`，但 `Draw` 只处理 Region/Mesh；一旦素材用遮罩，会画穿。舟游部分角色/头发/服装可能用 clipping，属于“遇到就明显”的问题。
- **颜色栈不完整**：只乘了 `slot.R/G/B/A`；没有 `Skeleton.R/G/B/A`，也没有 `RegionAttachment`/`MeshAttachment` 的 `R/G/B/A`。全局淡出、闪白、附件 tint 会不对。
- **Blend 近似**：`Multiply`/`Screen` 用 Skia 的标准混合，和 Spine 的 GL 混合在边缘 alpha 上不完全等价；普通 Normal/Additive 问题不大。
- **命中测试**：运行时带 `SkeletonBounds`，但没用；点击小人/家具交互需要它。
- **Bounds 过期**：`ComputeBounds` 只在构造时基于 setup pose 算一次；换 skin、动态加附件后不会更新，可能裁掉武器/特效。
- **Affine**：网格错位、忽略 tint，仅适合对比。

### 6.5 性能

单模型（一个 chibi、30fps、400×520）完全没问题。多角色房间要关注：

- `SpineView.Render` 每帧：`SKSurface.Create` → `Snapshot` → `SKBitmap.FromImage` → GDI `Bitmap` → 逐行 `Marshal.Copy`，至少 2–3 次全画布拷贝；
- `DrawSlot` 每个附件 new `SKVertices` + new `ushort[]`；20 个小人 × 30 附件 = 600 个/帧；
- `SKShader.CreateBitmap` 每帧每 renderer 新建一次；可以按贴图页缓存；
- 每个模型持有自己的 `SKBitmap`；20 个 1024×1024 图集约 80MB，2048×2048 约 320MB，需要纹理缓存/共享/压缩策略；
- CPU 光栅 + GDI 回读在 1080p/60fps 下会成为瓶颈；`SKControl` 或 GPU 后端可解。

### 6.6 工程化

- 无测试；不过 `SpineRender` CLI 很适合做 golden image 回归。
- 无接口/DI；核心类是 `sealed`，扩展要改源码；代码小，改起来不难。
- 无素材清单/版本校验/错误上报；加载失败直接抛异常。
- 非线程安全；多线程加载/渲染要自己保证。
- README 的“已知限制”很诚实，已经列出 clipping、单页、颜色栈、Affine 的问题。

---

## 7. 如果继续用：改造路线

### Phase 1：把“画一个模型”变成“画到任意画布”

目标：两个 skeleton 能画到同一张 `SKCanvas`，位置/缩放由调用方决定。

- 新增 `Draw(SKCanvas canvas, in SKMatrix modelToCanvas, bool clear = false)`；
- 把 `UpdateFit`/`Background`/`Clear` 从 core 移到 `SpineView` 或一个 `FitHelper`；
- 保留现有 `Draw(canvas, width, height)` 作为兼容包装（内部构造 fit 矩阵）；
- 统一用 Spine 世界坐标（Y-up），宿主用 `canvas.Translate/Scale` 做 Y 翻转；
- 暴露 `SetupBounds`/`FootAnchor`（脚底锚点），供场景摆位。

### Phase 2：补齐渲染完整性

- **Clipping**：在 `Draw` 循环里接 `SkeletonClipping`；遇到 `ClippingAttachment` 调 `ClipStart`，后续附件用 `ClipTriangles` 输出的顶点/UV/索引，`ClipEnd` 收尾。
- **颜色栈**：`tint = Skeleton.RGBA * Slot.RGBA * Attachment.RGBA`；用 `Skeleton.A` 做全局淡出。
- **多页图集**：`SpineModel` 持有 `Dictionary<pageName, SKBitmap>`；`SkiaTextureLoader.Load` 按 `page.name` 取图；`Draw` 按 `atlasRegion.page` 选 shader，UV 用 `page.width/height`。
- **采样/过滤**：按 `AtlasPage.minFilter/magFilter` 设置采样质量；PMA 素材加选项。
- **Bounds**：暴露 `RecomputeBounds()`；切 skin 后调用；或改用 `SkeletonData.Width/Height` 作为取景参考。
- **皮肤/事件/命中**：封装 `SetSkin`、`AnimationState.Event`、`SkeletonBounds.ContainsPoint`。

### Phase 3：场景层（“拼接”）

新增（不要塞进 `SkeletonRenderer`）：

```csharp
sealed class BaseCharacter
{
    SpineInstance Instance;
    float X, FloorY;     // 地板坐标
    float Scale;         // 统一世界单位 → 像素
    int SortY;           // y-sort
    string State;        // Idle/Move/Sit/Sleep/Interact
}

sealed class BaseScene
{
    List<BaseCharacter> Characters;
    void Update(float dt);
    void Draw(SKCanvas canvas);  // 背景 → 阴影 → y-sort 角色 → 前景 → UI
}
```

关键点：

- **统一比例**：不要每个模型 0.92 fit；用 `targetHeightPx / setupBounds.Height` 或素材清单里的 scale，保证不同角色一样高。
- **脚底锚点**：用 setup bounds 的 `minY` 或骨架根节点定义锚点，按地板 y 摆位。
- **y-sort**：按脚底/家具接触点排序，不是简单按模型中心。
- **透明/预乘**：一个场景一张 `SKSurface`；最后一次性 blit；透明背景时用 `Format32bppPArgb` 或先 unpremultiply。
- **视口/裁剪**：只画可见角色；房间背景可预渲染成 `SKPicture`/`SKImage`。

### Phase 4：素材与产品化

- **Asset manifest**：`charId → { skel, atlas, textures[], defaultScale, footAnchor, animations, skins }`。
- **解包管线**：AB → 散装文件；版本校验 3.8.99；多页/贴图命名。
- **动画状态机**：`Default/Interact/Move/Relax/Sit/Sleep` 的优先级、过渡 mix、循环、事件。
- **性能**：复用 `SKSurface`、缓存 shader/image、池化顶点数组、`SKControl`/GPU、静态层预渲染。
- **测试**：golden image（sample + 若干合法素材）、clipping/multipage/rotate/pma 的合成用例、DPI/暂停/恢复/释放。
- **许可**：Spine runtime 授权、素材版权、分发提示。

---

## 8. 代码级问题清单

### 高优先级

| 位置 | 问题 | 影响 | 建议 |
|---|---|---|---|
| `SkeletonRenderer.cs:102` | `Draw` 内 `canvas.Clear(Background)` | 无法多角色/多图层合成 | 加 `clear` 参数，默认 false |
| `SkeletonRenderer.cs:105` | `UpdateFit` 每帧按画布自动铺满 | 多角色比例/位置不可控 | 把 fit 移出 core，改世界矩阵 |
| `SkeletonRenderer.cs:108` | shader 永远绑 `Model.Texture` | 多页图集错 | 按 `atlasRegion.page` 选图 |
| `SkiaTextureLoader.cs:16` | 所有 page 返回同一 bitmap | 多页图集错 | 按 `page.name` 查表 |
| `SkeletonRenderer.cs:112` | 只处理 Region/Mesh | clipping 画穿 | 接 `SkeletonClipping` |
| `SkeletonRenderer.cs:204` | `Tint` 只乘 slot | skeleton/attachment tint 丢失 | 乘完整颜色栈 |
| `SkeletonRenderer.cs:296` | 只认 idle/待机 | 舟游 `Default` 可能播错 | 显式动画映射 |
| `SkeletonRenderer.cs:235` | 每模型 0.92 fit | 角色比例不统一 | 统一世界单位 + 锚点 |
| `SpineView.cs:58` | `Paused` 只停 Timer，不停 `_clock` | 恢复时 dt 被 clamp 到 0.25s，动画跳 | 暂停时停表并重置 `_lastTicks` |
| `SpineView.cs:172` | Surface 是 `Premul`；`:201` GDI 用 `Format32bppArgb` | 透明合成时暗边 | 用 `Format32bppPArgb` 或 unpremultiply |

### 中优先级

| 位置 | 问题 | 建议 |
|---|---|---|
| `SpineModel.cs:79` | `FromStreams` 永远按二进制解析，JSON 流会失败 | 加 `isJson` 参数或按首字节 `{` 判断 |
| `SkeletonRenderer.cs:78` | 只操作 track 0，无 mix | 加 `SetAnimation(track, name, loop, mix)` |
| `SkeletonRenderer.cs:88` | dt 强制 clamp 0.25s | 离线渲染/低 fps 会慢；加 `clamp` 选项 |
| `SkeletonRenderer.cs:247` | setup bounds 不随 skin/动态附件更新 | 暴露 `RecomputeBounds()` |
| `SkeletonRenderer.cs:161` | 每附件 new `ushort[]` + `SKVertices` | 池化/按 vertexCount 精确长度 |
| `SkeletonRenderer.cs:108` | 每帧 new shader | 按贴图页缓存 |
| `SkeletonRenderer.cs:51` | 构造中 `_image` 先创建，后续抛异常会泄漏 | try/catch 释放 |
| `SkeletonRenderer.cs:172` | Affine 网格错位/忽略 tint | 删除或标为 legacy |
| `SpineView.cs:167` | 每帧 Surface+Snapshot+SKBitmap+GDI 拷贝 | 复用 surface/直接 `ReadPixels`/`SKControl` |
| `SpineView.cs:192` | `DrawToBitmap` 快照按逻辑尺寸 | 高 DPI 截图用像素尺寸 |
| `SpineView.cs:124` | `Unload` 后没有 `Invalidate` | 残留旧画面，补一行 |
| `SpineView.cs:91` | `Load` 无条件启动 Timer | 尊重 `Paused` 状态 |
| `SpineView.cs:79` | `Mode`/`AnimationSpeed` 在 Load 前设置会丢 | 缓存到字段，Load 时应用 |

### 低优先级

| 位置 | 问题 |
|---|---|
| `samples/SpineBoyDemo/Program.cs:124` | `_lastFrame` 从不更新，FPS 是“启动以来平均”而非实时 |
| `samples/SpineBoyDemo/Program.cs:136` | 打开对话框只过滤 `.skel`，但 README 说支持 `.json` |
| `samples/SpineBoyDemo/Program.cs:120` | 拖拽只接受 `.skel` |
| `tools/SpineRender/Program.cs:91` | `File.OpenWrite` 不截断，覆盖更小文件时可能留尾 |
| `SkeletonRenderer.cs:92` | `--fps 1` 时 dt=1 被 clamp 到 0.25，动画变慢 |
| `SpineView.cs:35` | 固定 33ms；要 60fps 可配 |
| `SkeletonRenderer.cs:161` | 顶点数组按容量 256 传入，未按 vertexCount 裁剪（性能） |

---

## 9. 验证记录

本次评估做了以下实际验证（不修改仓库源码）：

1. 用仓库内已编译的 `SpineRender` 渲染 `samples/assets/sample/sample.json` 3 帧（Triangles）和 1 帧（Affine），输出正常；两种模式的人物包围盒基本一致。
2. 临时复制 sample 并加了一个 MeshAttachment（2×2 网格，UV 指向 `head`），Triangles 路径正常渲染，说明 Region/Mesh 两条路径都能工作。
3. 用 SkiaSharp 小测试确认：`SKSurface`（`Rgba8888/Premul`）→ `surface.Snapshot()` 后 `SKBitmap.FromImage` 返回 `Bgra8888/Premul`，所以 `ToGdiBitmap` 的 BGRA 通道顺序是对的；但 `Format32bppArgb` 是 straight alpha，预乘像素在透明合成时会偏暗。
4. 从源码构建未在本次沙箱内完成（NuGet 用户配置读取/编译器命名管道被沙箱拒绝），因此结论基于代码阅读 + 仓库内已编译产物的运行验证；这不影响对渲染逻辑的判断。

---

## 10. 许可与合规

- `runtime/spine-csharp-3.8/`：Spine Runtimes License Agreement，要求每个用户自行获得 Spine Editor 授权；再分发需带许可文本。见 `THIRD-PARTY-NOTICES.md`。
- 舟游 `.skel/.atlas/.png`：版权归鹰角网络，不建议提交/分发；个人研究/本地工具另说。
- 本仓库自有代码：MIT。
- 如果要做商业/公开产品，先确认 Spine runtime 授权路径；这不是技术问题，但会决定能不能发布。

---

## 11. 最终建议

### 如果目标是“模型查看器 / 素材验证 / 序列帧导出”

**直接复用**，优先级：

1. 用 `SpineRender` 做 golden image；
2. 修 `FromStreams` 的 JSON、`Paused` 时钟、GDI 预乘；
3. 补 clipping 和多页图集；
4. `Affine` 可以删。

### 如果目标是“基建小人房间 / 多角色拼接”

**不要试图扩展 `SpineView`**。把它当预览控件，另写场景层：

1. Phase 1：`Draw(canvas, matrix, clear:false)`，两个 skeleton 同画布；
2. Phase 2：clipping + 颜色栈 + 多页 + 动画映射；
3. Phase 3：`BaseScene`/`BaseCharacter`，统一比例、脚底锚点、y-sort；
4. Phase 4：素材清单/解包、状态机、交互、性能、测试。

### 如果目标是“把多个 skeleton 的部件拼成一个角色”

**当前架构不支持骨骼级拼接**。可选：

- 在 Spine Editor 里合并工程，导出一个 `.skel`（最稳）；
- 或在场景层把多个 skeleton 按同一套骨骼坐标对齐渲染（适合“身体 + 武器 + 特效”这种松耦合拼接）；
- 不要指望在运行时把两个 `SkeletonData` 的骨骼/插槽合并——Spine 3.8 没有这个 API，自己写合并器成本高且容易破坏动画索引。

### 一句话决策

> 这个仓库值得留：它是“Spine 3.8 在 SkiaSharp 上怎么画对”的一个可靠参考实现，也是现成的 CLI 验证工具。
> 但它不是“基建小人系统”。要复用到舟游基建，**渲染内核大约能留 70%；场景、素材管线、动画状态机这些“产品层”要另写，工作量也大约占七成**。
