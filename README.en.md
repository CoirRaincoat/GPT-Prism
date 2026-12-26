# ![GPT-Prism](./docs/images/gpt-prism.svg)

<p align="center">
  <a href="./README.md">简体中文</a> · <strong>English</strong> · <a href="https://github.com/CoirRaincoat/GPT-Prism/releases">Releases</a> · <a href="./LICENSE">MIT</a>
</p>

**GPT-Prism** changes the background of your ChatGPT and Codex desktop conversations while keeping the app’s colors, fonts and text sizes. On Windows you can use native Acrylic on its own or combine it with a picture, a muted video or a Wallpaper Engine scene.

> [!NOTE]
> **v0.1.0 development preview** · [Build the Windows manager](#build-the-windows-manager) from the [`feat/native-glass` branch](https://github.com/CoirRaincoat/GPT-Prism/tree/feat/native-glass). GPT-Prism has no standalone installer yet. The Windows manager targets the registered Microsoft Store app with package name `OpenAI.Codex` and main executable `ChatGPT.exe`.

## Choose a background

| Effect | In the Windows manager |
| --- | --- |
| Glass alone | Open **Adjustments** and turn on **Native glass**. No wallpaper is required. |
| Picture or video | Add a PNG, JPEG, WebP, MP4 or WebM file, select it and click **Apply to Codex**. |
| Wallpaper over glass | With the managed wallpaper window open, turn on **Native glass** and drag **Wallpaper visibility**. |
| Wallpaper Engine scene | Start Wallpaper Engine from the same Steam library as the scene, then import and apply the scene in the manager. |

**Scene playback** uses your running copy of Wallpaper Engine. The built-in option captures only a separate off-screen scene window, leaving the desktop and conversations out of the stream. No separate SceneViewer installation is required. An existing external SceneViewer takes priority and its wallpaper pauses when glass turns on. If direct playback fails, the manager tries the static Workshop preview. Save drafts before the first load, which may refresh the page. [Quality, performance and compatibility](./windows/README.en.md#wallpaper-engine-scenes)

## Adjust transparency

Open **Adjustments**, drag a slider for a live preview and release it to save. The default wallpaper-only mode preserves your existing theme, including Tokyo Night.

| Control | What it changes |
| --- | --- |
| Wallpaper visibility | Drag left to fade the picture or video. At 0% the wallpaper disappears and video pauses. At 100% an opaque wallpaper hides the window behind it. |
| Background transparency | With glass on, drag right to reduce the theme tint underneath the wallpaper. The default is 75%. Windows controls the blur. |
| Panel transparency | Adjusts the sidebar, message bubbles and composer. Writing cards and code blocks have separate translucent fills to keep text readable. |

**Why can the desktop still be hard to see at 100%?** Background transparency controls only the theme tint. At 40% wallpaper visibility, the manager’s “Glass 60%” includes that tint. With background transparency at 75%, about 45% of the main area’s blend is left for the system material. That figure cannot predict how clearly a window behind the app will show through.

For comparison, start at 0% wallpaper visibility and raise it gradually. We verified glass alone in a real conversation. **A scene over glass can still obscure the window behind it.** We checked the layer settings and system material, but have yet to measure how much of the desktop shows through the combined result. [Test coverage and limitations](./docs/native-glass.md)

[Upstream slider demo](./docs/images/slider-demo.gif) · [Upstream manager screenshot](./docs/images/screenshot-manager.png) · [Platform details](./docs/platforms.md)

## Connect and restore

Enable transparency effects in Windows 11 and launch the manager. Native Glass works in half-screen and small windows. The client can reset its material during navigation. The original background can briefly reappear while Prism tries to restore Acrylic. [Navigation tests](./docs/native-glass-research.md)

1. **Connect a window.** Choose **Start and connect…** if no ChatGPT window is open. Choose **New window…** to keep your regular window. With one unconnected main window, you can also save your work and choose **Restart…**. Prism waits for the original process to exit before starting, identifying and connecting to the new window.
2. **Keep your session.** Prism reuses a separate profile. You may need to sign in the first time. Sign-in persisted across a restart in our test. The client controls when a session expires.
3. **Turn off effects or quit.** Turning off glass keeps the connection and managed wallpaper. The × button hides the manager in the tray. **Restore Codex** requests closure of the managed window and stops the associated services. **Exit manager** in the tray quits without another prompt. Changing wallpaper may also request closure of the current window. Save drafts before switching, disconnecting, restarting or quitting. [Usage and recovery](./docs/native-glass.md#本地使用与恢复)

## Build the Windows manager

On Windows x64, install Git, Node.js 22 or later, and the .NET 8 SDK. Run these commands in PowerShell.

```powershell
git clone --branch feat/native-glass https://github.com/CoirRaincoat/GPT-Prism.git
Set-Location GPT-Prism
.\windows\app\build-manager.ps1
```

The [build script](./windows/app/build-manager.ps1) runs regression tests and a self-test by default. The output still uses the upstream name, `windows\dist\CodexDreamSkinManager.exe`. To apply a wallpaper, install the ChatGPT desktop app from the Microsoft Store and launch it once.

The current engine loads styles through a local debugging interface (CDP) and leaves the official app package intact. See the [Windows guide](./windows/README.en.md) for requirements, profile paths and troubleshooting.

## Credits and license

GPT-Prism is an independent project based on [CCDawn / Codex-Dynamic-Skin](https://github.com/CCDawn/Codex-Dynamic-Skin), starting at [v1.10.2](https://github.com/CCDawn/Codex-Dynamic-Skin/commit/139202fd163ddbef3443c6166deb1926dc95b6da). Thanks to CCDawn and the contributors for the wallpaper manager, live backgrounds, and panel controls, and to the authors and contributors of [Fei-Away / Codex-Dream-Skin](https://github.com/Fei-Away/Codex-Dream-Skin) for the original desktop theme engine.

The code is available under the [MIT License](./LICENSE) with the upstream copyright notice preserved. Third-party assets in presets and demos belong to their respective owners. GPT-Prism is a community project with no affiliation to OpenAI.
