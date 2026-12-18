# Frameway Dev

Open **Frameway Dev** from the desktop or Start menu. To select it for individual file types, open Settings → Apps → Default apps and search for Frameway Dev. The Dev registrations leave existing choices alone.

## Update

Close Frameway Dev first. From the Frameway source folder run:

```powershell
node .\deploy-dev.cjs
```

Requires Windows x64, Node.js, the .NET 8 SDK and Windows Desktop Runtime, libmpv-2.dll in the source folder, and FFmpeg in deps, Release or the previous Dev installation. The project build.ps1 describes the native dependencies. The command uses the framework-dependent Release configuration and launches Frameway.dll with dotnet.exe. It smoke-tests a generated image before registering the shortcuts and file handlers. The prior Dev folder is retained alongside the new installation for recovery.

Executable files live under %LOCALAPPDATA%\Programs\Frameway-Dev. Preferences, thumbnails, LUTs, local caption dependencies and logs live under %LOCALAPPDATA%\Frameway Dev. The deployment copies the local Whisper model when available and publishes the Whisper.net Vulkan helper from NuGet. The player can download the model on first use. Press C to generate captions, or use Remake captions for previously transcribed clips. The engine log is in %LOCALAPPDATA%\Frameway Dev\caption-engine.log.

## Local checks

The 1.8.4 build played GH7 4096×2160 10-bit 4:2:2 AVC via CPU and GH7 5760×4320 HEVC via D3D11VA. The native test toggled V-Log preview, sought, stepped frames and loaded a photo. Preview JPEGs were generated. The MP4 Shell open verb received a full path containing spaces. Whisper.net produced timed SRT captions using Vulkan on the RTX 3070. The FFmpeg CPU fallback remains available if GPU initialization fails. Smart App Control remains enabled. New builds may be assessed separately.
