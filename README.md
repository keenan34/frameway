# Frameway

For daily use on Windows, follow the [Frameway Dev setup guide](FRAMEWAY-DEV.md). This build opens without a terminal, supports Vulkan acceleration for Whisper captions, and registers separately in Windows Default Apps.

A fast, good-looking Windows 11 player for photos and big camera footage. It plays 4K, 6K and 10-bit files smoothly with the GPU, lets you browse folders of clips, preview log footage with a LUT, and make AI captions entirely on your own PC.

Built with .NET 8, the [mpv](https://mpv.io) engine, [FFmpeg](https://ffmpeg.org) and [whisper.cpp](https://github.com/ggml-org/whisper.cpp).

## Features

**Playback**
- GPU playback through mpv (Direct3D 11, hardware decoding when your graphics card supports the format, CPU decoding otherwise)
- Windows 11 style glass controls in one panel at the bottom; they fade away after about two seconds and come back when you move the mouse
- Timeline with hover time, frame stepping, playback speed, volume up to 150%, borderless full screen
- Scroll the mouse wheel to move through every photo and video in the folder; a strip of thumbnails shows where you are
- Photos get a simpler control set and a five-second slideshow

**Color, for camera footage**
- Color in two layers: a built-in Panasonic V-Log to Rec.709 conversion with a film-style highlight roll-off, and a look LUT on top (any `.cube`). Use either or both; one click (or B) compares with the original. LUTs you load stay in the list (hover one and click × to take it off; the file stays on your PC), and your choice stays the way you left it, even after a restart
- Adjust panel with exposure in third stops, contrast, saturation and look LUT strength (0 to 100%), with or without a LUT (handy for bringing down overexposed log footage)
- Framing guides (16:9, 9:16, 4:5, 2.39:1), anamorphic desqueeze, rotate, zoom and pan
- Clip info: resolution, codec, pixel format, frame rate, bitrate, decoder, dropped frames, when it was recorded or taken, and where (if the phone or camera saved a location)

**Media explorer**
- Browse folders and drives inside the app; folders show a contact sheet of their first four clips
- Clickable path, Up/Backspace, sort by name, date or type; picking a clip plays that folder as a playlist
- A size slider for the thumbnails, and a filter to show only videos, only photos or one file type (such as MOV)
- High-quality thumbnails made from the files themselves, several at a time, cached for next time
- Hidden, system and macOS `._` files are skipped

**Frameway Edit, for a quick cut**
- Press `E` (or the pencil) while watching: the clip opens on a timeline at the same moment, with its folder in Media
- Cut, trim, move, split at the playhead, ripple delete, snap, undo; video and its sound stay linked until you unlink them
- Two picture tracks (picture-in-picture with opacity, scale and position) and two sound tracks with volume, pan, mute, solo and meters
- Speed (0.25x to 4x), fades, titles, and per-clip color: camera log profiles (Panasonic V-Log, Sony S-Log3, ARRI LogC3, Apple Log), exposure, contrast, highlights, shadows, warmth, tint, saturation, hue and a look LUT
- Export page with presets (YouTube 4K, Instagram Reel and 4:5, small file, ProRes archive): MP4 H.264 or H.265 (8- or 10-bit), MOV ProRes (Proxy to HQ), WebM VP9, or sound only (WAV, MP3); CPU or NVIDIA GPU encoding; constant quality or a target bitrate with one or two passes; speed, size, frame rate and sound settings, with an estimated file size
- Projects save themselves, and editing the same clip again picks up where you left off
- Built from [CutLite](#credits); its project files, color math and export match CutLite exactly (checked by the tests)

**AI captions, made on your PC**
- Press `C` and Whisper (large-v3-turbo) transcribes the clip locally: no account, no upload, no tokens
- On NVIDIA GPUs a minute of audio takes about a second; other PCs use FFmpeg on the CPU (slower than real time)
- Hollywood-standard look by default (white Arial with outline and shadow), with any font, bold, italic, color, size, outline, shadow or a dark box
- Captions are saved and come back next time you open the clip

**Also:** save a frame as a JPEG of at most 2 MB, favorites, subtitle and audio track selection, review proxies for heavy footage, and file associations that keep Windows' own type names (“MP4 Video”, not “Frameway Video”).

## Microsoft Store

Frameway is on the Microsoft Store as [Frameway](https://apps.microsoft.com/detail/9PDFJ66X0STV) (Store ID `9PDFJ66X0STV`). The Store version is signed by Microsoft, so it installs and runs with Smart App Control on, and it updates itself. Its captions run on any graphics card with Vulkan (NVIDIA, AMD or Intel), with FFmpeg on the CPU as the fallback.

## Build it yourself

You need **Windows 10 or 11 (x64)**, the **[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)** and **[Git](https://git-scm.com)**. Then, in PowerShell:

```powershell
git clone https://github.com/keenan34/frameway.git
cd frameway
.\build.ps1
.\Release\Frameway.exe
```

The first build downloads the mpv engine (about 31 MB) and FFmpeg (about 240 MB) into `deps\`; later builds reuse them.

To build the installer too:

```powershell
.\build.ps1 -Installer
```

That creates `Setup\Frameway-Setup.msi`, a per-user install (no administrator rights needed) with Start menu and desktop shortcuts and file associations for common photo and video formats. Open Windows Settings > Apps > Default apps if you want Frameway to be the default player.

To build the Microsoft Store package (needs the [Windows SDK](https://developer.microsoft.com/windows/downloads/windows-sdk/) for `makeappx` and `makepri`):

```powershell
.\build.ps1 -Msix
```

That creates `Setup\Frameway.msix` with the identity in `Package\identity.json`, ready to upload in Partner Center, which signs it. The listing text and submission notes are in `Package\Store\`. Add `-TestSign` to sign it with a local test certificate so you can install it yourself (with Smart App Control off).

If PowerShell refuses to run the script, allow local scripts for this session first:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
```

### Smart App Control

Builds you make yourself are not code-signed. If **Smart App Control** is on (Windows Security > App & browser control), Windows will block them, because it only allows signed apps or apps it has seen on many PCs. Either install Frameway from the Microsoft Store instead, or turn Smart App Control off.

## Keyboard shortcuts

| Key | Action |
| --- | --- |
| Space | Play or pause (photos: start or stop the slideshow) |
| ← → or mouse wheel | Previous or next item |
| J / L | Back or forward 5 seconds |
| , / . | Step one frame |
| ↑ / ↓ | Volume |
| M | Mute |
| Enter or double-click | Full screen |
| Esc | Leave full screen or the explorer |
| G | Media explorer |
| Backspace | Up one folder (in the explorer) |
| T | Show or hide the thumbnail strip |
| F | Favorite |
| I | Clip info |
| B | LUT on or off |
| A | Exposure, contrast and saturation |
| [ / ] | Exposure down or up a third of a stop |
| C | Captions (made the first time) |
| E | Edit the clip in Frameway Edit |
| S | Save frame as JPEG |
| R / Shift+R | Rotate 90° right / left (stays for the next photos and videos) |
| Ctrl + wheel, then drag | Zoom and pan |
| 0 | Fit to window |
| Ctrl + O | Open files |

Right-click the picture for color tools, framing guides and desqueeze.

You can also start Frameway straight in the explorer: `Frameway.exe --browse "D:\Footage"`.

## Where things are stored

Everything Frameway keeps is under `%LOCALAPPDATA%\Frameway`:

| Folder or file | What it holds |
| --- | --- |
| `settings.json` | Volume, favorites, recent files, caption style and other preferences |
| `Previews\` | Thumbnail cache (trimmed to about 512 MB) |
| `Captions\` | Captions you have made |
| `Models\` | The Whisper speech model (about 550 MB, downloaded the first time you make captions) |
| `Whisper\` | The NVIDIA GPU captioner (about 700 MB download, only on PCs with an NVIDIA GPU) |

Your original files are never modified.

## Project layout

| File | What it does |
| --- | --- |
| `Program.cs` | Startup, settings, opening files, playback, full screen |
| `Chrome.cs` | Glass controls layout, media explorer, actions |
| `Controls.cs` | Mouse and keyboard, menus, frame saving |
| `Captions.cs` | Whisper captions and caption style |
| `Editor.cs`, `Edit\`, `UI\EditorView.xaml` | Frameway Edit: project model, color, preview, sound mixer, export and the editor page |
| `Tests\` | Test runner (`dotnet run --project Tests`); compares the editor with CutLite's JavaScript when Node and CutLite are present |
| `Thumbnails.cs` | Thumbnail pipeline and cache |
| `Engine.cs` | The mpv wrapper and the built-in V-Log LUT |
| `UI\` | WPF views, theme and controls (Windows 11 Fluent style) |
| `Installer.wxs` | WiX installer definition |
| `Package\` | Microsoft Store package: manifest, logos, identity and listing text |
| `GpuCaptions\` | Vulkan caption helper (Whisper.net), bundled in the Store package |
| `Check.cs`, `MakeSamples.ps1` | Self-test mode (`Frameway.exe --test <folder>`) and synthetic test clips |

## Credits

Frameway stands on these open-source projects:

- [mpv](https://mpv.io), built by [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake): playback
- [FFmpeg](https://ffmpeg.org), built by [Gyan Doshi](https://www.gyan.dev/ffmpeg/builds/): thumbnails, frame saving, CPU captions
- [whisper.cpp](https://github.com/ggml-org/whisper.cpp) and OpenAI's [Whisper](https://github.com/openai/whisper) models: captions
- CutLite (the author's own editor): the editing model, color pipeline and export that Frameway Edit is built from
- [NAudio](https://github.com/naudio/NAudio): sound output in the editor
- [.NET](https://dotnet.microsoft.com) and [WiX Toolset](https://wixtoolset.org)

## License

Frameway is free software under the [GNU General Public License v3.0](LICENSE). You can use, study, change and share it; if you share a changed version, it has to stay under the same license with its source available. The mpv and FFmpeg builds it uses are GPL-licensed as well.
