# SpineSkia.WinForms

在 **WinForms** 里用 **SkiaSharp** 渲染 Spine 2D 骨骼动画。

`spine-csharp` 只负责解析 `.skel` / 推进动画，**不做渲染**；WinForms 也没有任何现成的 Spine 控件。
这个仓库补的就是中间那一层：把骨骼算出来的世界顶点，用 SkiaSharp 画成像素，再交给 WinForms 显示。

> **场景层/工具层契约已冻结**：公开入口、命名、输入输出和生命周期见
> [docs/API_CONTRACT.md](docs/API_CONTRACT.md)（Version 1）。

![preview](docs/preview.png)

> 预览用的是仓库里自带的示例模型 `samples/assets/sample`（自绘，可自由使用）。

## 快速目录

**文档**

- [场景层 API 契约（Version 1）](docs/API_CONTRACT.md)
- [复用评审与维护步骤性说明](docs/reuse-and-change-review.md)
- [第三方组件与许可](THIRD-PARTY-NOTICES.md)

**README 小节**

- [特性](#特性)
- [快速开始](#快速开始)
- [在项目里使用](#在项目里使用)
  - [1. WinForms 控件](#1-winforms-控件)
  - [2. 只要绘制，不要 WinForms](#2-只要绘制不要-winforms)
  - [3. 命令行渲图（验证 / 生成序列帧）](#3-命令行渲图验证--生成序列帧)
- [目录结构](#目录结构)
- [实现说明](#实现说明)
- [测试](#测试)
- [Java / 跨语言调用注意](#java--跨语言调用注意)
- [已知限制](#已知限制)
- [许可](#许可)

## 特性

- 纯 SkiaSharp 绘制，不依赖 OpenGL / DirectX，WinForms 里开箱即用
- 两种绘制模式：
  - `Triangles`（默认）：逐三角形 `SKVertices` + `DrawVertices`，支持网格变形、clipping、颜色栈、Additive/Multiply/Screen 混合
  - `Affine`：用 3 个顶点解仿射矩阵 + 裁剪贴整图（早期实现，**仅用于回归对比，不要用于生产**）
- 自动挑选 `idle` / `待机` 动画循环播放
- 用 setup pose 算包围盒，动画播放时画面不会忽大忽小
- 嵌入友好：`Draw(canvas, modelToCanvas, options)` 默认不清屏、不自动取景；位置/缩放由场景或宿主决定
- 暴露 `SetupBounds` / `FootAnchor`（setup pose，Spine 世界坐标），方便统一比例、脚底对齐和命中测试；
  实例在切换 skin 后会重算自己的 bounds，不修改共享资产
- `SpineFitOptions` 可控 0.92 缩放、居中、底部留白、取景边框；`SpineDrawOptions` 可控是否清屏
- 共享资产：`SpineAsset` 只解析一次 SkeletonData/Atlas/多页贴图，并按 AtlasPage 缓存 `SKShader`/`SKImage`
- 每实例独立：`SpineInstance` 持有自己的 `Skeleton`、`AnimationState`、颜色、顶点缓冲与 `SkeletonBounds`
- `SpineAssetCache` 管理资产生命周期；引用计数保护正在被实例使用的贴图和 Shader
- 可扩展：`ISpineAsset` / `ISpineInstance` 接口，资产/实例/缓存的关键方法都是 virtual，可做诊断或装饰
- 渲染完整性：`SkeletonClipping`、skeleton×slot×attachment 颜色栈、多页纹理、按 AtlasPage 过滤设置采样质量；
  PMA 素材可通过加载参数转换
- 播放能力：多 track、`mix`、循环、事件回调/队列、`SetSkin`、`SkeletonBounds` 命中测试
- 加载诊断：`SpineAsset.TryFromFiles` / `SpineView.TryLoad` 返回 `SpineLoadResult`，版本不匹配给出明确信息
- 性能：顶点缓冲按 `vertexCount` 池化、三角形索引按附件缓存，不再每个附件分配 `ushort[]`；
  `SKVertices` 因 SkiaSharp 2.88 不可变仍按附件创建（原生对象可被回收）
- 支持 `.skel`（二进制）和 `.json`（文本）两种骨架
- 高 DPI：`SKControl` 提供像素尺寸，`SpineView` 按 `e.Info` 绘制
- `SpineView` 基于 `SkiaSharp.Views.WindowsForms` 的 `SKControl`，不再自建 Surface/GDI 回读；暂停会停表并重置时间基准

## 快速开始

```powershell
# 编译
dotnet build SpineSkia.WinForms.sln

# 跑 Demo：启动会自动加载 samples/assets/sample，也可以把 .skel / .json 拖进窗口
dotnet run --project samples/SpineBoyDemo
```

Demo 里可以切换动画、暂停、调速，以及对比两种绘制模式（`绘制` 下拉框）。

想要一张控件截图（CI / README 用）：

```powershell
dotnet run --project samples/SpineBoyDemo -- --snapshot snapshot.png
```

## 在项目里使用

### 1. WinForms 控件

```csharp
using SpineSkia.WinForms;

var view = new SpineView { Dock = DockStyle.Fill };
view.Load(@"D:\models\char_002_amiya\char_002_amiya.skel");   // .atlas/.png 同目录同名即可
Controls.Add(view);

// 取景/外观都可覆盖，默认值保持旧版 0.92、居中、底部 4% 的行为
view.FitOptions.FitScale = 0.92f;
view.FitOptions.CenterHorizontally = true;
view.FitOptions.BottomMargin = 0.04f;
view.FitOptions.Border = 12f;              // 取景区域四边留白（像素）
view.BorderColor = Color.FromArgb(80, 80, 96);
view.BorderWidth = 1;                     // 0 = 不画边框
```

也可以自己加载模型（此时由你负责释放）：

```csharp
using var model = SpineModel.FromFiles(skelPath, atlasPath, texturePath);
view.Load(model, animation: "Idle");
```

如果已经有共享资产（例如从 `SpineAssetCache` 取得，或需要多页图集）：

```csharp
using var cache = new SpineAssetCache();
var asset = cache.GetOrAdd("amiya", () => SpineAsset.FromFiles(skelPath));
view.Load(asset, animation: "Idle");   // 视图只持有引用，不接管资产所有权
```

`SpineView` 现在继承自 `SkiaSharp.Views.Desktop.SKControl`：Surface 由 SKControl 创建/管理，
`SpineView.OnPaintSurface` 只接收 `SKCanvas` 并绘制，不再做自定义 `SKSurface`/`Snapshot`/GDI 回读。
使用方项目需要引用 `SkiaSharp.Views.WindowsForms` 2.88.8（示例项目已带）。

加载失败不崩溃，改为查看诊断结果：

```csharp
var result = view.TryLoad(skelPath);
if (!result.Success)
{
    // result.Error / result.Message / result.ExceptionType / result.SpineVersion
    MessageBox.Show(result.Message, "加载失败");
}
```

### 2. 只要绘制，不要 WinForms

#### 2.1 多实例共享（推荐用于基建场景）

```csharp
using SpineSkia;

using var cache = new SpineAssetCache();

// 同一角色/皮肤的多个小人只解析一次：SkeletonData、Atlas、贴图、Shader 全部共享
var shared = cache.GetOrAdd("amiya", () => SpineAsset.FromFiles(skelPath));

using var a = shared.CreateInstance();   // 独立姿态、动画、颜色、命中框
using var b = shared.CreateInstance();

a.SetAnimation(0, "Default", true, 0.2f);
b.SetAnimation(0, "Sit", true, 0.2f);

// 每个实例每帧各自推进；贴图/Shader 不会重复创建
a.Update(dt);
b.Update(dt);

// 矩阵由场景统一决定；两个实例可以画到同一张画布
canvas.Clear(new SKColor(30, 30, 38));
a.Draw(canvas, matrixA, clear: false);
b.Draw(canvas, matrixB, clear: false);

// a/b 的 Dispose 只释放实例态并归还资产引用；共享资产由 cache 托管
```

`SpineAssetCache.GetOrAdd` 返回的是**缓存持有的资产，调用方不要 Dispose**。`SpineInstance.Dispose`
只释放自己的 `Skeleton`/`AnimationState`/缓冲并 `Release` 一次资产引用；最后一个引用释放后
才释放贴图、`SKShader` 和 `SKImage`。

`SpineAsset.FromFiles` 支持多页图集：默认按 atlas 同目录查找每页 PNG，也可以传
`textureDirectory`；需要逐页指定时用带 `pageTexturePaths` 的重载。

多页渲染时 UV 使用 `AtlasPage.width/height`（通过 `SpineTexturePage.PageWidth/PageHeight`），
不是用某个全局贴图尺寸。`SpineAsset` 只读、可在实例间共享；**`SpineInstance` 不是线程安全对象**，
它的 `Update`/`Draw`/状态修改必须在同一线程串行调用，不要跨线程并发使用同一个实例。

实例侧还提供：

```csharp
instance.SetMix("Default", "Move", 0.2f);
instance.SetSkin("alt");   // 重置 slot、重放当前动画，并重算本实例 SetupBounds/FootAnchor
instance.AnimationEvent += (sender, e) => { /* 实时事件 */ };
Event[] events = instance.DrainEvents();   // 跨语言/轮询用；队列默认上限 256
instance.RecomputeBounds();                // RecomputeSetupBounds() 的别名
```

`Triangles` 路径已接 `SkeletonClipping`，颜色按 `Skeleton × Slot × Attachment` 相乘；
PMA 素材在加载时显式声明：

```csharp
var pma = SpineAsset.TryFromFiles(
    skeletonPath, atlasPath, textureDirectory, pageTexturePaths,
    premultipliedAlpha: true);
if (!pma.Success)
    Console.WriteLine($"{pma.Error}: {pma.Message}");
```

`SpineLoadError` 包含 `FileNotFound`、`MissingPage`、`InvalidAtlas`、`DecodeFailed`、
`InvalidData`、`UnsupportedVersion`；`SpineLoadResult` 同时带 `ExceptionType` 和 `SpineVersion`，
不会把底层异常直接抛给 UI/Java 调用方。

`SpineModel.FromStreams` 和 `SpineAsset.FromStreams` 都会自动识别骨架流是 JSON 还是二进制，
不再把 JSON 流当 `.skel` 解析。

#### 2.2 旧版单模型封装

```csharp
using var model    = SpineModel.FromFiles("sample.json");
using var renderer = SkeletonRenderer.Create(model);   // 自动选 idle

renderer.Update(1f / 30f);          // 推进一秒的 1/30

// 推荐：模型→画布的矩阵由场景/宿主决定；默认不清屏、不自动取景
var matrix = renderer.CreateFitMatrix(400, 520);   // 也可以完全自己构造 SKMatrix
canvas.Clear(new SKColor(30, 30, 38));             // 清屏由宿主负责
renderer.Draw(canvas, matrix);

// 需要时也可以让 core 清屏（默认 false）：
renderer.Draw(canvas, matrix, new SpineDrawOptions
{
    Clear = true,
    ClearColor = new SKColor(30, 30, 38),
});

// 兼容旧签名的包装：内部用 FitOptions 构造取景矩阵，但不会再默认清屏
canvas.Clear(new SKColor(30, 30, 38));
renderer.Draw(canvas, 400, 520);

// 场景统一比例/脚底对齐：注意 SetupBounds 和 FootAnchor 是 setup pose 的 Spine 世界坐标（Y 向上）
var foot = renderer.FootAnchor;          // 默认 = setup bounds 的底边中点
var targetHeight = 200f;
var pixelScale = targetHeight / renderer.SetupBounds.Height;
float tileX = 0, tileY = 300;            // 场景里的脚底落点（示例）

// 例如把脚底放到场景 (tileX, tileY)，统一成 200 像素高：
var sceneMatrix = new SKMatrix
{
    ScaleX = pixelScale,
    ScaleY = -pixelScale,
    TransX = tileX - foot.X * pixelScale,
    TransY = tileY + foot.Y * pixelScale,
    Persp2 = 1,
};
renderer.Draw(canvas, sceneMatrix);
```

`SetupBounds` / `FootAnchor` 不随动画变化；换 skin 或动态补附件后可以调用
`renderer.RecomputeSetupBounds()` 重新计算。`FootAnchor` 可以按你的绑定方式覆盖。

> 旧 `SkeletonRenderer.Create(SpineModel)` 为了保持兼容，会把 `SpineModel` 的贴图复制一份交给内部
> `SpineAsset`，所以只适合旧代码过渡；多实例场景请直接使用 `SpineAsset` + `SpineInstance`。

### 3. 命令行渲图（验证 / 生成序列帧）

```powershell
dotnet run --project tools/SpineRender -- samples/assets/sample/sample.json --frames 3 --out out
dotnet run --project tools/SpineRender -- model.skel --mode affine --size 400x520
```

CLI 是离线渲染，创建实例后设置 `Instance.MaxDeltaTime = 0`，`--fps 1` 时每帧真实推进 1 秒，
不会被实时场景的 0.25s 防跳帧钳制；输出使用 `File.Create` 截断写入。

## 目录结构

```
runtime/spine-csharp-3.8/   spine-csharp 3.8 运行时（Esoteric Software，见 THIRD-PARTY-NOTICES）
src/SpineSkia/              绘制核心：加载模型 + 画到 SKCanvas，不依赖 WinForms
src/SpineSkia.WinForms/     SpineView 薄宿主（SKControl / 定时器 / 取景 / 边框）
samples/SpineBoyDemo/       示例程序
samples/assets/sample/      自绘示例模型（.json/.atlas/.png）
tools/SpineRender/          无窗口把模型渲成 PNG
tests/SpineSkia.Tests/      合成资产测试（clipping/多页/rotate/PMA/skin/事件/诊断）
tools/verify_golden.ps1     SpineRender golden image 校验
```

## 实现说明

一帧的流程：

1. `AnimationState.Update` + `Apply` → 骨骼变换
2. `Skeleton.UpdateWorldTransform()` → 每个附件的世界顶点
3. 取景不再由 core 决定：`Draw(canvas, modelToCanvas, options)` 直接用宿主传入的矩阵；
   `Draw(canvas, width, height)` / `CreateFitMatrix` 只是用 `SetupBounds` + `SpineFitOptions` 生成旧版取景矩阵的兼容包装
4. 若遇到 `ClippingAttachment`，使用 `SkeletonClipping` 裁剪后续附件的顶点/UV/索引
5. `Triangles` 模式：把区域顶点、UV、颜色栈（skeleton×slot×attachment）打包成 `SKVertices`
   （region 固定 `{0,1,2,2,3,0}`，mesh 用 `mesh.Triangles`），`paint.Shader` 绑定共享页 Shader，
   `canvas.DrawVertices` 一次画一个附件
6. `SpineView` 只负责定时器和 `CreateFitMatrix`；`SKControl` 提供 `SKCanvas`，
   `OnPaintSurface` 内清背景、绘制、画可选边框，不再自建 `SKSurface`/快照/GDI 位图

共享资产与实例的关系：

```text
SpineAssetCache
  └─ SpineAsset（SkeletonData + Atlas + Pages + per-page Shader/Image + SetupBounds + FootAnchor）
       ├─ SpineInstance（Skeleton + AnimationState + Colors + SkeletonBounds）
       └─ SpineInstance（Skeleton + AnimationState + Colors + SkeletonBounds）
```

Shader 在 `SpineTexturePage` 构造时创建一次，实例绘制时只把 `SKShader` 赋给本实例的 `SKPaint`，
不会每帧调用 `SKShader.CreateBitmap`。

## 测试

```powershell
# 合成资产测试：clipping、多页、rotate、PMA、skin、事件、着色栈、加载诊断、生命周期
dotnet run --project tests/SpineSkia.Tests -c Release

# WinForms 宿主测试：暂停时钟、透明背景、Unload、TryLoad 诊断
dotnet run --project tests/SpineSkia.WinForms.Tests -c Release

# 用 SpineRender 生成 PNG 并和 golden hash 比较
powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify_golden.ps1
```

`tests/assets` 都是基于仓库自绘 sample 派生的合成素材（clip/events/skin/version/pma/multipage/rotate），
不包含第三方游戏素材。

## Java / 跨语言调用注意

- 核心库 `SpineSkia` 只依赖 .NET 和 SkiaSharp，不依赖 WinForms；WinForms 仅在 `SpineSkia.WinForms`。
- 公开 API 刻意避免 `in`/`ref`/`Span` 参数，`SKMatrix` 按值传递；并为常用操作提供
  `SpineAsset.FromFiles(...)`、`PageCount`/`GetPageNames()`/`GetPageBitmap(...)`、
  `AnimationCount`/`GetAnimationName(...)`、`SpineInstance.SetAnimation(int,string,bool,float)`、
  `Update(float)`、`HitTest(float,float)`、`Dispose()` 等简单签名。
- 如果 Java 通过 JNI/JNA/NativeAOT 直接调用 C#，**不要把 `SKCanvas`/`SKBitmap` 跨语言边界传**；
  应在 C# 侧加一层只接收 string/int/float 并返回 `byte[]`（如 PNG）的 facade。具体 facade 形态取决于
  桥接方式（JNI / JNA / IKVM / jni4net / JNBridge / 进程 RPC），本仓库暂未绑定其中任一种 native 导出。
- 如果使用 IKVM/JNBridge 这一类托管桥，请确保目标进程能加载 `libSkiaSharp` 原生库，并遵守
  `Dispose` 生命周期：`SpineInstance.Dispose()` 只释放实例，`SpineAsset` 由缓存或最后一个引用释放。

## 已知限制

- 只带 **Spine 3.8** 运行时；4.x 的骨架需要换运行时并调整 API
- PMA 需要加载时显式设置 `premultipliedAlpha`；文件本身没有可靠的 PMA 标记，不能依赖自动识别
- 旧 `SpineModel`/`SkeletonRenderer(SpineModel)` 仍按单页输入；新 `SpineAsset.FromFiles` 支持多页
- `Affine` 模式是近似画法，网格附件会有错位，仅用于对比，**不要用于生产**
- `Draw(canvas, width, height)` 兼容包装不再默认清屏；旧调用方需要自己在宿主清屏
- `SpineView` 是 WinForms 薄宿主（SKControl、背景、取景、边框、定时器、可选事件）；core 的
  `SpineAsset`/`SpineInstance` 不包含这些职责
- SkiaSharp 2.88 的 `SKVertices` 是不可变对象，无法原地更新；当前已池化顶点数组并缓存索引，
  但每个附件每帧仍会创建一个 `SKVertices`（释放后由 GC/引用计数回收）
- `SpineInstance` 单线程使用；多线程场景请每线程每实例，或只并行读取共享的 `SpineAsset`

## 许可

- 本仓库自有代码（`src/`、`samples/`、`tools/`、示例素材）：**MIT**，见 [LICENSE](LICENSE)
- `runtime/spine-csharp-3.8/`：**Spine Runtimes License Agreement**（Esoteric Software）。
  使用它需要你自己持有有效的 Spine Editor 授权；详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 与 [runtime/spine-csharp-3.8/LICENSE.txt](runtime/spine-csharp-3.8/LICENSE.txt)
- SkiaSharp：MIT

> 不要把第三方游戏的 Spine 素材（`.skel/.atlas/.png`）提交到这个仓库里。
