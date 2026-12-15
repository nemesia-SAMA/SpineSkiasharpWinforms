# spin拆分式纹理渲染器（提取版）原理分析与可复用性评估

> 评估对象：`spine-skia-winforms` 仓库（Spine 3.8 + SkiaSharp + WinForms 的提取版）。
> 评估目标：判断它能否作为“明日方舟基建小人”（及相关内容实现）的渲染/拼接基础，以及需要补哪些层。
> 结论先行：**它是一个干净的“Spine 3.8 → SkiaSharp 单模型渲染内核”，不是基建场景渲染器。**
> 作为内核复用价值高（约 70%）；作为“基建小人拼接/房间场景”只能算 30–40% 的起点，缺口主要在场景层、素材适配和动画状态机，而不在骨骼/网格绘制。

> **更新（2026-12-14）**：`Draw` 已按嵌入需求重构：默认不清屏、不自动取景，新增
> `Draw(canvas, modelToCanvas, options)`、`SetupBounds` / `FootAnchor`、`SpineFitOptions`。
> 下文第 1–11 节保留为重构前的评估，第 13 节记录本次变更；部分行号已随重构变化。
> 同日第二轮又拆分了共享 `SpineAsset` 与每实例 `SpineInstance`（含逐页 Shader 缓存、引用计数和
> 多页图集），详见第 14 节；Java/JDK 互操作约束也记录在该节。
> 同日第三轮把 WinForms 宿主改为 `SKControl`，core 补上 clipping/颜色栈/PMA/事件/skin 和合成测试，
> 详见第 15 节。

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
| `SpineView.cs:172` | Surface 是 `Premul`；`ToGdiBitmap` 的 GDI 位图用 `Format32bppArgb`（`:218`） | 透明合成时暗边 | 用 `Format32bppPArgb` 或 unpremultiply |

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

---

## 12. 附录：R/B（红/蓝）通道对调检查

> 以下按“红色通道和蓝色通道被交换”理解；如果你说的是两个名为 R、B 的模型文件互换，见 12.7。

### 12.1 结论

**当前版本的主渲染路径不会对调 R/B。** 我用纯红/纯蓝像素分别走了：

- `SKSurface(Rgba8888)` → `Snapshot` → `SKBitmap.FromImage` → GDI `Bitmap` → `GetPixel`；
- `SKBitmap` → `SKShader` → `SKSurface` → GDI；
- `SKBitmap` → `SKImage` → `DrawImage` → GDI（Affine 路径）；
- `SKSurface` → PNG `Encode` → `Decode`；
- 仓库自带 sample 的 Triangles/Affine 输出。

结果都是左红右蓝，sample 的蓝色外套仍然是蓝色。

但在检查中发现 `SpineView.ToGdiBitmap` 原来有一个**未检查的颜色类型假设**：它把 `SKBitmap` 的原始字节直接拷进 GDI `Format32bppArgb`，只有源为 `Bgra8888` 时才正确。当前依赖（SkiaSharp 2.88.8 / Windows）下 `SKBitmap.FromImage` 实测返回 `Bgra8888`，所以曾经是对的；换 SkiaSharp 版本/后端/平台，或直接读 `Rgba8888` 的 surface/`PeekPixels`，原项目的 R/B 对调就会复现。

**已加防御性处理**：`SpineView.ToGdiBitmap` 现在先把非 `Bgra8888` 的源 `Copy` 成 `Bgra8888`，再拷贝到 GDI。当前路径不触发转换，行为不变；未来若源变成 `Rgba8888`，会自动纠正。该修改已通过单独编译验证，并用模拟 `Rgba8888` 输入验证。

### 12.2 逐路径检查

| 路径 | 位置 | 检查结果 | 说明 |
|---|---|---|---|
| 纹理解码 | `SpineModel.cs:49` / `:75` | 正确 | `SKBitmap.Decode` 在 Windows 上返回 `Bgra8888/Premul`（实测）；shader 按 bitmap 自带的 ColorType 采样 |
| Triangles | `SkeletonRenderer.cs:108` / `:165` | 正确 | `SKShader` + `SKVertices` 的顶点色是 `SKColor(R,G,B,A)` 顺序 |
| Affine | `SkeletonRenderer.cs:199` | 正确 | `SKImage` + `DrawImage`，由 Skia 处理颜色类型 |
| PNG 导出 | `SpineRender/Program.cs:84` | 正确 | `SKSurface` → `Snapshot` → `Encode(Png)`；纯红/纯蓝 roundtrip 正确 |
| WinForms GDI | `SpineView.cs:172` / `:177` / `:198` | 当前正确，已加防御 | 源 `SKBitmap` 经 `FromImage` 为 `Bgra8888`；GDI `Format32bppArgb` 在小端 Windows 上按 B,G,R,A 解释 |
| 颜色输入 | `SkeletonRenderer.cs:204`、`SpineView.cs:250`、`SpineRender/Program.cs:53` | 正确 | `SKColor(r,g,b,a)` 和 `--bg` 都是 R,G,B 顺序 |

### 12.3 实测记录

纯红/纯蓝测试输出：

```text
FromImage: Bgra8888 Premul
surface: left RGB=(255,0,0) right RGB=(0,0,255)
shader: left RGB=(255,0,0) right RGB=(0,0,255)
drawimage: left RGB=(255,0,0) right RGB=(0,0,255)
Decoded PNG: Bgra8888 Premul
PNG roundtrip: left RGB=(255,0,0) right RGB=(0,0,255) type=Bgra8888
Rgba input after guard: left RGB=(255,0,0) right RGB=(0,0,255)
```

其中最后一行是人为构造 `SKColorType.Rgba8888` 的 `SKBitmap`，走过新的 `ToGdiBitmap` 防御逻辑后的结果。

### 12.4 原项目 R/B 对调的常见根因

按可能性排序：

1. **把 `Rgba8888` 的 surface/bitmap 原始字节直接当 BGRA 拷给 GDI**。这是最典型的：`SKSurface` 用 `Rgba8888` 创建，然后 `PeekPixels`/`GetPixels` 直接 `Marshal.Copy` 到 `Format32bppArgb`，R/B 必然互换。
2. **`SKBitmap` 用 `SKColorType.Rgba8888` 创建后直接取 `GetPixels()` 写 BMP/raw buffer**。BMP 默认是 BGR(A) 顺序；如果按 RGBA 写，红蓝反。
3. **纹理导出/解包阶段通道顺序错了**。例如从 `GL_RGBA`/`GL_BGRA`、DDS/ETC/ASTC 转成 PNG 时把通道写反；这种情况下 PNG 在图片查看器里本身就是反的，与这个渲染器无关。
4. **SkiaSharp 版本差异**。如果某个版本的 `SKBitmap.FromImage` 保留 `Rgba8888`，而 `ToGdiBitmap` 仍按 BGRA 原样拷贝，就会对调；这正是本次加防御的原因。
5. **把 `Format32bppArgb`/`Format32bppPArgb`/`Format24bppRgb` 与源颜色序混用**，或用了错误的 `SKColorType` 构造 `SKBitmap`。

这份提取版走的是 `SKBitmap.FromImage`，在当前 Windows 依赖上会归一化成 `Bgra8888`，所以现在不复现原项目的现象；但这属于“当前组合下恰好正确”，不是原代码从原理上免疫。

### 12.5 自检步骤

如果你在某个路径上仍看到 R/B 对调，按下面顺序定位：

1. **看纹理**：用图片查看器打开 `.png`。如果本身就反了 → 解包/导出问题，修素材，不修渲染器。
2. **跑 `SpineRender`**：输出 PNG 用图片查看器看。如果正确 → 纹理/解码/shader/编码这条链没问题，问题在宿主回读或下游。
3. **跑 `SpineView`**：如果只有 WinForms 控件反了 → 查 `ToGdiBitmap`；在方法里打印 `skBitmap.ColorType`/`AlphaType`，预期 `Bgra8888/Premul`。
4. **纯红/纯蓝测试**：最好用一个 2×1 的红色/蓝色纹理或模型，避免被皮肤色/光照干扰。
5. **确认 SkiaSharp 版本**：本仓库锁定 2.88.8；如果升级到 3.x，重新跑一遍上述测试。

### 12.6 已做的防御性修改

`SpineView.cs:198` 的 `ToGdiBitmap` 原来直接使用传入的 `SKBitmap`；现在：

```csharp
SKBitmap source = skBitmap;
SKBitmap converted = null;

try
{
    if (source.ColorType != SKColorType.Bgra8888)
    {
        converted = source.Copy(SKColorType.Bgra8888);
        if (converted == null)
            throw new InvalidOperationException($"无法把 {source.ColorType} 转换为 Bgra8888");
        source = converted;
    }

    // 后续行拷贝统一使用 source，而不是 skBitmap
    ...
}
finally
{
    converted?.Dispose();
}
```

当前路径（`FromImage` 返回 `Bgra8888`）不会触发转换；如果以后源变成 `Rgba8888`，会先转换，避免红蓝对调。

仍建议后续单独处理**预乘 alpha**：`SKBitmap.FromImage` 返回的是 `Premul`，而 GDI `Format32bppArgb` 是 straight alpha；不透明背景目前没问题，透明合成时有暗边。这个不是 R/B 对调，但属于同一层“像素格式语义”问题。

### 12.7 如果你指的是 R/B 两个模型文件

这个仓库没有“选择 R 模型或 B 模型”的逻辑：`SpineView` 一次只加载一个 `SpineModel`，`SkeletonRenderer` 也只持有一个 `SkeletonData`；多个 `SkeletonRenderer` 是互相独立的。若两个模型文件在业务层互换，应检查调用方的素材清单/路径/场景实例顺序，而不是这个渲染器。重构后的 `Draw(canvas, matrix)` 不再清屏，可以先后画多个模型；旧版 `Draw(width,height)` 仍然只负责单个模型的取景，没有场景层。

### 12.8 最终结论

- **此版本当前不会 R/B 对调**，已用纯红/纯蓝覆盖 core、shader、Affine、PNG、GDI 五条路径实测。
- **原项目的根因大概率在 GDI/原始像素回读边界**（RGBA vs BGRA），而不是 Spine 顶点或 Skia 贴图采样。
- **提取版的潜在风险已修**：`ToGdiBitmap` 现在显式归一化到 `Bgra8888`，不再依赖 `SKBitmap.FromImage` 的当前行为。

---

## 13. 更新：按嵌入需求重构 Draw API（2026-12-14）

这一节记录对“第 4/5/7 节缺口”中 `Draw` 取景/清屏问题的处理。重构后，核心不再是“自动铺满一个控件”的查看器，而是可以由场景调用的绘制单元。

### 13.1 新 API

- **核心绘制**：
  ```csharp
  renderer.Draw(SKCanvas canvas, SKMatrix modelToCanvas, SpineDrawOptions options = null);
  ```
  - 完全由 `modelToCanvas` 决定位置/缩放；
  - 默认不清屏、不自动取景；
  - 需要时通过 `new SpineDrawOptions { Clear = true, ClearColor = ... }` 让 core 清屏；
  - 顶点在 Spine 世界坐标中提交，矩阵通过 `canvas.Concat(ref modelToCanvas)` 应用。

- **旧签名兼容包装**：
  ```csharp
  renderer.Draw(canvas, width, height);             // 用 FitOptions 生成矩阵，不默认清屏
  renderer.Draw(canvas, width, height, fitOptions);  // 临时指定取景参数
  ```
  旧 `Draw(width,height)` 默认参数保持 0.92 缩放、水平居中、底部 4% 留白；但**不再清屏**，旧调用方需要自己在宿主清屏。

- **取景参数**：`SpineFitOptions`
  - `FitScale`（默认 0.92）
  - `Border`（四边按像素内缩，默认 0）
  - `HorizontalAlignment` / `CenterHorizontally`（默认居中）
  - `VerticalAlignment`（默认 End/底部）
  - `BottomMargin`（默认 0.04）
  - `PreserveAspectRatio`（默认 true）
  - 通过 `renderer.CreateFitMatrix(width, height, options)` 生成矩阵；`SpineView` 也暴露同样的 `FitOptions`。

- **清屏/背景参数**：
  - `SpineDrawOptions.Clear` / `ClearColor`；
  - `SkeletonRenderer` 不再持有 `Background`（由宿主或 `ClearColor` 负责）；
  - `SpineView.BackgroundColor` 保留，由宿主在 `Render` 中显式清屏；
  - CLI `SpineRender` 继续用 `--bg` 并在宿主清屏。

- **场景对齐信息**：
  - `renderer.SetupBounds`（`SKRect`，setup pose，Spine 世界坐标 Y 向上）；
  - `renderer.FootAnchor`（默认 = setup bounds 的底边中点，可覆盖）；
  - `renderer.RecomputeSetupBounds()`（换 skin 或补附件后重算，不改变当前动画姿态）。

- **WinForms 外观**：
  - `SpineView.FitOptions`（缩放/居中/留白/取景边框）；
  - `SpineView.BorderColor` / `BorderWidth`（控件最外层可视边框，默认不画）；
  - `SpineView.BackgroundColor`（宿主清屏色）。

### 13.2 行为变化/兼容性

- 旧 `Draw(canvas, width, height)` 仍可编译运行，但**不再默认清屏**；之前依赖它清屏的调用方需要加 `canvas.Clear(...)` 或传 `SpineDrawOptions.Clear = true`。
- `SkeletonRenderer.Background` 已移除；背景由宿主或 `ClearColor` 管理。
- `SkeletonRenderer.Create(..., fitScale)` 保留，`fitScale` 写入 `FitOptions.FitScale`。
- 旧 `Draw` 的填充规则、0.92 缩放、居中、底部 4% 留白由 `SpineFitOptions` 默认值复现；在默认参数下，示例模型的输出与重构前**逐像素一致**（见 13.3）。
- 这次只解决了“清屏/取景被锁死”的问题；clipping、颜色栈、多页图集、动画状态机等缺口仍在。

### 13.3 验证

- 用重构后的 core + `CreateFitMatrix` 默认参数渲染 sample，输出 PNG 的 SHA-256 与重构前样例逐字节一致。
- 统一编译后的 API 测试覆盖：
  - 旧 `Draw(width,height)` 不会清掉画布已有红色背景；
  - 旧包装与显式 `CreateFitMatrix` 输出完全一致；
  - `SpineDrawOptions.Clear=true` 用指定颜色清屏；
  - 自定义 `SKMatrix`（平移）改变位置；
  - `FitScale=0.5` 改变输出；
  - `RecomputeSetupBounds()` 结果稳定。
- CLI 新增 `--fit-scale` / `--margin` / `--border` / `--halign` / `--valign`，已运行验证。
- 示例模型 setup bounds 实测为 `SKRect(-79.58, -52, 74.67, 264)`（Y 向上），`FootAnchor` 为 `(-2.45, -52)`；这些值来自 setup pose 的 Region/Mesh 顶点，不是屏幕坐标。

---

## 14. 第二轮重构：共享 SpineAsset + 每实例 SpineInstance（2026-12-14）

这一轮解决的是“20 个小人各持一份 1024² 贴图/每帧重建 Shader”的嵌入场景问题。

### 14.1 新结构

```text
SpineAssetCache
  └─ SpineAsset（共享、只读）
       ├─ SkeletonData / Atlas / 多页 Pages
       ├─ 每页 SKBitmap + SKImage + SKShader 缓存
       ├─ SetupBounds / FootAnchor
       ├─ SpineInstance（实例 1）
       └─ SpineInstance（实例 2）
```

新增文件：

- `src/SpineSkia/SpineAsset.cs`：`ISpineAsset`、`SpineAsset`、多页加载、引用计数、逐页 Shader 缓存。
- `src/SpineSkia/SpineInstance.cs`：`ISpineInstance`、`SpineInstance`，每实例独立状态与绘制。
- `src/SpineSkia/SpineAssetCache.cs`：线程安全的 key→资产缓存。
- `src/SpineSkia/SpineTexturePage.cs`：单页贴图页的 `SKBitmap`/`SKImage`/`SKShader` 缓存对象。
- `src/SpineSkia/SpineSetupBounds.cs`：共享的 setup bounds/anchor 计算。
- 删除旧的 `SkiaTextureLoader.cs`（单张 bitmap 的加载器）；兼容入口 `SkeletonRenderer` 仍保留。

### 14.2 职责边界

| 类型 | 共享/每实例 | 内容 | 释放 |
|---|---|---|---|
| `SpineAsset` | 每角色/皮肤共享 | `SkeletonData`、`Atlas`、`Pages`、`SetupBounds`、`FootAnchor`、逐页 Shader/Image | 引用计数归零时释放贴图/Shader/Image |
| `SpineInstance` | 每实例独立 | `Skeleton`、`AnimationState`、`AnimationStateData`、颜色、顶点缓冲、`SkeletonBounds`、本文实例的 `SKPaint` | `Dispose` 只释放实例态并 `Release` 资产引用 |
| `SpineAssetCache` | 进程/场景共享 | key→资产；缓存持有 1 个资产引用 | `Remove`/`Clear`/`Dispose` 释放缓存引用 |

关键点：

- **Shader 每页只创建一次**：`SpineTexturePage` 在资产加载时创建 `SKShader`/`SKImage`；实例绘制只把共享 `Shader` 赋给实例自己的 `SKPaint`，不再每帧 `SKShader.CreateBitmap`。
- **多页图集**：`SpineAsset.FromFiles` 用捕获到的 `AtlasPage` 列表为每页加载 PNG、建立 Shader；实例按 `atlasRegion.page` 选择对应页，UV 使用该页实际尺寸。
- **独立实例状态**：两个 `SpineInstance` 共享同一个 `SpineAsset`，但各自的 Skeleton/AnimationState/slot 颜色/动画混合互不影响；测试中同一动画推进不同 dt，骨骼世界坐标不同，修改一个实例的 slot 颜色不影响另一个。
- **生命周期**：`SpineAsset` 初始 1 个 owner 引用；`SpineInstance` 构造时 `AddRef`；`Dispose` 时 `Release`。缓存托管时把 owner 引用交给缓存，实例自己持有额外引用；即使缓存已 Remove，只要还有实例存活，资产内贴图和 Shader 不会被释放。
- **接口/扩展**：`ISpineAsset`、`ISpineInstance`、`SpineAssetCache` 均非 sealed；`SpineAsset`/`SpineInstance` 的关键方法为 virtual，另有虚 `DisposeResources()`；宿主的诊断/装饰包装可以直接继承。`SpineView` 也已取消 sealed。
- **兼容包装**：`SkeletonRenderer.Create(SpineModel)` 仍存在，内部通过 `SpineAsset.FromModel`（会复制单页贴图）+ `SpineInstance` 实现，保留旧 API 但不适合多实例共享；新代码直接用 `SpineAsset` + `SpineInstance`。
- **WinForms 共享入口**：`SpineView.Load(SpineAsset, animation)` 可以接收缓存里的共享资产；视图只持有引用，不接管所有权。

### 14.3 动画/命中 API

`SpineInstance` 提供：

```csharp
void Update(float deltaSeconds);
void SetAnimation(int track, string name, bool loop, float mix);
void SetAnimation(string name);
void SetMix(string fromName, string toName, float duration);
string GetCurrentAnimationName(int track);
void UpdateBounds();
bool HitTest(float x, float y);   // Spine 模型世界坐标；SkeletonBounds
void Draw(SKCanvas canvas, SKMatrix modelToCanvas, SpineDrawOptions options = null);
void Draw(SKCanvas canvas, SKMatrix modelToCanvas);
```

`SpineInstance.Bounds` 是 Spine 的 `SkeletonBounds`；`HitTest` 会先 `Bounds.Update(Skeleton, true)` 再检查
`BoundingBoxAttachment`。没有 bounding box 的素材（例如示例 sample）命中结果为 false，需要按素材或
`SetupBounds` 自己在场景层做命中。

### 14.4 Java/JDK 联合调用

- 核心项目仍只依赖 .NET + SkiaSharp，不含 WinForms；Java 侧应调用 `SpineSkia` 的公开类型，而不是 `SpineSkia.WinForms`。
- 公开签名已经避免 `in`/`ref`/`Span`；`SKMatrix` 按值传递。添加了字符串/整数/float 友好访问器：
  `FromFiles` 重载、`PageCount`、`GetPageNames()`、`GetPageBitmap(string)`、`AnimationCount`、`GetAnimationName(int)`、
  `SpineInstance.SetAnimation(int,string,bool,float)`、`Update(float)`、`HitTest(float,float)`、`Dispose()`。
- 若走 JNI/JNA/NativeAOT，**不应把 `SKCanvas`/`SKBitmap` 直接跨 JNI 传递**；建议在 C# 侧加一层
  string/int/float → `byte[]`（PNG）的 facade。若走 IKVM/JNBridge/jni4net 这类托管桥，还需确认
  `libSkiaSharp` 能在目标进程加载。具体桥接方式尚未确定，因此本仓库暂不引入 Java 绑定工程。
- 向用户确认：Java 侧用的是 JNI、JNA/NativeAOT、IKVM、jni4net/JNBridge 还是进程/RPC？
  这决定后续 facade 的签名和是否需要 native 导出。

### 14.5 验证

- `dotnet build SpineSkia.WinForms.sln -c Release`：**0 警告、0 错误**。
- 示例模型经兼容 `SkeletonRenderer` 渲染，默认 fit 参数下 PNG 的 SHA-256 为
  `C83F9645…41531`，与重构前逐字节一致（加入 AtlasPage 采样过滤后更新为 `7E5F4737…994C`，见 15.4）。
- API 测试：
  - 两个实例共享同一资产，同一动画不同 dt 后 `head.WorldY` 不同；
  - 修改实例 1 的 slot 颜色不影响实例 2；
  - 绘制前后页面 `SKShader` 引用不变（缓存生效）；
  - 实例 dispose + owner dispose 后，只要还有实例存活资产不释放；最后一个实例释放后资产 `IsDisposed=true`；
  - `SpineAssetCache` Remove 后实例仍能存活，实例释放后资产才释放；
  - 旧 `SkeletonRenderer.Create(SpineModel)` 仍可工作。
- 多页图集测试：构造两页 atlas，page1 保留原图、page2 为红色 alpha 掩码；`PageCount=2`，输出中红色像素
  17458 个，证明 `arm`/`leg`/`sword` 使用了 page2 的贴图与 Shader。
- WinForms 无窗口路径验证：`SpineView` 加载、`RenderNow`、背景清屏正常。
- Java 互操作：本次只做 API 兼容性约束与文档，不包含实际 JNI/JDK 绑定。

---

## 15. 第三轮：嵌入式宿主边界与渲染完整性（2026-12-14）

这一轮把“渲染组件”和“宿主职责”真正拆开，并补齐 clipping、颜色栈、PMA、skin/event 与合成测试。

### 15.1 边界

| 职责 | 归属 | 实现 |
|---|---|---|
| 单 skeleton 加载/实例化 | core | `SpineAsset` / `SpineAssetCache` / `SpineInstance` |
| 姿态推进、动画 track/mix/loop/event | core | `SpineInstance.Update` / `SetAnimation` / `AnimationEvent` / `DrainEvents` |
| 顶点、clipping、颜色栈、多页、混合 | core | `SpineInstance.Draw` / `SpineTexturePage` |
| 给定 `SKCanvas` + 矩阵绘制 | core | `SpineInstance.Draw(canvas, modelToCanvas, options)` |
| bounds、脚底锚点、命中测试 | core | `SetupBounds` / `FootAnchor` / `Bounds` / `HitTest` |
| 清屏、背景、自动 fit、边框 | 宿主 | `SpineView` 的属性与 `CreateFitMatrix`；core 默认不做 |
| 多小人编排、y-sort、相机、图层、房间/家具 | 场景层/宿主 | 不在 core |
| 动画行为状态机（Default→Move→Sit→Sleep） | 场景/业务层 | 不在 core |
| 素材解包、manifest、UI | 工具/宿主 | 不在 core |
| Surface/交换链、GDI/GL 呈现、WinForms 定时器 | 平台宿主 | `SKControl` / 定时器在 `SpineView`；core 不依赖 |

### 15.2 WinForms 宿主变化

- `SpineView` 现在继承 `SkiaSharp.Views.Desktop.SKControl`（引用 `SkiaSharp.Views.WindowsForms` 2.88.8）。
- 删除自建的 `SKSurface`/`Snapshot`/`SKBitmap.FromImage`/GDI `Bitmap` 路径；`OnPaintSurface` 只拿到
  `SKCanvas` 后清宿主背景、调用 `SkeletonRenderer.Draw`、画可选边框。
- Surface/呈现由 SKControl 管理。SKControl 内部最终仍用 GDI 位图展示（SkiaSharp.Views 的实现），
  但这不是 core 的每帧回读；要 GPU/无 GDI 呈现可换 `SKGLControl`，core 的 `SKCanvas` 接口不变。
- `Paused` 现在停 Timer + Stopwatch 并清空 `_lastTicks`；恢复时重置时间基准，避免把暂停时间
  变成一次 dt 被 clamp 到 0.25s 的跳帧。`Load` 会尊重 `Paused` 状态。
- `Update(dt)` 与绘制分开：定时器只 `_renderer.Update(dt)` + `Invalidate()`，绘制在
  `OnPaintSurface` 中进行；`SpineInstance` 更是独立提供 `Update`/`Draw`。
- `SpineView.Load(SpineAsset, animation)` 可以接收共享资产；视图不接管资产所有权。
- `SpineView.TryLoad(...)` 返回 `SpineLoadResult`，不直接抛给 UI 线程。

### 15.3 核心渲染完整性

- **Clipping**：`SpineInstance.Draw` 接入 `SkeletonClipping`：遇到 `ClippingAttachment` 调 `ClipStart`，
  后续 Region/Mesh 使用 `ClipTriangles` 输出的顶点/UV/索引，结束时 `ClipEnd`。合成 clipping 测试中
  非背景像素从 69200 降到 48443。
- **颜色栈**：顶点颜色 = `Skeleton × Slot × Attachment`（Region/Mesh 都有 RGBA）；
  测试分别修改 skeleton、slot、attachment 的 R 通道，输出都发生变化。
- **PMA**：新增 `premultipliedAlpha` 加载参数。PNG 解码按 straight 处理时，如果文件内容本身是 PMA，
  读取为 Unpremul 后再把 RGB 反预乘回 straight；`Pages`/`Shader` 使用归一化后的贴图。
  测试像素 `(128,0,0,128)` 在 flag=true 时读出 `(255,0,0,128)`，flag=false 保持原值。
- **多页**：每页独立 `SKBitmap`/`SKImage`/`SKShader`；实例按 `atlasRegion.page` 选页。
- **采样过滤**：`SpineTexturePage` 根据 `AtlasPage.minFilter/magFilter` 映射 `None/Medium/High`；
  实例的 `SKPaint.FilterQuality` 每页设置， Triangles 的 shader 采样和 Affine 的 DrawImage 都生效。
- **rotate**：实测把原图逆时针旋转 90° 后使用 `rotate: true` 的 atlas，渲染结果与未旋转原图逐像素一致。
- **事件**：`SpineInstance.AnimationEvent` 实时回调 + `DrainEvents()` 队列（默认上限 256）。
- **skin**：`SpineInstance.SetSkin(string)` 会设置 skin、重置 slot 到 setup、重放当前动画，并按当前 skin
  重算实例级 `SetupBounds`/`FootAnchor`；共享资产的 bounds 不被修改。
- **加载诊断**：`SpineAsset.TryFromFiles` 返回 `SpineLoadResult`（Success/Error/Message/
  ExceptionType/SpineVersion）。`3.8.75` 给出明确提示，非 3.8.x 也返回 `UnsupportedVersion`。
- **Affine**：README 和 XML 注释明确标注为仅回归对比、不要用于生产。
- **顶点池化**：顶点缓冲按 `vertexCount` 精确长度池化，三角形索引按附件三角形数组共享缓存；
  不再每个附件 `new ushort[]`，也不再把 256 容量的数组整块上传。SkiaSharp 2.88 的 `SKVertices`
  不可变，所以每个附件每帧仍创建一个 `SKVertices` 原生对象，这是当前 API 下的剩余分配。
- **构造异常清理**：`SpineAsset`/`SpineInstance`/`SkeletonRenderer` 构造失败时都会释放已创建的
  Shader/Image/Bitmap，并归还资产引用；`SpineTexturePage` 的 Image/Shader 创建失败也会回滚。
- **错误分类**：除 `UnsupportedVersion` 外，缺页为 `MissingPage`、atlas 解析为 `InvalidAtlas`、
  贴图解码为 `DecodeFailed`、骨架解析为 `InvalidData`，均保留内层异常与消息。

### 15.4 测试

新增 `tests/SpineSkia.Tests`（无第三方测试框架的 console runner）和 `tests/assets` 合成素材：

- sample 资产/实例独立性、mix、共享 Shader 引用、颜色栈；
- clipping、多页、rotate、PMA、skin、事件；
- `3.8.75` 版本诊断、缺失文件/缺页/坏 atlas 诊断；
- 引用计数与缓存释放。

```powershell
dotnet run --project tests/SpineSkia.Tests -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify_golden.ps1
```

`verify_golden.ps1` 通过 `SpineRender` 生成 sample PNG，并与固定 SHA-256 比较；当前结果：
`7E5F473790476FF30E585F7FA7DF49B3564F91614929AB392A6742F49FBF994C`。

构建注意：`SkiaSharp.Views.WindowsForms` 2.88.8 依赖 OpenTK 3.1，NuGet 会对 net9 报 NU1701；
本项目只用 `SKControl` 不使用 GL，因此已在 WinForms/Demo 项目里抑制该特定警告，并在测试中确认实际
使用的代码路径不依赖 OpenTK。

### 15.5 仍不属于 core 的内容

多小人编排、y-sort、相机、图层、房间/家具/阴影/前景、动画行为状态机、素材解包/manifest、UI，
以及宿主自己的 Surface/交换链/定时器，都不进入 `SpineSkia`。`SpineView` 中的背景/取景/边框是
WinForms 示例宿主的职责，不是 core 的约定。

---

## 16. 内核验收项（2026-12-15）

| 验收项 | 结果 | 验证/实现 |
|---|---|---|
| `Draw(canvas, modelToCanvas, clear:false)` 两个 skeleton 同画布、互不清屏 | 通过 | `SpineInstance.Draw` 支持 options/`bool clear`，测试两个实例分别落在左右半边且都可见 |
| 旧 `Draw(canvas,width,height)` 保留为预览/导出兼容包装 | 通过 | `SkeletonRenderer` 仍可调用；测试确认不会清屏；`RecomputeBounds` 别名可用 |
| `SpineAsset` 共享、多实例不重复解码 | 通过 | 共享 SkeletonData/Atlas/Pages/Shader；测试 Shader 引用不变、实例姿态/颜色独立；README 明确 `SpineInstance` 单线程使用 |
| 多页按 `atlasRegion.page` 选 shader、UV 用 page 宽高 | 通过 | `SpineTexturePage.PageWidth/PageHeight` 来自 `AtlasPage.width/height`；两页测试 page2 红色贴图生效 |
| clipping 遮罩不画穿 | 通过 | `SkeletonClipping` 已接入；测试像素减少 |
| 完整颜色栈 | 通过 | Skeleton/Slot/Attachment 三级颜色测试 |
| `SetupBounds`/`FootAnchor`/`RecomputeBounds`，切 skin 不裁武器 | 通过 | 实例级 bounds；alt skin 放大 weapon 后实例 bounds 变化、共享资产 bounds 不变 |
| `SetAnimation(track,name,loop,mix)`、`SetMix`、Event、多 track | 通过 | 事件队列、mix 测试；状态机不在 core |
| `SkeletonBounds.ContainsPoint` 与场景反变换 | 通过 | 新增带 bounding box 的合成素材，测试世界点与逆矩阵点命中 |
| 池化顶点/索引、Shader 缓存、构造异常不泄漏 | 通过（SKVertices 限制说明） | 精确长度顶点缓冲池、附件索引缓存、逐页 Shader；构造失败回滚；`SKVertices` 不可变仍按附件创建 |
| `SpineView` 暂停恢复、透明合成、Unload | 通过 | 新增 WinForms 测试项目验证暂停停表/重置、透明背景、Unload/TryLoad；SKControl 内部使用 Premul + 32bppPArgb 呈现 |
| `FromStreams` JSON 流 | 通过 | `SpineModel.FromStreams` 自动识别 `{`，`SpineAsset.FromStreams` 复用；测试 JSON 流 |
| CLI `--fps 1` 不被 clamp、`File.Create` 截断 | 通过 | CLI 设置 `Instance.MaxDeltaTime=0`；输出改用 `File.Create`；实例层的 1 秒非 clamp 测试通过 |

测试命令：

```powershell
dotnet build SpineSkia.WinForms.sln -c Release
dotnet run --project tests/SpineSkia.Tests -c Release
dotnet run --project tests/SpineSkia.WinForms.Tests -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify_golden.ps1
```

当前 golden hash：`7E5F473790476FF30E585F7FA7DF49B3564F91614929AB392A6742F49FBF994C`。

---

## 17. 场景层 API 契约冻结（2026-12-15）

新增 [API_CONTRACT.md](API_CONTRACT.md)，冻结场景层/工具层直接依赖的 Version 1 契约：

- `SpineApiContract.Version == 1`。
- `SpineAssetManifestEntry` + `SpineAssetLoader.LoadAsset(entry)` / `TryLoadAsset(entry)`：
  只接收路径和加载选项，不解析 manifest 文件；manifest 解析和缓存 key 留给场景/工具层。
- `SpineAsset.CreateInstance()` 与 `SpineInstance.CreateInstance(asset)`：创建独立实例。
- 实例：`Update(dt)`、`SetAnimation(track, name, loop, mix)`、`SetMix`、`SetSkin`、
  `AnimationEvent`/`DrainEvents`、`Draw(canvas, modelToCanvas, clear)`、`SetupBounds`/`FootAnchor`、
  `Bounds`/`ContainsPoint`/`HitTest`、`RecomputeBounds`。
- `ISpineAsset`/`ISpineInstance`/`ISpineAssetCache` 接口补齐了场景层需要的属性/事件；
  `SpineAssetCache` 实现 `ISpineAssetCache`。
- 命名规则：C# 标识符使用大驼峰；字符串资源键、清单键和工具名称使用下划线而非连字符。
  为此把 `verify_golden.ps1`、测试素材 `missing_page`/`bad_atlas` 的连字符名称统一成了下划线。
- 契约文档逐项说明了调用形式、输入输出、所有权、单线程限制、错误分类和不属于契约的场景层内容。

新增契约测试：`SpineAssetLoader` 加载 sample、`SpineInstance.CreateInstance` 接受共享资产、
`SpineApiContract.Version == 1`，并已通过核心测试。
