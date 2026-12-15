# SpineSkia 场景层接口契约（Version 1）

本文件冻结场景层、工具层直接依赖的 C# 公开 API。`src/SpineSkia` 是唯一内核程序集；
`SpineSkia.WinForms` 只是 WinForms 宿主，不是场景层契约的一部分。
契约版本号：`SpineApiContract.Version == 1`。

## 0. 命名约定

- C# 类型、方法、属性、参数全部使用大驼峰（PascalCase），例如 `LoadAsset`、`CreateInstance`、`SetupBounds`。
- 字符串资源键/清单键/工具名称使用下划线分词，不使用连字符，例如 `char_002_amiya`、`my_effect_01`；
  不要写成 `char-002-amiya`。
- Spine 素材自身的动画名（如 `Default`、`Idle`、`Sit`）和 atlas page 名属于外部数据，不强制改写。
- 本文中的文件名也遵循下划线约定（`API_CONTRACT.md`）。

## 1. 加载：SpineAssetLoader

```csharp
public class SpineAssetManifestEntry
{
    public string SkeletonPath { get; set; }          // 必填：.skel 或 .json
    public string AtlasPath { get; set; }             // 可选；默认按骨架同名 .atlas
    public string TextureDirectory { get; set; }      // 可选；默认 atlas 所在目录
    public IReadOnlyDictionary<string, string> PageTexturePaths { get; set; } // 可选：page 名 -> 贴图路径
    public bool PremultipliedAlpha { get; set; }      // 可选；默认 false（straight alpha）
}

public interface ISpineAssetLoader
{
    SpineAsset LoadAsset(SpineAssetManifestEntry entry);
    SpineLoadResult TryLoadAsset(SpineAssetManifestEntry entry);
}
```

### LoadAsset

```csharp
SpineAsset LoadAsset(SpineAssetManifestEntry entry);
```

- 作用：按 manifest 条目加载一个**完整、共享、只读**的 Spine 资产。
- 输入：`entry` 不能为空，`SkeletonPath` 不能为空；`AtlasPath`/`TextureDirectory` 省略时按默认规则查找。
- 输出：新的 `SpineAsset`，持有 1 个 owner 引用；调用方负责 `Dispose`，或把 owner 引用交给
  `SpineAssetCache.GetOrAdd(key, asset)`。失败抛 `SpineLoadException`（或其内部底层异常包装）。
- 多页：atlas 的每个 page 按 `AtlasPage.name` 加载；`PageTexturePaths` 可覆盖单页路径。
- PMA：`PremultipliedAlpha=true` 时在加载阶段把预乘内容归一化为 straight alpha。
- 本方法**不解析 manifest 文件**，也不做缓存；manifest 解析和 key 设计属于场景/工具层。

### TryLoadAsset

```csharp
SpineLoadResult TryLoadAsset(SpineAssetManifestEntry entry);
```

- 作用：与 `LoadAsset` 相同，但把失败转成诊断结果，不抛异常给调用方。
- 成功：`Success=true`，`Asset` 为新建资产（owner 引用）。
- 失败：`Success=false`，`Error` 为下列之一：
  `FileNotFound`、`MissingPage`、`UnsupportedVersion`、`InvalidAtlas`、`DecodeFailed`、
  `InvalidData`、`Unknown`；同时提供 `Message`、`ExceptionType`、`SpineVersion`。

## 2. 资产：SpineAsset

```csharp
public interface ISpineAsset : IDisposable
{
    string Name { get; }
    SkeletonData Data { get; }
    Atlas Atlas { get; }
    IReadOnlyDictionary<string, SKBitmap> Pages { get; }
    SKRect SetupBounds { get; }
    SKPoint FootAnchor { get; }
    IReadOnlyList<string> AnimationNames { get; }
    bool IsDisposed { get; }
    int PageCount { get; }
    int AnimationCount { get; }
    SpineInstance CreateInstance();
    void RecomputeBounds();
    SpineAsset AddRef();
    void Release();
}
```

### 资产加载便捷入口

```csharp
SpineAsset FromFiles(string skeletonPath);
SpineAsset FromFiles(string skeletonPath, string atlasPath);
SpineAsset FromFiles(string skeletonPath, string atlasPath, string textureDirectory);
SpineAsset FromFiles(string skeletonPath, string atlasPath, string textureDirectory,
    IReadOnlyDictionary<string, string> pageTexturePaths, bool premultipliedAlpha);
SpineAsset FromStreams(Stream skeleton, Stream atlas, Stream texture, string name = null);
SpineAsset FromModel(SpineModel model);   // 旧 API 兼容，复制单页贴图
```

- `FromFiles` / `FromStreams` 成功时返回 owner 引用；`FromStreams` 自动识别 JSON 或二进制骨架。
- `FromModel` 是旧 `SpineModel` 兼容入口，会复制贴图，不建议用于新场景。
- `TryFromFiles` 返回 `SpineLoadResult`，适合不抛异常的调用方。

### 共享与释放

- 资产内部持有 `SkeletonData`、`Atlas`、每页 `SKBitmap`/`SKImage`/`SKShader`、`SetupBounds`、
  `FootAnchor`；这些内容在多个实例间共享。
- `AddRef()` 增加引用；`Release()` 释放引用；最后一个引用释放时释放贴图和 Shader。
- `Dispose()` 释放 owner 引用，可重复调用。
- `CreateInstance()` 创建 `SpineInstance`，实例内部自动 `AddRef`。
- `RecomputeBounds()` 是 `RecomputeSetupBounds()` 的别名，按默认 skin 的 setup pose 重算资产级 bounds。
- 资产只读部分可跨线程共享；`SpineInstance` 本身不是线程安全对象。

## 3. 实例：SpineInstance

```csharp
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
    void Draw(SKCanvas canvas, SKMatrix modelToCanvas, SpineDrawOptions options);
    void Draw(SKCanvas canvas, SKMatrix modelToCanvas, bool clear);
    void Draw(SKCanvas canvas, SKMatrix modelToCanvas);
    bool HitTest(float x, float y);
    Event[] DrainEvents();
}

public static SpineInstance CreateInstance(SpineAsset asset);
public SpineInstance(SpineAsset asset);
```

两种创建方式等价；实例构造时对资产 `AddRef`。也可使用 `asset.CreateInstance()`。

### 时间推进

```csharp
void Update(float deltaSeconds);
```

- 输入：真实秒数，负数按 0 处理。
- 行为：`AnimationState.Update` → `Apply` → `Skeleton.UpdateWorldTransform`。
- `MaxDeltaTime` 默认 `0.25f`，用于实时场景防大跳帧；设为 `0` 表示不限制（离线渲染/逐帧导出）。
- `Speed` 为播放速度倍率；`Update` 不绘制，Draw 不推进时间。

### 动画

```csharp
void SetAnimation(int track, string name, bool loop, float mix);
void SetAnimation(string name, bool loop = true);
void SetAnimation(string name);
void SetMix(string fromName, string toName, float duration);
string GetCurrentAnimationName(int track);
event Action<SpineInstance, Event> AnimationEvent;
Event[] DrainEvents();
```

- `SetAnimation`：`track` 从 0 开始，任一 track 可用；`name` 为片段名；`loop` 控制循环；
  `mix` 为本次进入的混合时长，负值表示保留 TrackEntry 默认值。
- `SetMix`：配置 `fromName → toName` 的默认混合时长。
- `AnimationEvent`：Spine `AnimationState.Event` 的实时转发；`DrainEvents()` 返回并清空内部队列
  （默认上限 256，可设 `MaxQueuedEvents`）。
- 本契约不包含 `Default→Move→Sit→Sleep` 等行为状态机。

### 绘制

```csharp
void Draw(SKCanvas canvas, SKMatrix modelToCanvas, SpineDrawOptions options = null);
void Draw(SKCanvas canvas, SKMatrix modelToCanvas, bool clear);
void Draw(SKCanvas canvas, SKMatrix modelToCanvas);
```

- `Draw` 默认**不清屏、不自动取景**；`modelToCanvas` 由场景/宿主提供。
- `clear:false` 或 `options == null`：不触碰画布既有内容；`clear:true`：用透明色清屏。
- `SpineDrawOptions.Clear/ClearColor`：可让内核清屏并指定颜色。
- `canvas`、`modelToCanvas` 和实例的调用方负责线程与矩阵正确性；Draw 不创建 surface、不 snapshot、不转 GDI。
- `Mode`：`Triangles` 为标准路径；`Affine` 仅为旧实现对比，不用于生产。

### 状态、bound、锚点、命中

```csharp
SKRect SetupBounds { get; }              // 当前 skin 的 setup pose bounds（实例级）
SKPoint FootAnchor { get; }              // 当前 skin 的脚底锚点
SkeletonBounds Bounds { get; }           // Spine 运行时命中对象
void UpdateBounds();
bool HitTest(float x, float y);          // 模型/Spine 世界坐标
void SetSkin(string skinName);           // 重置 slot、重放当前动画、重算实例 bounds
void RecomputeSetupBounds();
void RecomputeBounds();                  // RecomputeSetupBounds 的别名
```

- `SetupBounds`/`FootAnchor` 是 Spine 世界坐标（Y 向上）；切换 skin 只改变当前实例，不修改共享资产。
- `HitTest`/`Bounds.ContainsPoint(x, y)` 使用模型世界坐标；场景层先对屏幕点做
  `modelToCanvas` 的反变换，再调用。`SkeletonBounds.ContainsPoint` 返回 `BoundingBoxAttachment`
  或 `null`；没有 bounding box 的素材需用 `SetupBounds` 自行判定。
- `Bounds.Update` 由 `UpdateBounds`/`HitTest` 调用；直接读取 `Bounds` 前请先 `UpdateBounds`。

### 释放

```csharp
void Dispose();
```

只释放实例自己的 `Skeleton`、`AnimationState`、颜色/缓冲/`SKPaint` 等状态并 `Release` 资产引用；
不释放共享资产；最后一个引用由资产自身释放。

## 4. 资产缓存：SpineAssetCache

```csharp
public interface ISpineAssetCache : IDisposable
{
    int Count { get; }
    SpineAsset GetOrAdd(string key, Func<SpineAsset> factory);
    SpineAsset GetOrAdd(string key, SpineAsset asset);
    bool TryGet(string key, out SpineAsset asset);
    bool Remove(string key);
    void Clear();
    string[] GetKeys();
}
```

- `GetOrAdd(key, factory)`：缓存持有新建资产；返回的是缓存持有的资产，调用方**不要 Dispose**。
- `GetOrAdd(key, asset)`：把已有资产 owner 引用交给缓存；key 冲突时释放传入资产并返回已有资产。
- `Remove`/`Clear`/`Dispose` 只释放缓存的 owner 引用；仍被 `SpineInstance` 使用的资产不会提前释放。
- key 推荐使用下划线命名的稳定 ID（如 `char_002_amiya`），不要在 key 中混用连字符。

## 5. 推荐调用流程

```csharp
var loader = new SpineAssetLoader();
using var cache = new SpineAssetCache();

var asset = cache.GetOrAdd("char_002_amiya", () => loader.LoadAsset(new SpineAssetManifestEntry
{
    SkeletonPath = @"D:\models\char_002_amiya\char_002_amiya.skel",
    AtlasPath = @"D:\models\char_002_amiya\char_002_amiya.atlas",
    TextureDirectory = @"D:\models\char_002_amiya",
}));

using var instance = asset.CreateInstance();
instance.SetAnimation(0, "Default", true, 0.2f);
instance.Update(deltaSeconds);

instance.Draw(canvas, modelToCanvas, clear: false);

// 场景坐标反变换后命中
if (instance.HitTest(worldX, worldY)) { /* ... */ }
```

`SpineInstance` 的 `Update`/`Draw`/状态切换必须在同一线程串行调用；多个实例可以共享同一个
`SpineAsset`，但不要并发调用同一个实例。资产只读内容可跨线程共享。

## 6. 不进入此契约的内容

多小人编排、y-sort、相机、图层、房间/家具/阴影/前景、动画行为状态机、manifest 文件解析、
素材解包、UI、WinForms 定时器、GDI 回读都不属于本契约；它们由场景层、工具层或宿主实现。

## 7. 冻结与兼容规则

- 当前测试和文档覆盖的公开成员属于 Version 1；新增成员应保持向后兼容。
- 删除/改名公开成员、改变参数语义、改变默认 clear/ownership 行为属于破坏性变更，必须提升
  `SpineApiContract.Version` 并更新本文件。
- 旧 `SkeletonRenderer`、`SpineModel`、`SpineView` 保留用于迁移/预览，不作为场景层新代码的首选入口。
