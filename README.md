<div align="center">

<img src="docs/assets/banner.svg" alt="聚焦搜索 FocusSearch" width="100%">

<br>

**Windows 上的 Spotlight 式效率入口** —— 一个组合键，打开应用、查找文件、直达设置、计算换算、翻剪贴板历史。

[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6?style=flat-square&logo=windows&logoColor=white)](https://github.com/MUXIIDEA/Global-Search/releases)
[![.NET](https://img.shields.io/badge/.NET-8-512BD4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Release](https://img.shields.io/github/v/release/MUXIIDEA/Global-Search?style=flat-square&color=2ea44f)](https://github.com/MUXIIDEA/Global-Search/releases)
[![Downloads](https://img.shields.io/github/downloads/MUXIIDEA/Global-Search/total?style=flat-square&color=0969da)](https://github.com/MUXIIDEA/Global-Search/releases)
[![License](https://img.shields.io/badge/license-MIT-blue?style=flat-square)](LICENSE)
[![Stars](https://img.shields.io/github/stars/MUXIIDEA/Global-Search?style=flat-square&color=f5c518)](https://github.com/MUXIIDEA/Global-Search/stargazers)

[**下载安装包**](https://github.com/MUXIIDEA/Global-Search/releases) · [功能](#功能) · [快捷键](#快捷键) · [性能](#性能) · [工作原理](#工作原理) · [从源码构建](#从源码构建) · [常见问题](#常见问题)

</div>

---

<!-- 截图位：录一段 5–10 秒的 GIF（呼出 → 输入拼音 → 回车打开应用）放到 docs/assets/demo.gif，
     然后取消下面这行注释。这是整个 README 里转化率最高的一块，优先补。
<div align="center"><img src="docs/assets/demo.gif" alt="演示" width="760"></div>
-->

## 为什么做这个

Windows 自带搜索慢、杂、还总想把你带去网页。macOS 的聚焦搜索（Spotlight）证明了另一条路：**本地、即时、键盘优先**。

聚焦搜索就是把这条路搬到 Windows 上，并且在两件事上较真：

- **快** —— 直接读 NTFS USN Journal 建索引，62 万个文件约 1.8 秒建完，查询 30–50 ms 返回。
- **好看** —— DWM 亚克力打底，液态玻璃开启时整块材质自己算：折射、景深、色散、边缘高光，不是简单的半透明模糊。

## 功能

| | |
|---|---|
| **应用启动**<br>按名称或拼音首字母找应用，回车即开；常用应用自动靠前。 | **文件搜索**<br>全盘索引，支持 `/pdf` 这类类型过滤；空格快速预览，Tab 进文件夹内继续搜。 |
| **系统设置直达**<br>搜「蓝牙」「显示器」直接跳到对应设置页，不用在设置里翻。 | **计算与换算**<br>算式、单位换算、货币换算（在线汇率，缓存 6 小时），输入即出结果。 |
| **剪贴板历史**<br>复制过的内容随时翻回来，含图片；浏览模式一键切换。 | **动作执行**<br>不只是「找」，还能直接「做」——命中动作后回车执行。 |
| **拼音检索**<br>中文名称支持全拼与首字母匹配，相关性排序而非简单包含。 | **液态玻璃材质**<br>凸透镜位移场折射 + 双层景深 + 色散 + 独立顶层边缘高光，圆角为连续曲率。 |

搜不到时有网页搜索兜底，不会让你对着空结果发呆。

## 快速开始

1. 到 [Releases](https://github.com/MUXIIDEA/Global-Search/releases) 下载安装包（自带 .NET 8 运行时，无需预装任何东西）。
2. 安装后程序常驻托盘，窗口默认隐藏。
3. 按下 **`Alt + 空格`**，开始输入。

> [!NOTE]
> 安装包未做代码签名，首次运行会被 SmartScreen 拦一下，选「更多信息 → 仍要运行」即可。
> 卸载只删程序文件，配置与使用记录保留在 `%APPDATA%\FocusSearch`，不会被清掉。

试试这些输入：

| 输入 | 效果 |
|---|---|
| 应用名的拼音或首字母 | 启动应用 |
| `/pdf` | 只看 PDF 文件 |
| 一个算式 | 直接给出结果 |
| 空输入时按 `↑` | 回到历史搜索 |

## 快捷键

| 动作 | 按键 |
|---|---|
| 打开 / 关闭 | `Alt + 空格`（可在设置中更换） |
| 打开结果 | `Enter` |
| 上一个 / 下一个结果 | `↑` / `↓` |
| 快速预览 | 选中结果后按 `空格` |
| 快速操作 | `Tab` |
| 显示完整路径 | 按住 `Ctrl` |
| 在资源管理器中查看 | `Ctrl + R` 或 `Ctrl + 双击` |
| 浏览模式 | `Ctrl + 1 / 2 / 3 / 4`（应用 / 文件 / 动作 / 剪贴板） |
| 类型过滤 | `/pdf` 这类写法 |
| 位置或应用内搜索 | 命中文件夹或应用后按 `Tab` |
| 回到历史搜索 | 输入框为空时按 `↑` |

## 性能

文件索引主方案是 NTFS USN Journal：全量走 `FSCTL_ENUM_USN_DATA`，增量走 `FSCTL_READ_USN_JOURNAL`。未提权、卷非 NTFS 或目标是普通目录时，自动降级为目录扫描。

实测（开发机，C 盘，约 62 万文件 + 14 万目录）：

| 方案 | 建索引耗时 |
|---|---|
| USN Journal | **约 1.8 秒** |
| 目录扫描（降级） | 约 45–80 秒 |

检索按 CPU 核数分片并行扫描，该规模下中英文查询均在 **30–50 ms**。索引只保存名称与父目录引用、路径按需还原，100 万文件规模估算约 145 MB 内存。

## 工作原理

```mermaid
flowchart LR
    HK["全局热键<br/>Alt + 空格"] --> UI["WPF 搜索窗口<br/>亚克力 + 液态玻璃"]
    UI --> QP["查询解析<br/>拼音 / 相关性排序"]
    QP --> P1["应用"]
    QP --> P2["文件"]
    QP --> P3["设置"]
    QP --> P4["计算换算"]
    QP --> P5["剪贴板"]
    QP --> P6["动作"]
    P2 --> IDX["文件索引<br/>USN Journal / 目录扫描"]
    QP -.-> WEB["网页搜索兜底"]
```

**材质是三层降级的**，保证在任何机器上都有得看：

| 系统 | 手段 |
|---|---|
| Windows 11 22H2+ | DWM 系统背景材质（亚克力） |
| Windows 11 初版 | DWM 云母效果 |
| Windows 10 1809+ | 亚克力模糊（未公开 API） |
| 其余 / 透明效果被关闭 | 纯色兜底 |

**液态玻璃**启用时会关掉 DWM 亚克力，整块窗口的材质改由自己算：

1. **折射** —— 把窗口当作凸透镜，预生成位移向量场贴图（中心不偏移、越靠边缘偏移越大），着色器按贴图偏移背景采样坐标。抓屏区域比窗口大一圈，边缘处采的是窗外真实内容，不会拉丝。
2. **景深** —— 背景抓两层（近景轻微模糊、远景模糊到目标半径），按位移长度混合：中心留一点清晰，边缘更糊。模糊半径按像素定义，窗口大小不影响强度。
3. **色散** —— R、B 通道以主偏移为中心对称错位，模拟不同波长的折射率差异。
4. **边缘高光** —— 单独铺在内容之上：外缘细镜面线 + 受光侧柔光 + 背光侧暗边，浅色主题另有一套更弱的强度。
5. **连续曲率圆角** —— 折射与高光共用一条超椭圆（n=5）形状：轴点处曲率为 0，与直边天然连续，四角不会出现折痕。
6. **材质分层** —— 搜索栏薄、结果区更雾、浮层更实，三层通透程度不同，列表文字才压得住背景。
7. **脏检测** —— 背景静止时跳过降采样与纹理上传，帧率自动降到约 4fps 只做检测；背景一动立刻回到 30fps，拖动窗口时 60fps。桌面不动时几乎不占 CPU。

开关在「设置 → 通用 → 液态玻璃」，默认开启；着色器编译失败、抓屏失败、抓屏排除失败、连续抓屏失败或系统关闭透明效果时自动退回纯亚克力，原因写入日志。

> [!IMPORTANT]
> 液态玻璃开启时，窗口可见期间无法被截图、录屏或屏幕共享捕获（这是抓取背景画面所必需的自排除机制）。介意的话在设置里关掉即可，亚克力效果不受影响。

更完整的实现细节与踩坑记录见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)，需求逐条对照见 [docs/需求对照.md](docs/需求对照.md)。

## 项目结构

```
src/
  FocusSearch.Core/    检索与数据层（无 UI 依赖）
    Models/            结果、查询、配置模型
    Text/              拼音与相关性匹配
    Search/            查询解析、算式、换算、排序
    Providers/         应用、设置、文件、计算、剪贴板、动作、网页兜底
    Index/             USN Journal 读取、文件索引、增量更新
    Clipboard/         剪贴板历史存储
    Config/            配置持久化
    Interop/           Win32 / COM 互操作
  FocusSearch.App/     WPF 主程序
    MainWindow.*       搜索窗口（材质、液态玻璃、动效、预览）
    SettingsWindow.*   设置面板
    Services/          热键、托盘、主题、剪贴板监听、液态玻璃
    Themes/            浅色 / 深色语义色表
installer/             Inno Setup 安装脚本
docs/                  架构说明、需求对照、图片资源
```

## 从源码构建

环境：Windows + .NET 8 SDK（打包安装程序另需 Inno Setup 6）。

仓库根目录提供了三个脚本，分别对应构建、运行与打包发布：

```
build.cmd   :: 构建
run.cmd     :: 启动（窗口默认隐藏，只在托盘留图标）
pack.cmd    :: 发布自包含版本并编译安装包
```

> 脚本里预设了开发机的 SDK 与缓存路径，在别的机器上改成自己的路径即可。
> 也可以直接用 `dotnet publish -c Release -r win-x64 --self-contained true` 产出自包含程序。
>
> 改这三个脚本时注意两点：必须用 CRLF 换行（`.gitattributes` 已锁定），且注释只能写 ASCII——cmd 按 GBK 解码 UTF-8 中文字节会吞掉后面的字符，整份脚本会散架。

## 路线图

- [ ] 代码签名（消除 SmartScreen 拦截，并解锁 `uiAccess`，让热键在管理员窗口前台时也有效）
- [ ] 索引拆为独立 Windows 服务，主程序不再需要提权
- [ ] 剪贴板历史迁移到 SQLite FTS5，支持内容全文检索
- [ ] 26 px 连续圆角（需分层窗口自绘，与系统圆角 / 阴影的取舍待定）
- [ ] 第三方动作扩展（类似 App Intents）

## 常见问题

<details>
<summary><b>为什么首次运行被 SmartScreen 拦截？</b></summary>
<br>
安装包未做代码签名。选「更多信息 → 仍要运行」即可。签名在路线图里。
</details>

<details>
<summary><b>文件搜索需要管理员权限吗？</b></summary>
<br>
不需要也能用，只是会从 USN Journal 降级为目录扫描，首次建索引慢一些（见<a href="#性能">性能</a>）。提权后自动走快速路径。
</details>

<details>
<summary><b>为什么截图 / 录屏拍不到搜索窗口？</b></summary>
<br>
液态玻璃需要抓取窗口背后的画面，窗口必须把自己排除出抓屏范围，副作用就是它在可见期间对截图与屏幕共享隐形。在「设置 → 通用」关掉液态玻璃即可恢复。
</details>

<details>
<summary><b>配置和数据存在哪？卸载会删吗？</b></summary>
<br>
都在 <code>%APPDATA%\FocusSearch</code>（设置、使用记录、日志、剪贴板图片）。卸载永不删除该目录，重装后一切照旧。
</details>

<details>
<summary><b>货币换算离线能用吗？</b></summary>
<br>
汇率来自在线接口并缓存 6 小时；离线且无缓存时会明确提示不可用，不会给出过期数字冒充实时。
</details>

## 参与贡献

欢迎 Issue 与 PR。提 bug 时请附上系统版本、复现步骤，以及 `%APPDATA%\FocusSearch\focussearch.log` 里的相关片段——材质降级、索引方案等关键状态都记在那里。详见 [CONTRIBUTING.md](CONTRIBUTING.md)。

## 许可证

[MIT](LICENSE) © MUXIIDEA

<div align="center">
<br>
<sub>如果它帮你省下了每天找东西的时间，点个 ⭐ 就是最好的回馈。</sub>
</div>
