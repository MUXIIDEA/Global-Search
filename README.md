# 聚焦搜索（Windows 版）

按《Windows 版「聚焦搜索」1:1 复刻项目需求报告 v0.1》实现的桌面效率入口：
按一个组合键就能告诉电脑你想要什么——开应用、找设置、算式与换算、搜文件、剪贴板历史、动作执行。

技术路线：WPF / .NET 8（报告推荐的两条路线之一；本机没有 Rust 与 MSVC，Tauri 2 无法落地，故未采用）。

许可证：[MIT](LICENSE) · 安装包下载：[Releases](https://github.com/MUXIIDEA/Global-Search/releases)

## 运行

```bat
build.cmd            :: 构建（SDK 与 NuGet 缓存都在 E 盘）
run.cmd              :: 启动，窗口默认隐藏，只在托盘留图标
pack.cmd             :: 发布自包含版本并编译安装包
```

默认热键 **Alt + 空格**。托盘图标右键可打开、进入设置、退出。

自测（跑一遍六类能力并渲染窗口截图）：

```bat
run.cmd --selftest "E:\Global search\.selftest"
set FOCUSSEARCH_SELFTEST_ROOT=C:\      :: 可选：改用真实卷验证 USN 索引
```

## 安装包

编译好的安装包见 [Releases](https://github.com/MUXIIDEA/Global-Search/releases)，自带 .NET 8 运行时，直接安装即可。
想自己构建：

1. `dotnet publish -c Release -r win-x64 --self-contained true` 产出 `dist\app\`（约 148MB，245 个文件，`FocusSearch.exe` 是入口）；
2. Inno Setup 6.7.4 按 `installer\FocusSearch.iss` 编译出安装包。

`build.cmd` / `pack.cmd` 里预设了开发机的 SDK 与缓存路径（`E:\dotnet-sdk`、`E:\InnoSetup`），
在别的机器上按需改成自己的路径即可。

安装行为：

- 默认装到 `E:\Program Files\FocusSearch`，需要管理员权限；向导里可以改目录，也可以改成仅当前用户。
- 装「所有用户」时写 HKLM 的卸载项，开始菜单建「聚焦搜索」文件夹（程序 + 卸载），桌面快捷方式默认不建，可在向导里勾。
- 安装与卸载都会先请掉正在运行的实例（靠单实例互斥 `Global\FocusSearch.SingleInstance` 识别）。
- 卸载只删程序文件、快捷方式与卸载项；`%APPDATA%\FocusSearch` 里的配置、使用记录、剪贴板图片**一律保留**。
  早先脚本会弹窗问是否删除，实测静默卸载（`/SUPPRESSMSGBOXES`）会直接走「是」把数据删掉，
  这种不可逆风险不该留给卸载流程，所以改成永不删除。
- 安装包未做数字签名，首次运行会被 SmartScreen 拦一下，选「更多信息 → 仍要运行」。

重新打包：`pack.cmd`（需要 Inno Setup 6.7.4；语言包 `installer\languages\ChineseSimplified.isl` 随仓库一起带）。

## 目录

```
src/FocusSearch.Core/     检索与数据层（无 UI 依赖）
  Models/                 结果、查询、配置模型
  Text/                   拼音与相关性匹配
  Search/                 查询解析、算式求值、单位/货币换算、搜索引擎、使用频次
  Providers/              应用、系统设置、文件、计算、剪贴板、动作、网页兜底
  Index/                  USN Journal 读取、文件索引、增量更新
  Clipboard/              剪贴板历史存储
  Config/                 配置持久化
  Interop/                Win32 / COM 互操作
src/FocusSearch.App/      WPF 主程序
  MainWindow.*            搜索窗口（材质、液态玻璃、圆角、动效、预览、浮层）
  SettingsWindow.*        设置面板
  Services/               热键、托盘、图标缓存、主题、剪贴板监听、动作执行、液态玻璃
  Interop/                Win32 / COM 互操作、运行时 HLSL 编译
  Themes/                 语义色表（浅色 / 深色）与通用样式
  Assets/                 应用图标
installer/                Inno Setup 脚本与中文语言包
dist/                     打包产物（安装包、自包含程序）
docs/需求对照.md          FR-01 ~ FR-26 逐条对照
```

## 快捷键

| 动作 | 按键 |
| --- | --- |
| 打开或关闭 | Alt + 空格（可在设置中更换） |
| 打开结果 | Enter |
| 上一个 / 下一个结果 | ↑ / ↓ |
| 快速预览 | 选中结果后按空格（先按方向键选中，再按空格） |
| 快速操作 | Tab |
| 显示完整路径 | 按住 Ctrl |
| 在资源管理器中查看 | Ctrl + R 或 Ctrl + 双击 |
| 浏览模式 | Ctrl + 1 / 2 / 3 / 4（应用 / 文件 / 动作 / 剪贴板） |
| 类型过滤 | `/pdf` 这类写法 |
| 位置或应用内搜索 | 命中文件夹或应用后按 Tab |
| 回到历史搜索 | 输入框为空时按 ↑ |

## 索引

主方案是 NTFS USN Journal：全量走 `FSCTL_ENUM_USN_DATA`，增量走 `FSCTL_READ_USN_JOURNAL`，
需要管理员权限。未提权、卷不是 NTFS、或用户指定的是普通目录时，自动降级为目录扫描。

实测（本机，C 盘）：

| 方案 | 规模 | 建索引耗时 |
| --- | --- | --- |
| USN Journal | 约 62 万文件 + 14 万目录 | 约 1.8 秒 |
| 目录扫描（降级） | 同上 | 约 45 ~ 80 秒 |

检索按 CPU 核数分片并行扫描，62 万文件规模下中文与英文查询均在 30 ~ 50ms。

## 材质（毛玻璃）

窗口材质走报告第五章第二节的三层降级，探测结果会写进 `%APPDATA%\FocusSearch\focussearch.log`：

| 系统 | 手段 | 日志里的模式名 |
| --- | --- | --- |
| Win11 22H2+ | `DWMWA_SYSTEMBACKDROP_TYPE` = `DWMSBT_TRANSIENTWINDOW` | `acrylic-win11` |
| Win11 22000 | 未公开的 `DWMWA_MICA_EFFECT` | `mica-win11` |
| Win10 1809+ | 未公开的 `SetWindowCompositionAttribute` + `ACCENT_ENABLE_ACRYLICBLURBEHIND` | `acrylic-win10` |
| 其余 / 被抑制 | 纯色兜底（`FsWindowSolidBrush`） | `solid` |

以下情况会降级为纯色，并在日志里记下原因：系统关闭了「设置 → 个性化 → 颜色 → 透明效果」、
高对比度模式、远程桌面会话、系统版本低于 Win10 1809、DWM 调用返回失败。

三个实现要点（缺一个就看不到模糊）：

1. 窗口 `AllowsTransparency` 必须为 `false`，并把 WPF 渲染目标的清屏色设为透明。
2. 淡入淡出动画作用在内容层（`RootGrid.Opacity`）而不是 `Window.Opacity`——非透明窗口一旦改窗口透明度，
   WPF 会把它变成分层窗口，DWM 立刻停止合成材质。
3. 内容层只叠一层很淡的色罩（`FsWindowTintBrush`，约 25% 不透明度），否则模糊会被色罩盖掉。

验证材质必须抓真实屏幕（`CaptureScreen`）；自测里的 `RenderToPng` 走 `RenderTargetBitmap`，
只画 WPF 视觉树，拍不到系统合成的亚克力。

### 液态玻璃

DWM 亚克力只有均匀模糊，没有折射与高光。液态玻璃在它之上再叠一层自己算的效果，
原理与移动端常见的做法一致，分三步：

1. **折射**：把窗口当成一块凸透镜，生成一张位移向量场贴图——中心处光线与表面正交、不偏移，
   越靠近边缘偏移越大，背景被拉向中心。贴图 `RG` 编码 UV 偏移（`128 + 值/上限 × 127`），
   `B` 线性编码位移长度，着色器读回后偏移采样坐标。
2. **色散**：R、B 通道按偏移量反向错位，模拟不同波长的折射率差异。
3. **轮廓高光**：位移矢量越长越靠近边缘，超过阈值后按朝向叠加白色高光（光源在左上）。

实现位置：

| 文件 | 职责 |
| --- | --- |
| `Services/DisplacementMap.cs` | 生成圆角矩形凸透镜的位移向量场，按归一化坐标算，窗口缩放时重算分辨率即可 |
| `Services/LiquidGlassEffect.cs` | 着色器效果，参数内联进 HLSL 源码 |
| `Interop/HlslCompiler.cs` | 运行时用 `d3dcompiler_47.dll` 编译 HLSL（本机没有 `fxc.exe`） |
| `Services/BackdropCapture.cs` | 抓窗口背后的画面，两级降采样后作为折射背景 |
| `Services/LiquidGlassLayer.cs` | 把上面几样串成 30fps 的逐帧链路 |

落地时踩过的坑：

- WPF 的 `ShaderEffect` 只吃 `ps_2_0`。`ps_3_0` 能编译通过，但渲染输出全零。
- 着色器的采样器必须全部用 `RegisterPixelShaderSamplerProperty` 显式注册，隐式输入在实测中返回全透明。
- 窗口要先用 `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 把自己排除出抓屏，否则抓回来的是窗口自己。
  代价是**窗口可见期间截图、录屏、屏幕共享都拍不到它**，窗口隐藏时恢复。
- 背景缩小 8 倍后由着色器双线性放大，就是一层均匀模糊，比在着色器里做多次采样便宜得多。
  一次性缩 8 倍会混叠出横向条纹，所以分两级（半分辨率抓屏 → 再缩到 1/8）。
- 空态搜索框只有 52 高，30 像素的斜面会占满整条，位移场按短边的 30% 封顶，折射同步缩放。

开关在「设置 → 通用 → 液态玻璃」，默认开启。着色器编译失败、首次抓屏失败、或系统关掉了透明效果时，
自动退回 DWM 亚克力，原因写进 `focussearch.log`。

## 已知限制与偏差

- **材质**：DWM 亚克力之上叠了液态玻璃（折射、色散、轮廓高光），着色器编译失败或系统关闭透明效果时退回纯亚克力，
  远程桌面等场景降级为纯色。液态玻璃开启时窗口可见期间无法被截图、录屏、屏幕共享捕获，可在设置中关闭。
- **圆角**：使用系统圆角（约 8dp）。报告建议的 26px 连续圆角需要分层窗口自绘，会同时失去系统圆角与阴影，故未采用。
- **索引服务**：报告建议索引做成独立 Windows 服务以避免主程序提权；当前索引在主进程内后台构建，未提权时降级。
- **UIAccess**：未做代码签名与 `uiAccess` 声明，前台是管理员窗口时热键可能失效。
- **内存**：索引只保存名称与父目录引用，路径按需还原；100 万文件规模下实测估算约 145MB，高于报告 120MB 的目标值。
- **剪贴板历史与内容检索**：使用内存列表 + JSON 落盘，未采用报告建议的 SQLite FTS5。
- **货币换算**：依赖在线汇率（open.er-api.com，缓存 6 小时），离线时明确提示不可用。
- **未实现**：代码签名、Siri 建议类联网卡片、App Intents 式第三方动作、文件对话框接管。

配置与运行日志位于 `%APPDATA%\FocusSearch`（`settings.json`、`usage.json`、`focussearch.log`、剪贴板图片目录）。
