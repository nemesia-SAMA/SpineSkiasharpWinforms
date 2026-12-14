# SpineSkia.WinForms

在 **WinForms** 里用 **SkiaSharp** 渲染 Spine 2D 骨骼动画。

`spine-csharp` 只负责解析 `.skel` / 推进动画，**不做渲染**；WinForms 也没有任何现成的 Spine 控件。
这个仓库补的就是中间那一层：把骨骼算出来的世界顶点，用 SkiaSharp 画成像素，再交给 WinForms 显示。

![preview](docs/preview.png)

> 预览用的是仓库里自带的示例模型 `samples/assets/sample`（自绘，可自由使用）。

## 特性

- 纯 SkiaSharp 绘制，不依赖 OpenGL / DirectX，WinForms 里开箱即用
- 两种绘制模式：
  - `Triangles`（默认）：逐三角形 `SKVertices` + `DrawVertices`，支持网格变形、slot 颜色、Additive/Multiply/Screen 混合
  - `Affine`：用 3 个顶点解仿射矩阵 + 裁剪贴整图（早期实现，保留用于对比）
- 自动挑选 `idle` / `待机` 动画循环播放
- 用 setup pose 算包围盒，动画播放时画面不会忽大忽小
- 支持 `.skel`（二进制）和 `.json`（文本）两种骨架
- 高 DPI：按 `DeviceDpi` 渲染
- `SpineView` 正确实现 `Dispose`（停 Timer、释放渲染器与模型），不再泄漏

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
```

也可以自己加载模型（此时由你负责释放）：

```csharp
using var model = SpineModel.FromFiles(skelPath, atlasPath, texturePath);
view.Load(model, animation: "Idle");
```

### 2. 只要绘制，不要 WinForms

```csharp
using var model    = SpineModel.FromFiles("sample.json");
using var renderer = SkeletonRenderer.Create(model);   // 自动选 idle

renderer.Update(1f / 30f);          // 推进一秒的 1/30
renderer.Draw(canvas, 400, 520);    // SKCanvas，任意宿主（Avalonia / MAUI / 控制台导出）
```

### 3. 命令行渲图（验证 / 生成序列帧）

```powershell
dotnet run --project tools/SpineRender -- samples/assets/sample/sample.json --frames 3 --out out
dotnet run --project tools/SpineRender -- model.skel --mode affine --size 400x520
```

## 目录结构

```
runtime/spine-csharp-3.8/   spine-csharp 3.8 运行时（Esoteric Software，见 THIRD-PARTY-NOTICES）
src/SpineSkia/              绘制核心：加载模型 + 画到 SKCanvas，不依赖 WinForms
src/SpineSkia.WinForms/     SpineView 控件（定时器 / 高 DPI / Skia→GDI 位图）
samples/SpineBoyDemo/       示例程序
samples/assets/sample/      自绘示例模型（.json/.atlas/.png）
tools/SpineRender/          无窗口把模型渲成 PNG
```

## 实现说明

一帧的流程：

1. `AnimationState.Update` + `Apply` → 骨骼变换
2. `Skeleton.UpdateWorldTransform()` → 每个附件的世界顶点
3. 用 setup pose 的包围盒算出缩放/居中，把世界坐标映射到画布坐标
4. `Triangles` 模式：把区域顶点和 UV 打包成 `SKVertices`（region 固定 `{0,1,2,2,3,0}`，mesh 用 `mesh.Triangles`），
   `paint.Shader` 绑定位图，`canvas.DrawVertices` 一次画一个附件
5. `SpineView` 把 `SKSurface` 快照转成 GDI `Bitmap` 并绘制到控件

## 已知限制

- 只带 **Spine 3.8** 运行时；4.x 的骨架需要换运行时并调整 API
- 不支持 clipping attachment（运行时里有 `SkeletonClipping`，但渲染器没接）
- 只应用 slot 颜色；skeleton 级 alpha / 附件级 tint 未叠加
- 图集按单页处理：多页图集只会用第一张贴图
- `Affine` 模式是近似画法，网格附件会有错位，仅作对比
- `SpineView` 每帧做一次 Skia→GDI 位图拷贝；在意性能可以换 `SkiaSharp.Views.WindowsForms` 的 `SKControl`

## 许可

- 本仓库自有代码（`src/`、`samples/`、`tools/`、示例素材）：**MIT**，见 [LICENSE](LICENSE)
- `runtime/spine-csharp-3.8/`：**Spine Runtimes License Agreement**（Esoteric Software）。
  使用它需要你自己持有有效的 Spine Editor 授权；详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 与 [runtime/spine-csharp-3.8/LICENSE.txt](runtime/spine-csharp-3.8/LICENSE.txt)
- SkiaSharp：MIT

> 不要把第三方游戏的 Spine 素材（`.skel/.atlas/.png`）提交到这个仓库里。
