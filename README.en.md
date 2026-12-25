# ![GPT-Prism](./docs/images/gpt-prism.svg)

<p align="center">
  <a href="./README.md">简体中文</a> · <strong>English</strong> · <a href="https://github.com/CoirRaincoat/GPT-Prism/releases">Releases</a> · <a href="./LICENSE">MIT</a>
</p>

**GPT-Prism** lets you change the background of the ChatGPT and Codex desktop app while keeping your colors, fonts, and text sizes. You can adjust how much of the background shows through the sidebar, message cards, and composer.

Our goal is to bring the frosted glass of Windows Terminal to your conversations. With a theme like Tokyo Night, you could see soft hints of the desktop through the dark blue background while the text and cursor stay sharp.

> [!NOTE]
> **Early development.** The Windows manager includes experimental Native Glass. Tests on the official client covered new chats, existing GPT conversations, side chats and switching away and back while a reply was streaming in the main chat. The original background can briefly reappear during navigation. See the [test results](./docs/native-glass-research.md). GPT-Prism has no standalone installer yet.

## What shows through the window?

| Background | What you see | Status |
| --- | --- | --- |
| Still image | A local PNG, JPEG, or WebP behind the conversation | Available in source |
| Live wallpaper | A muted video loop or a wallpaper from your local Wallpaper Engine library | Available in source on Windows |
| Windows Desktop Acrylic | Live, blurred colors from the window behind the app | Local preview · [Test coverage](./docs/native-glass.md) |

Wallpaper Engine scenes require a separate installation of SceneViewer. See the [upstream guide](https://github.com/CCDawn/Codex-Dynamic-Skin/blob/139202fd163ddbef3443c6166deb1926dc95b6da/README.en.md#use-wallpaper-engine-wallpapers).

### Keep your theme

The default **wallpaper-only mode** keeps the app’s colors and typography. The Windows manager gives you two independent controls.

- **Wallpaper reveal** adjusts the strength of the image or video. Lower it to bring back more of your theme’s base color when reading long replies.
- **Panel transparency** adjusts how much wallpaper shows through the sidebar, message cards, and composer. If the text in the composer is hard to read, lower this setting without dimming the whole wallpaper.

[Upstream slider demo](./docs/images/slider-demo.gif) · [Manager screenshot](./docs/images/screenshot-manager.png) · [Platform details](./docs/platforms.md)

## Try Native Glass on Windows

Enable transparency effects in Windows 11 and start the locally built manager. Click **Adjustments** to expand the controls for native glass, background transparency, wallpaper visibility and panel transparency in the same window. **No wallpaper is required** to set and save background transparency. The default is 75%. Turn on native glass to adjust the live window. The illustration is a preview.

On Windows 11 25H2 with client 26.1218.5643.0, a populated conversation showed blurred background colors through the transcript, message bubble, composer and footer. Native Glass can start in a half-screen or small window. Text colors, fonts and sizes follow the current theme.

With no ChatGPT window open, choose **Start and connect…**. If the workbench detects one unconnected window, choose **New window…** to keep it open, or save your work and choose **Restart…**. After confirmation, the manager waits for the original process to exit before starting, identifying and connecting the new window. You can also use the glass switch to confirm the operation and enable glass after connecting.

Prism reuses one separate profile. You may need to sign in on first use. Sign-in persisted across a restart in our test. The official client determines when a session expires. Save all drafts, including those in tray windows. If a verified Prism background instance holds the profile, the manager asks it to quit normally. If the profile remains busy, the connection stops.

**Turning off glass keeps the window and connection open.** You can click again during a change. The last choice takes effect. A local debugging port stays open while connected. The × button hides the workbench in the system tray. **Exit manager** in the tray quits without another prompt. Save your work before disconnecting, switching wallpapers or quitting the manager. These actions request closure of the separate window. See [usage and recovery](./docs/native-glass.md).

## Build the Windows manager

On Windows x64, install Git, Node.js 22 or later, and the .NET 8 SDK. Run these commands in PowerShell.

```powershell
git clone https://github.com/CoirRaincoat/GPT-Prism.git
Set-Location GPT-Prism
.\windows\app\build-manager.ps1
```

The [build script](./windows/app/build-manager.ps1) runs regression tests and a self-test by default. The output still uses the upstream name, `windows\dist\CodexDreamSkinManager.exe`. To apply a wallpaper, install the ChatGPT desktop app from the Microsoft Store and launch it once.

The current engine loads styles through a local debugging interface (CDP) and leaves the official app package intact. You may need to sign in again in a separate profile on first use. Choose the restore option in the manager to return to the app’s default appearance.

## Credits and license

GPT-Prism is an independent project based on [CCDawn / Codex-Dynamic-Skin](https://github.com/CCDawn/Codex-Dynamic-Skin), starting at [v1.10.2](https://github.com/CCDawn/Codex-Dynamic-Skin/commit/139202fd163ddbef3443c6166deb1926dc95b6da). Thanks to CCDawn and the contributors for the wallpaper manager, live backgrounds, and panel controls, and to the authors and contributors of [Fei-Away / Codex-Dream-Skin](https://github.com/Fei-Away/Codex-Dream-Skin) for the original desktop theme engine.

The code is available under the [MIT License](./LICENSE) with the upstream copyright notice preserved. Third-party assets in presets and demos belong to their respective owners. GPT-Prism is a community project with no affiliation to OpenAI.
