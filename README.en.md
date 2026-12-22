# ![GPT-Prism](./docs/images/gpt-prism.svg)

<p align="center">
  <a href="./README.md">简体中文</a> · <strong>English</strong> · <a href="https://github.com/CoirRaincoat/GPT-Prism/releases">Releases</a> · <a href="./LICENSE">MIT</a>
</p>

**GPT-Prism** lets you change the background of the ChatGPT and Codex desktop app while keeping your colors, fonts, and text sizes. You can adjust how much of the background shows through the sidebar, message cards, and composer.

Our goal is to bring the frosted glass of Windows Terminal to your conversations. With a theme like Tokyo Night, you could see soft hints of the desktop through the dark blue background while the text and cursor stay sharp.

> [!NOTE]
> **Early development.** The source includes wallpaper features from the upstream project. Full-window Acrylic on Windows is planned. GPT-Prism has no standalone installer yet.

## What shows through the window?

| Background | What you see | Status |
| --- | --- | --- |
| Still image | A local PNG, JPEG, or WebP behind the conversation | Available in source |
| Live wallpaper | A muted video loop or a wallpaper from your local Wallpaper Engine library | Available in source on Windows |
| Windows Desktop Acrylic | A live, blurred view of the desktop and windows behind the entire app | Planned |

Wallpaper Engine scenes require a separate installation of SceneViewer. See the [upstream guide](https://github.com/CCDawn/Codex-Dynamic-Skin/blob/139202fd163ddbef3443c6166deb1926dc95b6da/README.en.md#use-wallpaper-engine-wallpapers).

### Keep your theme

The default **wallpaper-only mode** keeps the app’s colors and typography. The Windows manager gives you two independent controls.

- **Wallpaper reveal** adjusts the strength of the image or video. Lower it to bring back more of your theme’s base color when reading long replies.
- **Panel transparency** adjusts how much wallpaper shows through the sidebar, message cards, and composer. If the text in the composer is hard to read, lower this setting without dimming the whole wallpaper.

[Upstream slider demo](./docs/images/slider-demo.gif) · [Manager screenshot](./docs/images/screenshot-manager.png) · [Platform details](./docs/platforms.md)

## Plans for full-window Acrylic on Windows

The first goal for GPT-Prism is to support Windows **Desktop Acrylic**. A simple way to test it is to move a colorful window behind a conversation. The blurred colors should follow it across the chat area, title bar, and sidebar while text, icons, and code stay sharp.

We plan to test Chat, Work, and Codex views when maximizing, restoring, and switching focus. Switching back to a wallpaper or restoring the default appearance should also remove the native glass effect.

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
