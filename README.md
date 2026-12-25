# ![GPT-Prism](./docs/images/gpt-prism.svg)

<p align="center">
  <strong>简体中文</strong> · <a href="./README.en.md">English</a> · <a href="https://github.com/CoirRaincoat/GPT-Prism/releases">版本发布</a> · <a href="./LICENSE">MIT</a>
</p>

**GPT-Prism** 是一款面向 ChatGPT 和 Codex 桌面端的外观工具。你可以保留习惯的配色、字体和字号，单独更换窗口背景，调节侧栏、消息卡片和输入框的透明度。

我们想把 Windows Terminal 里的毛玻璃效果带到聊天窗口。以 Tokyo Night 为例，理想的效果是让桌面色彩透过深蓝色背景，同时保持文字和光标清晰。

> [!NOTE]
> **项目处于早期开发阶段。** Windows 管理器已加入实验性的原生毛玻璃。官方客户端实测覆盖新聊天页、普通 GPT 对话、侧边聊天，以及主对话生成期间切走再返回。切页时原背景仍可能短暂出现。详见[测试记录](./docs/native-glass-research.md)。GPT-Prism 尚未发布独立安装包。

## 背景模式

| 背景 | 看到的效果 | 当前进度 |
| --- | --- | --- |
| 静态壁纸 | 在应用里铺一张本地图片，可用 PNG、JPEG 或 WebP | 已支持 |
| 动态壁纸 | 在窗口内播放静音循环视频，或选用本机的 Wallpaper Engine 壁纸 | Windows 已支持 |
| Windows 原生毛玻璃 | 实时显示窗口后方的模糊色彩 | 本地实验版，见[实测范围](./docs/native-glass.md) |

使用 Wallpaper Engine 场景壁纸需另行安装 SceneViewer。详见[上游的接入说明](https://github.com/CCDawn/Codex-Dynamic-Skin/blob/139202fd163ddbef3443c6166deb1926dc95b6da/README.md#接入-wallpaper-engine)。

### 保留自己的主题

默认的**壁纸独占模式**沿用桌面应用的配色和排版。Windows 管理器提供两个独立的滑杆。

- **壁纸浓度**控制图片或视频的显眼程度。阅读长文时，可以调低浓度，让背景更接近当前主题的底色。
- **面板透明度**控制侧栏、消息卡片和输入框能透出多少壁纸。如果只有输入框里的字难读，降低面板透明度即可，整张壁纸的亮度会保持不变。

[查看上游的滑杆演示](./docs/images/slider-demo.gif) · [管理器截图](./docs/images/screenshot-manager.png) · [各平台功能](./docs/platforms.md)

## 试用 Windows 原生毛玻璃

在 Windows 11 上打开系统透明效果，启动本地构建的管理器。点击工作台顶部的**参数台**，在当前窗口调整毛玻璃、背景透明度、壁纸浓度和面板透明度。**无需添加壁纸**即可调整并保存背景透明度，默认 75%。开启毛玻璃后可以实时调节。工作台插画仅用于示意。

在 Windows 11 25H2 与官方客户端 26.1218.5643.0 上，已用有消息的真实对话验证正文、消息气泡、输入框和底栏能透出模糊的后窗颜色。半屏和小窗可直接开启。文字颜色、字体和字号沿用原主题。

工作台会识别已打开的 ChatGPT 主窗口。没有窗口时可选「启动并连接…」。只有一个未连接的主窗口时，可选「另开并连接…」保留它，或保存工作后选「重启并连接…」。确认重启后，管理器会等原进程完全退出，再启动、识别并连接新窗口。直接点击毛玻璃开关也可以确认上述操作并在连接后开启效果。

Prism 固定使用同一个独立配置，首次可能需要登录。已实测同一配置重启后保留登录，登录是否有效由官方客户端决定。连接前请保存工作，包括托盘中的草稿。占用此配置的旧 Prism 后台实例会收到正常退出请求，配置未释放时停止连接。

**关闭毛玻璃会保留连接和窗口。** 切换中可以再次点击，按最后一次选择生效。连接期间会使用本机调试端口。右上角的 × 将工作台收起到托盘。托盘中的「退出管理器」直接退出，无二次确认。断开连接、切换壁纸或退出管理器前请保存工作，这些操作会请求关闭独立窗口。详见[使用与恢复](./docs/native-glass.md)。

## 从源码构建 Windows 管理器

准备 Windows x64、Git、Node.js 22 或更高版本及 .NET 8 SDK。在 PowerShell 中运行以下命令。

```powershell
git clone https://github.com/CoirRaincoat/GPT-Prism.git
Set-Location GPT-Prism
.\windows\app\build-manager.ps1
```

[构建脚本](./windows/app/build-manager.ps1)默认执行回归测试和程序自检。输出文件沿用上游名称 `windows\dist\CodexDreamSkinManager.exe`。要应用壁纸，请先安装并启动一次 Microsoft Store 版 ChatGPT 桌面应用。

当前引擎通过本机调试接口（CDP）加载样式，不修改官方安装包。首次启用时可能需要在独立配置中重新登录。要撤销外观改动，在管理器中选择「恢复官方外观」。

## 致谢与许可

GPT-Prism 基于 [CCDawn / Codex-Dynamic-Skin](https://github.com/CCDawn/Codex-Dynamic-Skin) 独立开发，起点为 [v1.10.2](https://github.com/CCDawn/Codex-Dynamic-Skin/commit/139202fd163ddbef3443c6166deb1926dc95b6da)。感谢 CCDawn 和贡献者提供壁纸管理、动态背景与面板透明度功能，也感谢原始项目 [Fei-Away / Codex-Dream-Skin](https://github.com/Fei-Away/Codex-Dream-Skin) 的作者和贡献者奠定桌面主题引擎的基础。

代码遵循 [MIT 许可证](./LICENSE)，保留上游版权声明。预设和演示中的第三方素材归各自权利人所有。GPT-Prism 由社区独立维护，与 OpenAI 无隶属关系。
