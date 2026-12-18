# Submission notes for Frameway

## Notes for certification (Submission options page)

Paste this into "Notes for certification":

Frameway is a desktop photo and video player (.NET 8 WinForms/WPF) that plays video with the open-source mpv engine (libmpv) and uses FFmpeg for thumbnails and frame export. It is packaged as a full-trust desktop app.

runFullTrust: Frameway is a classic Win32 desktop application. It renders video through libmpv with Direct3D 11 into its own window, runs the bundled ffmpeg.exe to make thumbnails, and runs the bundled GpuCaptions.exe (whisper.cpp through Whisper.net, Vulkan) to make captions. These need full trust.

internetClient: used only when the user chooses to make captions for the first time. Frameway then downloads the Whisper speech model file ggml-large-v3-turbo-q5_0.bin (about 550 MB) from huggingface.co. The model is data (neural network weights), not executable code. All executables are included in the package; nothing executable is downloaded.

How to test: open any video or photo from File Explorer (Open with > Frameway) or from inside the app. Press G for the media explorer, B to toggle the LUT, A for exposure controls, and C to make captions (the first run downloads the model). No account or sign-in is needed.

Source code (GPL-3.0): https://github.com/keenan34/frameway

## Age ratings questionnaire

- Category: choose the utility/productivity type (it is a media player, not a game).
- Answer No to violence, sexual content, gambling, drugs and similar questions.
- User interaction or sharing: No (Frameway has no chat, sharing or online accounts).
- Shares location or personal information: No.
- Digital purchases: No.
- Expected result: rated for all ages (IARC 3+ / Everyone).

## Pricing and availability

- Base price: Free
- Markets: all
- Visibility for the first submission: Private audience. Add your own Microsoft account email in a customer group, install from the private Store link, and check Frameway with Smart App Control on: play a clip, toggle the LUT, open the explorer, make captions and save a frame. Then change visibility to Public and resubmit.

## Packages page

Upload Setup\Frameway.msix (made by `.\build.ps1 -Msix`). Partner Center reads the identity (KeenanJ.Frameway, publisher CN=E2891823-F1FA-48AF-ADF7-0B5E2762FEF7) and version from the package. Tick Windows 10/11 Desktop only.

For each update, raise `<Version>` in Frameway.csproj (the package becomes x.y.z.0), rebuild with `.\build.ps1 -Msix`, and upload the new package in a new submission.
