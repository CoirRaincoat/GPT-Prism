# ![GPT-Prism](./docs/images/gpt-prism.svg)

<p align="center">
  <strong>简体中文</strong> · <a href="./README.en.md">English</a> · <a href="https://github.com/CoirRaincoat/GPT-Prism/releases">版本发布</a> · <a href="./LICENSE">MIT</a>
</p>

**GPT-Prism** 让你为 ChatGPT 和 Codex 桌面端的对话窗口换背景，同时保留原有配色、字体和字号。在 Windows 上，你可以单独开启原生毛玻璃，也可以叠加图片、静音视频或 Wallpaper Engine 场景。

> [!NOTE]
> **v0.1.0 开发预览** · 当前功能在 [`feat/native-glass` 分支](https://github.com/CoirRaincoat/GPT-Prism/tree/feat/native-glass)，请[从源码构建](#从源码构建-windows-管理器)。GPT-Prism 尚未发布独立安装包。Windows 工作台面向已注册的 Microsoft Store 客户端（包名 `OpenAI.Codex`，主程序 `ChatGPT.exe`）。

## 选择背景

| 想要的效果 | 在 Windows 工作台中的操作 |
| --- | --- |
| 只用毛玻璃 | 打开「参数台」并启用「原生毛玻璃」，无需导入壁纸 |
| 只用图片或视频 | 添加 PNG、JPEG、WebP、MP4 或 WebM，选中后点「应用到 Codex」 |
| 壁纸叠加毛玻璃 | 在受管壁纸窗口中打开「原生毛玻璃」，拖动「壁纸浓度」预览 |
| Wallpaper Engine 场景 | 从同一 Steam 库启动 Wallpaper Engine，在工作台导入场景并应用 |

选择 **Wallpaper Engine 场景**时，工作台使用本机正在运行的 Wallpaper Engine。工作台内置的播放方式只采集单独的屏外场景窗口，不采集桌面或对话。无需另装 SceneViewer。若已配置外部 SceneViewer，工作台会优先使用它。此时开启毛玻璃会暂停壁纸。直接应用失败时，工作台会尝试显示工坊静态预览图。首次载入可能刷新页面，请先保存草稿。[画质、性能和兼容性](./windows/README.md#wallpaper-engine-场景壁纸)

## 调节透明度

打开**参数台**，拖动滑杆实时预览，松开后保存。默认的壁纸独占模式保留客户端主题，例如 Tokyo Night。

| 参数 | 如何调整 |
| --- | --- |
| 壁纸浓度 | 向左拖，图片或视频变淡。降到 0% 时隐藏壁纸并暂停视频。调到 100% 时，不透明的壁纸会挡住后窗。 |
| 背景透明度 | 开启毛玻璃后，向右拖可减淡壁纸下方的主题底色。默认 75%。Windows 控制模糊程度。 |
| 面板透明度 | 调节侧栏、消息气泡和输入框的底色。写作卡片与代码框使用独立的半透明底色，文字保持清晰。 |

**为什么调到 100% 还看不清桌面？** 背景透明度只控制主题底色。比如壁纸浓度为 40% 时，参数台显示的「毛玻璃 60%」还包含这层底色。若背景透明度为 75%，主区约有 45% 留给系统材质。这个比例不能预测屏幕上能看清多少后窗内容。

若要对比，先把壁纸浓度调到 0%，再逐渐调高。纯毛玻璃已在实际对话中验证。**场景壁纸与毛玻璃同时开启时，后窗仍可能看不明显。** 当前已核对图层参数与系统材质，混合后的实际透光效果仍待验证。[实测记录与限制](./docs/native-glass.md)

[上游滑杆演示](./docs/images/slider-demo.gif) · [上游管理器截图](./docs/images/screenshot-manager.png) · [平台对照](./docs/platforms.md)

## 连接与恢复

在 Windows 11 上开启系统透明效果后启动工作台。半屏和小窗均可直接启用毛玻璃。切换对话时，官方客户端可能重置材质，工作台会尝试恢复，期间仍可能短暂露出原背景。[切页测试记录](./docs/native-glass-research.md)

1. **连接窗口**。没有 ChatGPT 窗口时选「启动并连接…」。要保留当前普通窗口，选「另开并连接…」。只有一个未连接的主窗口时，也可以先保存工作，再选「重启并连接…」。工作台确认原进程退出后才启动、识别并连接新窗口。
2. **保留登录**。Prism 复用同一个独立配置。首次可能需要登录。实测同一配置重启后仍已登录，会话有效期由客户端决定。
3. **停用或退出**。关闭毛玻璃会保留连接和受管壁纸。右上角 × 将工作台收起到托盘。「恢复官方外观」会请求关闭受管窗口并停止相关服务。托盘的「退出管理器」没有二次确认。切换壁纸时也可能请求关闭原窗口。断开、重启、切换或退出前请保存草稿。[使用与恢复](./docs/native-glass.md#本地使用与恢复)

## 从源码构建 Windows 管理器

准备 Windows x64、Git、Node.js 22 或更高版本及 .NET 8 SDK。在 PowerShell 中运行以下命令。

```powershell
git clone --branch feat/native-glass https://github.com/CoirRaincoat/GPT-Prism.git
Set-Location GPT-Prism
.\windows\app\build-manager.ps1
```

[构建脚本](./windows/app/build-manager.ps1) 默认执行回归测试和程序自检。输出文件沿用上游名称 `windows\dist\CodexDreamSkinManager.exe`。要应用壁纸，请先安装并启动一次 Microsoft Store 版 ChatGPT 桌面应用。

当前引擎通过本机调试接口（CDP）加载样式，不修改官方安装包。[Windows 使用说明](./windows/README.md) 列出了运行要求、配置路径和故障排查步骤。

## 致谢与许可

GPT-Prism 基于 [CCDawn / Codex-Dynamic-Skin](https://github.com/CCDawn/Codex-Dynamic-Skin) 独立开发，起点为 [v1.10.2](https://github.com/CCDawn/Codex-Dynamic-Skin/commit/139202fd163ddbef3443c6166deb1926dc95b6da)。感谢 CCDawn 和贡献者提供壁纸管理、动态背景与面板透明度功能，也感谢原始项目 [Fei-Away / Codex-Dream-Skin](https://github.com/Fei-Away/Codex-Dream-Skin) 的作者和贡献者奠定桌面主题引擎的基础。

代码遵循 [MIT 许可证](./LICENSE)，保留上游版权声明。预设和演示中的第三方素材归各自权利人所有。GPT-Prism 由社区独立维护，与 OpenAI 无隶属关系。
