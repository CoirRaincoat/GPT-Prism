# ![GPT-Prism](./docs/images/gpt-prism.svg)

<p align="center">
  <strong>简体中文</strong> · <a href="./README.en.md">English</a> · <a href="https://github.com/CoirRaincoat/GPT-Prism/releases">版本发布</a> · <a href="./LICENSE">MIT</a>
</p>

**GPT-Prism** 是一款面向 ChatGPT 和 Codex 桌面端的外观工具。你可以保留习惯的配色、字体和字号，单独更换窗口背景，调节侧栏、消息卡片和输入框的透明度。

我们想把 Windows Terminal 里的毛玻璃效果带到聊天窗口。以 Tokyo Night 为例，理想的效果是让桌面色彩透过深蓝色背景，同时保持文字和光标清晰。

> [!NOTE]
> **项目处于早期开发阶段。** 当前源码包含上游的壁纸功能。Windows 全窗口实时毛玻璃仍在规划中，GPT-Prism 尚未发布独立安装包。

## 背景模式

| 背景 | 看到的效果 | 当前进度 |
| --- | --- | --- |
| 静态壁纸 | 在应用里铺一张本地图片，可用 PNG、JPEG 或 WebP | 已支持 |
| 动态壁纸 | 在窗口内播放静音循环视频，或选用本机的 Wallpaper Engine 壁纸 | Windows 已支持 |
| Windows 原生毛玻璃 | 透过整个应用窗口，实时看见后方桌面和其他窗口的模糊轮廓 | 计划开发 |

使用 Wallpaper Engine 场景壁纸需另行安装 SceneViewer。详见[上游的接入说明](https://github.com/CCDawn/Codex-Dynamic-Skin/blob/139202fd163ddbef3443c6166deb1926dc95b6da/README.md#接入-wallpaper-engine)。

### 保留自己的主题

默认的**壁纸独占模式**沿用桌面应用的配色和排版。Windows 管理器提供两个独立的滑杆。

- **壁纸浓度**控制图片或视频的显眼程度。阅读长文时，可以调低浓度，让背景更接近当前主题的底色。
- **面板透明度**控制侧栏、消息卡片和输入框能透出多少壁纸。如果只有输入框里的字难读，降低面板透明度即可，整张壁纸的亮度会保持不变。

[查看上游的滑杆演示](./docs/images/slider-demo.gif) · [管理器截图](./docs/images/screenshot-manager.png) · [各平台功能](./docs/platforms.md)

## Windows 原生毛玻璃的开发目标

我们计划通过 **Desktop Acrylic** 让窗口实时显示后方内容。在聊天窗口背后拖动一个彩色窗口，主聊天区、标题栏和侧栏下方的模糊色块应随之移动，文字、图标和代码始终清晰。

首轮验证将覆盖 Chat、Work 和 Codex 三个视图，检查窗口最大化、还原和切换焦点后的显示效果。切回壁纸或恢复默认外观时，应当一并撤销窗口材质。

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
