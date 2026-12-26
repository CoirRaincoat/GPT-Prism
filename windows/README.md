# GPT-Prism Windows 工作台

<p align="center">
  <strong>中文</strong> · <a href="./README.en.md">English</a>
</p>

GPT-Prism 当前处于开发预览阶段，目标版本为 v0.1.0，尚未发布独立安装包。工作台通过本机回环 CDP 加载外观，在 Windows 11 上可使用系统 Acrylic。官方应用、签名和安装目录保持原样。上游的安装包和便携 EXE 不包含 GPT-Prism 的改动。

## 构建与启动

1. 准备 Windows x64、Git、Node.js 22 或更高版本和 .NET 8 SDK。为当前用户安装并启动一次 Microsoft Store 客户端（`OpenAI.Codex` 包中的 `app\ChatGPT.exe`）。
2. 按[项目首页的构建步骤](../README.md#从源码构建-windows-管理器)获取默认分支 `main` 的源码。在仓库根目录运行 `.\windows\app\build-manager.ps1`。默认执行 Windows 回归测试并对生成的程序进行自检。
3. 运行 `windows\dist\CodexDreamSkinManager.exe`。工作台内置壁纸运行时。要使用原生毛玻璃，请在 Windows 11 设置中开启透明效果。

## 工作台功能

- 添加 PNG、JPEG、WebP、MP4 或 WebM，或导入本机 Wallpaper Engine 工坊中的视频与[场景壁纸](#wallpaper-engine-场景壁纸)。暂不支持 Web 壁纸。
- 打开「参数台」单独启用毛玻璃，或对本地图片、视频和内置场景启用混合。[三条滑杆](../README.md#调节透明度)可分别调节壁纸、主题底色与面板。
- 普通 ChatGPT 窗口可以保留。Prism 复用自己的独立配置，首次可能需要登录。右上角 × 只收起到托盘。选择「恢复官方外观」、断开或退出前先保存输入。[窗口连接与恢复](../docs/native-glass.md#本地使用与恢复)

## 兼容脚本

以下命令供维护原有主题引擎和托盘快捷方式时使用，工作台用户无需运行。脚本使用 Windows PowerShell 5.1 和本机 Node.js 22 或更高版本。运行安装脚本前，请保存工作并退出客户端。

### 从源码安装

普通用户无需阅读本节。在 PowerShell 中进入仓库的 `windows` 目录，然后运行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\install-dream-skin.ps1
```

安装器会校验官方 Codex Store 包和 Node.js，保存可恢复的外观配置，并初始化本地主题仓库。默认还会创建这些快捷方式：

- `Codex 动态壁纸`：启动或重新应用壁纸。
- `Codex 动态壁纸 - 托盘控制`：打开系统托盘控制。
- `Codex 动态壁纸 - 恢复官方外观`：恢复官方外观并关闭已保存的 CDP 会话。

源码安装命令与日常快捷方式都使用 `RemoteSigned`，不会绕过系统或企业组策略。安装器会先校验运行时副本的 SHA-256，再仅对 `%LOCALAPPDATA%\CodexDreamSkin\engine` 中受管的 PowerShell 副本清除下载区标记。

如需使用自定义端口，可以在安装时传入 `-Port`。端口范围必须是 `1024` 到 `65535`。

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\install-dream-skin.ps1 -Port 9444
```

## 更新兼容脚本

先退出 Dream Skin 托盘并关闭 Codex，再更新仓库（`git pull`，或重新下载最新源码），然后重新运行上面的安装命令。安装器会原子替换受管运行时并重建快捷方式；当前主题、已保存主题和导入图片不会被删除。

## 通过快捷方式启动与验证

推荐从 `Codex 动态壁纸` 快捷方式启动。它发现 Codex 已经运行时会先询问是否重启。

命令行启动：

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\start-dream-skin.ps1 -PromptRestart
```

启动后运行验证脚本：

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\verify-dream-skin.ps1 `
  -ScreenshotPath "$env:TEMP\codex-dream-skin.png"
```

验证脚本会自动确认：

- CDP 端点只绑定本机回环地址，并且属于当前官方 Codex 包。
- 当前渲染页已经加载预期版本的皮肤。
- 原生侧栏和输入框仍然存在。
- 皮肤装饰层不会拦截鼠标事件。
- 当前为首页时，首页主题结构已经正确加载。

随后用生成的截图检查横向溢出和文字对比度，再分别在首页与普通任务页手动检查项目菜单和输入框交互。完整视觉检查项见 [`references/qa-inventory.md`](./references/qa-inventory.md)。

## 更换和保存主题

打开 `Codex 动态壁纸 - 托盘控制` 后可以：

- 更换 PNG、JPEG、WebP 背景图，或 MP4、WebM 动态壁纸。
- 使用「壁纸透出」滑杆调整覆盖在壁纸上的主题面板：100% 时视频保持原始画面，整页主题蒙层为零；设置会随主题持久化。
- 保存当前主题并从「已保存主题」切换。
- 暂停或继续显示皮肤。
- 重新应用主题，或完整恢复 Codex。

在 DreamSkin.cc 上，对包含完整三件套且通过审核的兼容主题点击“一键换肤”，浏览器会打开
`dreamskin://apply?version=...`。Windows 会显示原生确认框；确认后客户端只从固定的
`https://api.dreamskin.cc` 下载该版本，核对审核元数据、实际字节数和 SHA-256，再执行与手动 ZIP
导入相同的清单、图片与 Safe CSS 校验并切换主题。若当前没有可验证的皮肤会话，客户端会先启动或重启
Codex，并验证磁盘上的当前主题与可见主题一致；只有建立了可回滚的旧主题基线后，才会写入下载的新主题。
确认前请保存输入。链接不能指定任意下载地址、文件路径或命令，也不能静默应用；不完整的旧主题仍会被客户端拒绝。

导入图片必须是纯背景，不要使用包含窗口、侧栏、输入框、文字或按钮的效果截图。图片上限为 10 MB；宽或高不能超过 16384 像素，总像素不能超过 5000 万。

新的正式 Studio ZIP 必须包含 `manifest.json`、非空 `theme.json`、非空 `theme.css`、恰好一张 `background.webp|jpg|png`，并可选
带 `LICENSE.txt`、`manifest.sig`；文件直接位于根目录或只包一层主题目录。本地简化包也必须恰好包含
`theme.json`、`theme.css` 与其引用图片，且只应来自可信来源。压缩文件上限 32 MiB、最多
32 个条目、解压后最多 64 MiB；路径穿越、链接/reparse、嵌套压缩包和未注册文件会被拒绝。正式包还会
核对平台、最低客户端版本及清单中每个负载文件的大小与 SHA-256。Safe CSS 会在本机导入和每次应用时
复验，通过后只作用于 12 个注册部件；升级前已有的无 CSS legacy 主题仍可切换且不会注入额外 CSS。
预留签名当前不验证。导入只加入主题库，不会改动当前主题；重复内容不会再次写入。同 ID 的新版本会在确认
旧目录身份后原地更新；只有语义指纹完全一致的旧版 `-2`/`-3` 同族目录才会被清理，名称本身不能证明重复，
身份不明时会保留并拒绝覆盖。

也可从托盘选择“打开主题文件夹”，手动把已解压、且直接包含 `theme.json`、`theme.css` 与背景图的完整目录移动到
`%LOCALAPPDATA%\CodexDreamSkin\themes\`。重新打开托盘菜单后即可看到；不要再套一层目录。手动目录
不会经过 ZIP 导入器的归档校验，请只移动可信内容。

动态壁纸始终静音、循环且不拦截鼠标操作；Codex 页面隐藏时会暂停普通视频，并中止 Scene 在 Chromium 中的流读取，重新显示后再连接。视频上限为 128 MB，并通过有界 CDP 分块传入当前 renderer，不会上传到网络，也不会把整段视频嵌入启动脚本。Wallpaper Engine 的超 1080p 视频在首次应用时会生成本地 1080p 流畅代理，缓存位于 `%LOCALAPPDATA%\CodexDreamSkin\media-cache`；原 Workshop 文件不会被修改，仍会在每次刷新时校验。当前 MVP 不提供声音、播放列表或 Live2D。

## Wallpaper Engine 场景壁纸

在 GPT-Prism Windows 工作台中，先从 Steam 启动 Wallpaper Engine，确保场景和引擎位于同一个 Steam 库。在工作台的「Wallpaper Engine」中导入场景，选择壁纸卡片后点「应用到 Codex」。首次应用时页面可能刷新并回到首页，请先保存输入。直接应用失败时，工作台会尝试使用工坊静态预览图。调整取景需要实际渲染的画面。

- 已配置的外部 SceneViewer 优先。工作台依次查找 `CODEX_DREAM_SKIN_SCENE_VIEWER`、`%LOCALAPPDATA%\CodexDreamSkin\scene-runtime\SceneViewer.exe` 和工作台旁的 `scene-runtime\SceneViewer.exe`。与[上游](https://github.com/CCDawn/Codex-Dynamic-Skin/blob/139202fd163ddbef3443c6166deb1926dc95b6da/README.md#接入-wallpaper-engine)一样，Prism 不捆绑或下载此 GPL-3.0 组件。
- 未找到 SceneViewer 时，工作台核验正在运行的官方引擎的路径和签名，通过[官方命令行](https://help.wallpaperengine.io/en/functionality/cli.html#open-wallpaper)为场景打开单独的屏外窗口。只读取该窗口的画面，不采集桌面和聊天内容。Windows 自带的媒体组件在内存中编码，工作台通过带随机令牌的 `127.0.0.1` 地址将无声 H.264 视频流送入聊天窗口。
- 内置渲染器按场景画布比例和显示器物理像素选择尺寸，横屏最高 2560×1440，竖屏最高 1440×2560，编码目标为 15 fps。高分辨率编码初始化失败时会尝试较低档位。码率随像素量调整，不读取或覆盖 Wallpaper Engine 的桌面画质设置。屏外窗口可能出现在任务切换器中。
- 打开参数台的「原生毛玻璃」即可混合内置场景。拖动「壁纸浓度」实时预览，在 0% 时暂停页面播放，松手后保存。只有内置场景流支持与毛玻璃同时显示。外部 SceneViewer 沿用暂停与恢复流程。
- 渲染和编码会增加 CPU、GPU 和内存占用。页面隐藏时场景仍可能在后台渲染。静音仅指传入聊天窗口的视频，场景内的脚本和声音由 Wallpaper Engine 控制。

## 恢复与卸载快捷方式

恢复官方外观；如果 Codex 正在运行，确认后关闭并重新打开：

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\restore-dream-skin.ps1 `
  -RestoreBaseTheme -PromptRestart
```

如需同时删除动态壁纸工具创建的快捷方式，再增加 `-Uninstall`：

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\restore-dream-skin.ps1 `
  -RestoreBaseTheme -PromptRestart -Uninstall
```

`-RecoverConfigBackup` 用于明确恢复安装前的完整 `config.toml` 备份。它会先保存当前配置，只应在配置损坏且普通的 `-RestoreBaseTheme` 无法解决时使用。

## 文件与日志位置

| 用途 | 路径 |
|------|------|
| 工作台运行时 | `%LOCALAPPDATA%\GPT-Prism\manager-runtime\<version>` |
| 独立窗口配置 | `%LOCALAPPDATA%\GPT-Prism\native-glass-profile` |
| 毛玻璃偏好 | `%LOCALAPPDATA%\GPT-Prism\native-glass.json` |
| 动态壁纸状态根目录 | `%LOCALAPPDATA%\CodexDreamSkin` |
| 当前主题 | `%LOCALAPPDATA%\CodexDreamSkin\active-theme` |
| 已保存主题 | `%LOCALAPPDATA%\CodexDreamSkin\themes` |
| 导入图片归档 | `%LOCALAPPDATA%\CodexDreamSkin\images` |
| 会话状态 | `%LOCALAPPDATA%\CodexDreamSkin\state.json` |
| 注入器日志 | `%LOCALAPPDATA%\CodexDreamSkin\injector.log` |
| 注入器错误日志 | `%LOCALAPPDATA%\CodexDreamSkin\injector-error.log` |
| 验证日志 | `%LOCALAPPDATA%\CodexDreamSkin\verify.log` |
| Codex 配置 | `%USERPROFILE%\.codex\config.toml` |

更完整的平台路径说明见 [`../docs/platforms.md`](../docs/platforms.md)。

## 常见问题

### 找不到 Node.js

运行 `node --version`，确认版本为 22 或更高，并重新打开 PowerShell 让新的 `PATH` 生效。

### 找不到官方 Codex 包

运行：

```powershell
Get-AppxPackage -Name OpenAI.Codex
```

脚本只接受已注册的官方 Store 包，不会从任意可执行文件路径启动 Codex。

### 安装器要求关闭 Codex

关闭所有 Codex 窗口后再运行安装器。安装期间必须保持配置和应用状态稳定。

### 杀毒软件报告旧版托盘快捷方式

旧版托盘快捷方式同时使用隐藏 PowerShell 和 `ExecutionPolicy Bypass`，可能触发基于行为特征的 LNK 告警。不要直接加入白名单；更新源码并重新运行安装器，让快捷方式改用 `RemoteSigned`。如果新版仍然报警，请保留隔离状态，并在 Issue 中附上杀毒软件名称、版本、告警名称和快捷方式属性，不要上传密钥或私人数据。

### 端口被占用

没有显式指定 `-Port` 时，启动脚本会从默认端口 `9335` 开始寻找空闲端口。显式端口被其他进程占用时，改用另一个端口，不要关闭身份不明的监听进程。

### 验证找不到 CDP 端点

通过 `Codex 动态壁纸` 快捷方式启动 Codex，再运行验证脚本。普通 Codex 启动方式不会打开动态壁纸所需的调试会话。

Codex Store `26.715.10079.0` 起，owl runtime 可能把应用包激活参数转换为 `codex://` 路径。当前启动器会识别这一行为，并对同一个已验证 Store 包内的精确 `ChatGPT.exe` 尝试一次原始参数回退；不会修改文件或 WindowsApps 权限。

Issue #235 的实机结果已经确认两种独立失败：`26.715.10079.0` 的 WindowsApps ACL 会返回 `access-denied`；`26.721.3404.0` 可保留原始 CDP 参数，但 production runtime 仍不监听端口。两种结果都意味着当前 Codex/Windows 组合无法在项目安全边界内启用皮肤；该回退目前是安全诊断与回滚机制，不是对受影响 owl 版本的兼容性保证。不要接管 WindowsApps 所有权或修改官方包；请保留完整错误并关注 Issue #235 的上游兼容状态。

如果调试启动或可见渲染验证失败，启动器会先确认本轮启动的 Codex 已全部关闭，再只恢复本次改动且仍保持原值的外观键；较新的配置编辑会保留，不会被整份旧备份覆盖。marker/config 写入前会保存有界的 `preparing` 事务；进程被强制结束后，下次受锁操作会按写入前、预期写入值和当前值三方比较恢复。若无法确认 Codex 已关闭或安全完成恢复，一键换肤会保留当前主题文件和旧主题快照，不与仍在运行的应用竞争写入。此机制不代表受影响的官方 Codex 版本已经恢复 CDP 支持。

### Codex 更新后皮肤失效

重新运行安装器和启动快捷方式。脚本会重新发现当前注册的 Store 包，不依赖旧版本的可执行文件路径。

提交问题时请从仓库的 [Issue 提交页](https://github.com/CCDawn/Codex-Dynamic-Skin/issues/new/choose) 选择 Bug 模板，附上系统版本、Codex 来源、复现步骤和相关日志片段。请删除密钥、`auth.json`、中转 token 和私人对话内容。

## 安全边界

- CDP 只绑定 `127.0.0.1`，但没有身份认证；同一台电脑上的其他进程仍可能连接并读取或控制 renderer。
- 暂停主题或只停止 injector 不会关闭正在运行的 Codex 调试端口；执行带重启的完整恢复，或退出全部 Codex 后从官方普通入口重新打开，风险窗口才结束。
- 不修改官方 Codex 安装目录、WindowsApps、`app.asar` 或签名。
- 不写入 API Key、Base URL 或模型供应商配置。
- 恢复脚本只会控制经过包身份、进程路径和会话状态校验的 Codex 进程。
- 完整威胁模型与操作建议见 [`../SECURITY.md`](../SECURITY.md)。

维护者和代理使用的实现约束见 [`SKILL.md`](./SKILL.md)，运行时排错细节见 [`references/runtime-notes.md`](./references/runtime-notes.md)。
