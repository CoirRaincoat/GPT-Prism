# Native Glass · Windows 第一阶段

**目标版本 v0.1.0，待实机验证。** 在官方 ChatGPT / Codex 窗口里看到背后其他应用的实时模糊轮廓，同时保持 Tokyo Night 配色和文字清晰。先验证整窗效果，再做管理器集成。

遵守根目录 [AGENTS.md](../AGENTS.md)。本轮只在本地开发、构建、测试和记录结果。不要改版本、推送、开 PR、打标签、发布或覆盖上游已有安装。暂不做其他材质、跨平台移植、品牌改造或管理器重写。

## 1. 核对现状

- 检查分支和未提交修改。确认 Windows 构建号、系统透明效果、客户端版本、包身份与实际主窗口，勿仅凭进程名判断。记录可用的 Chat、Work、Codex 视图。
- 从 [启动逻辑](../windows/scripts/start-dream-skin.ps1)、[运行时](../runtime/renderer-inject.js)、[背景样式](../runtime/dream-skin.css) 和 [Windows 样式](../tools/windows-shell.css) 追踪 `wallpaper-only`、`full`、背景层及还原流程。核实 `opaqueWindows` 等配置在当前版本中是否生效，保留用户原值。
- 记录同一测试页面的前景色、代码高亮、字体、字号、字重、行高和字距。只读参考当前 Windows Terminal 配色、`opacity` 和 `useAcrylic`。保持现有主题文件、排版与交互，只调整必要的背景透明度和遮罩。

## 2. 先做可撤销的最小原型

依次检查 Windows 系统材质、Electron / Chromium 内容底色、HTML 根背景和各面板遮挡。每次只改变一个条件，记录现象和恢复结果。参考 [DWM 系统背景](https://learn.microsoft.com/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type) 与 [Electron 窗口材质](https://www.electronjs.org/docs/latest/api/browser-window#winsetbackgroundmaterialmaterial-windows)。分别验证目标窗口能否设置材质、内容区能否透出。不要假设页面脚本拥有主进程能力。

**实机对照实验**

1. 使用空白或合成测试会话。关闭应用内壁纸，在官方窗口后放置自动切换红、绿、蓝色块和细条纹的测试窗口，保持官方窗口在前台。
2. 对比关闭、启用、再次关闭三种状态。移动前窗、改变后窗内容并移走后窗。观察主聊天区、标题栏和侧栏。通过时，背景色块实时跟随，细条纹被模糊，前景文字和图标依然锐利。关闭后恢复基线。
3. 分开记录系统调用结果和用户能看到的效果。页面截图可能缺失系统合成层，优先核对实际桌面显示。仅在本地保留脱敏证据。

自建窗口只作对照。应用内 CSS 模糊、Mica、整窗降低不透明度、截图模拟、仅标题栏生效或接口返回成功均不能通过验收。禁止用持续抓屏生成背景。

若未通过，定位到具体层级并尝试其他允许的方案。实机不可用时完成可独立验证的工作，记录缺口和最小复现步骤。未验证核心效果前不添加可用开关，不宣称支持。

## 3. 验证通过后集成

- 在 [Windows 管理器](../windows/app/CodexDreamSkin.Manager/) 内分离窗口识别、材质控制、页面透明化和状态恢复。优先复用现有模块，使用事件驱动，避免高频轮询和全量重绘。
- 提供启用、停用、切回原壁纸和恢复官方外观。启用时暂停并隐藏图片、视频与场景层，记住用户原有选择。只展示经验证有效的调节项。区分已请求、已生效、未确认和降级状态。
- 覆盖首页、侧栏、主聊天区、标题栏、输入框及右侧面板。允许局部遮罩提升可读性。处理焦点变化、窗口重建、多窗口、多屏 DPI、系统关闭透明效果及节能降级。

## 4. 回归与交付

| 检查项 | 验收要求 |
| --- | --- |
| 视觉与交互 | 分视图复测色块实验。对比前后字体、字号和配色，检查长对话滚动、代码、公式、表格、菜单、文件预览和输入光标。 |
| 生命周期 | 最大化与全屏分别测试。检查还原、最小化、重启、异常退出后恢复以及多次切换，确认其他窗口不受影响。 |
| 壁纸与恢复 | 原有静态图、视频、Wallpaper Engine、透明度和主题切换仍可用。停用后无额外背景层、残留进程或配置污染。 |
| 性能 | 同一场景比较官方外观、静态壁纸和 Native Glass 的空闲 CPU、GPU、内存及拖动表现，只报告实测值。 |

从仓库根目录执行适用检查。修改共享运行时后先用 `node tools/sync-runtime-assets.mjs` 同步生成文件，检查差异。

```powershell
node tools/sync-runtime-assets.mjs --check
node --test tools/renderer-runtime.test.mjs
node windows/scripts/injector.mjs --check-payload
node macos/scripts/injector.mjs --check-payload
node linux/scripts/injector.mjs --check-payload
.\windows\app\build-manager.ps1 -SkipWindowsTests
```

最后一条仅用于构建和管理器自检。按 [CI](../.github/workflows/ci.yml) 分开核对 Windows 回归，检查 [测试脚本](../windows/tests/run-tests.ps1) 的子进程参数。按仓库执行策略要求运行允许的测试，受阻项单列。补充新功能的启停、失败回滚及窗口重建测试，保留原有壁纸断言。

交付前，若支持子任务，安排一名不继承开发对话的审查者依据仓库规则、本文、实际差异与脱敏证据独立复核，修复有效问题并复测。更新本文的实测结论和使用方法。仅在官方客户端实测通过后更新对应 README 状态。

用中文报告实现与改动文件、构建产物路径、操作和恢复步骤、官方包完整性、各项证据与剩余限制。逐项标记 `PASS`、`FAIL`、`BLOCKED` 或 `NOT TESTED`，区分环境受限与已证实的技术限制。详细实验过程可另记在 `docs/native-glass-research.md`。
