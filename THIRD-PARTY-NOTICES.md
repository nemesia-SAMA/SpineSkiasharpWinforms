# Third-Party Notices

本仓库包含以下第三方代码/资源。它们**不属于**本仓库的 MIT 许可。

## 1. Spine Runtimes (`runtime/spine-csharp-3.8/`)

Copyright (c) 2013-2026, Esoteric Software LLC
https://esotericsoftware.com/spine-runtimes-license

Spine Runtimes License Agreement

Last updated November 14, 2026. Replaces all prior versions.

You may integrate the Spine Runtimes into software or otherwise create derivative
works of the Spine Runtimes (collectively, "Products"), provided that:

(a) each user of the Products obtains their own Spine Editor license, unless you
    have licensed the Spine Editor and comply with Section 2 of the Spine Editor
    License Agreement (https://esotericsoftware.com/spine-editor-license);
(b) Products made available to others do not substitute for the Spine Editor in
    creating or editing skeletons or animations for the Spine Runtimes; and
(c) redistribution of the Products in any form includes this license and
    copyright notice.

A user is any person or entity that uses a Product other than to integrate or
evaluate the Spine Runtimes.

THE SPINE RUNTIMES ARE PROVIDED BY ESOTERIC SOFTWARE LLC "AS IS" AND ANY EXPRESS
OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT
SHALL ESOTERIC SOFTWARE LLC BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES, BUSINESS INTERRUPTION, OR LOSS OF
USE, DATA, OR PROFITS) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING
IN ANY WAY OUT OF THE USE OF THE SPINE RUNTIMES, EVEN IF ADVISED OF THE
POSSIBILITY OF SUCH DAMAGE.

> 注意：使用本仓库的渲染器需要你有合法的 Spine Editor 授权（条款 a）。
> 如果你不想在仓库里分发运行时，把 `runtime/` 换成你自己的一份 spine-csharp 并在
> `Directory.Build.props` 或项目引用里指向它即可。

## 2. SkiaSharp

MIT License, Copyright (c) 2015-2016 Xamarin, Inc. / Microsoft Corporation
https://github.com/mono/SkiaSharp/blob/main/LICENSE.md

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## 3. 示例素材 (`samples/assets/sample/`)

`.json` / `.atlas` / `.png` 均为本仓库自绘/自写，随本仓库按 MIT 分发。
请不要把第三方游戏（如《明日方舟》等）提取的 Spine 素材提交到本仓库。

## 4. SkiaSharp.Views.WindowsForms 与 OpenTK（传递依赖）

- `SkiaSharp.Views.WindowsForms` 2.88.8：SkiaSharp 项目，MIT；提供 `SKControl`。
- `OpenTK` 3.1.0 / `OpenTK.GLControl` 3.1.0：Open Toolkit Team 的 MIT/X11 许可，
  是 `SkiaSharp.Views.WindowsForms` 2.88.8 的 NuGet 传递依赖（用于 `SKGLControl`）。
  本仓库**只使用 `SKControl`**，不调用 OpenTK/GL 路径，也没有把 OpenTK 当作本项目自有代码。
  NuGet 会在还原时拉取它们；如果发布环境不希望携带这些依赖，可以在宿主项目里排除对应的
  `SkiaSharp.Views.WindowsForms` 包，改用自己平台的 Skia surface/swapchain（核心 `SKCanvas` 接口不变）。
