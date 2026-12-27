# FLICK V1.5

**Save the moment. Keep playing.**

### [Download FLICK for Windows (.msi)](https://github.com/ZeeEmn/FLICK/releases/download/v1.5.0/FLICK-V1.5-Setup.msi)

[Portable ZIP](https://github.com/ZeeEmn/FLICK/releases/download/v1.5.0/FLICK-V1.5-Portable.zip) | [All release files](https://github.com/ZeeEmn/FLICK/releases/latest)

FLICK is a free, open-source instant-replay recorder for Windows. It runs in the
background, ready to save recent gameplay with a shortcut. Record locally, capture
screenshots, and watch or edit your clips without leaving the app.

**Zero cloud dependency. No accounts. No subscriptions.**

Your clips belong on your computer. Record, watch, edit, and save without signing
in or relying on an online service. No cloud-storage plan or recurring payment is
needed to use FLICK.

![FLICK Home dashboard](docs/images/dashboard.png)

## Features

- **Instant replay:** save up to the last five minutes with a customizable shortcut.
- **Hardware encoding:** automatic NVIDIA NVENC, AMD AMF, or Intel Quick Sync selection when supported.
- **Your quality, your choice:** five profiles with 30 or 60 FPS recording targets.
- **Separate audio tracks:** record desktop audio and microphone independently, with additional device endpoints available in the mixer.
- **Built-in clip library:** cached thumbnails, clip renaming, fullscreen playback and a multi-segment editor with crop and resize controls.
- **Screenshots:** capture your selected display at full resolution with Alt + 0.
- **Send to Discord:** connect a channel once, then send clips straight from FLICK. Large clips are shrunk to fit.
- **Quick clip:** save just the last 30 seconds with Alt + F9.
- **Windows 11 capture beta:** opt into Windows Graphics Capture in Settings. DXGI remains the default.
- **Quick sidebar:** access recording controls with Alt + Z.
- **Make it yours:** configurable shortcuts, accent colours, themes, storage location, and an optional corner status HUD.

## <1% CPU Usage

Measured during local testing with hardware encoding enabled.

FLICK uses GPU-accelerated capture and hardware video encoding to keep CPU work
low. It stays in the system tray while you play, with controls available when you
need them. Recording performance depends on your hardware, GPU load, and settings;
software encoding uses more CPU when hardware encoding is unavailable.

## Download and install

Get the latest version from [GitHub Releases](https://github.com/ZeeEmn/FLICK/releases/latest).

| Download | How to use it |
| --- | --- |
| **FLICK-V1.5-Setup.msi** | Run the setup wizard. The required runtime is included. |
| **FLICK-V1.5-Portable.zip** | Extract the entire folder and open FLICK.exe. Keep the included files together. |
| **FLICK-V1.5-Source.zip** | Application source, dependency sources, and build instructions. |

The installer is unsigned, so Windows may display an unknown-publisher warning.
For manual installs, exit any existing FLICK tray instance before running setup. From V1.2 onward, **Check for updates** can download and verify an available installer inside FLICK.

## Start clipping

1. Launch FLICK. Home opens and replay starts automatically.
2. Pause replay to change its length, quality, frame rate, display, or capture backend, then resume. Audio controls are available while recording.
3. Play, then press **Alt + F10** to save the moment.
4. Open **Clips** to watch, edit, or find your saved recordings.

FLICK defaults to your Windows primary display. It records the entire selected display, including visible desktop notifications,
and your selected audio sources. Pause replay when you do not want to record;
exit through the tray menu to close FLICK completely.

| Default shortcut | Action |
| --- | --- |
| **Alt + Z** | Show or hide the sidebar |
| **Alt + F10** | FLICK It — save a replay |
| **Alt + 0** | Save a full-resolution PNG screenshot |

Overlay, FLICK It, and screenshot shortcuts can all be changed in Settings.
The default screenshot shortcut uses the number-row 0 key. Clips and screenshots are saved in **Videos/FLICK** by default;
choose another folder under **Storage Location**. Unsaved replay history is cleared
when recording stops.

![FLICK Alt + Z sidebar and status HUD](docs/images/sidebar.png)

## Quality profiles

Choose **30 or 60 FPS**, then select a profile:

| Profile | Resolution | Target video bitrate |
| --- | --- | --- |
| Very High | Native display | 60 Mbps |
| High | Native display | 40 Mbps |
| Balanced | Native display | 25 Mbps |
| Low | 1280 x 720 | 12 Mbps |
| Very Low | 1280 x 720 | 6 Mbps |

Pause replay before changing the clip length, then resume to start a new buffer.
Replay history is kept in RAM, so longer clips and higher quality use more memory.

## Audio and editing

Clips include a default stereo mix so ordinary video players can play desktop
audio and microphone together. Separate original tracks remain available in FLICK
for editing. Existing clips keep their original audio layout until edited. Use the mixer to select
additional audio devices or click a speaker icon to mute a lane. Pause replay to change audio devices. In **Settings → Audio lanes**, **Choose channels** lets you record individual channels from a compatible Windows input as separate tracks. Apps
sharing one Windows output device share an audio lane.

Click a clip thumbnail to watch it. Use the timeline to split, remove, restore,
and merge segments. Crop a single segment or resize the export with a platform
preset or custom dimensions. Save a new copy or overwrite the original.

**Open Clips Folder** opens your saved files. The trash icon permanently deletes
the selected clip.

### Send to Discord

Click the Discord icon on a clip, then **Connect Discord**. Your browser opens
Discord, where you pick a server and channel. You need permission to manage
webhooks there. After that, choose the channel, add a message if you like, and
press **Send**.

Clips over 10 MB are shrunk first, so longer clips lose some quality. Your
original stays unchanged. Only the mixed audio is sent, never the separate
microphone track.

**Something appeared in your channel that you didn't send?** Click **Reset link**
in the same window. The old link stops working straight away and FLICK connects
again with a new one. Your channel, server and messages are not affected.

## Local first, from recording to editing

- **Zero cloud dependency:** recording, screenshots, playback, and editing work offline.
- **No FLICK account:** no registration or sign-in. Connecting Discord is optional.
- **No subscriptions:** no recurring fee or cloud-storage plan required.
- **Local files:** clips save directly to your chosen folder, ready to open, copy, or share yourself.

Your recordings, screenshots, and preferences stay on your computer. FLICK only
uploads a clip when you press **Send** in the Discord window. The channel link is
stored encrypted for your Windows account. Settings and preview caches live under **%LOCALAPPDATA%/FLICK**;
uninstalling preserves your clips and preferences.

New clips receive a background decode check. Unreadable files are moved to
**%LOCALAPPDATA%/FLICK/quarantine** for inspection rather than permanently deleted.

![FLICK settings with configurable shortcuts, storage, themes, and HUD](docs/images/settings.png)

## Updates

FLICK checks GitHub when launched and every 30 minutes after that. When there is an
update, you get a silent notification and **Update available** lights up at the
bottom-left of Home, where you can also check yourself. Checks run in the background
with a four-second timeout. GitHub receives ordinary connection metadata and the app
version; FLICK does not download or install updates automatically.

To update in FLICK, choose **Check for updates**, download the installer, and choose **Install update**. For a manual update, exit FLICK from the tray before running the new MSI.

## Requirements

- **Windows 10 version 2004 or later, or Windows 11, 64-bit.**
- Compatible graphics drivers supporting DXGI Desktop Duplication, shared GPU textures, and hardware fences.
- An unrotated display with even dimensions, up to **3840 x 2160**.
- Borderless/windowed mode for the desktop sidebar and HUD. Protected content cannot be captured.

Restart replay after changing display resolution.

## Support and source

[Report an issue](https://github.com/ZeeEmn/FLICK/issues/) with your Windows version,
GPU, recording settings, and steps to reproduce it.

Built with **C#, WPF, NAudio, DXGI/D3D11, and FFmpeg**. See
[SOURCE-BUILD.md](source/SOURCE-BUILD.md) for build instructions and
[THIRD-PARTY.md](source/THIRD-PARTY.md) for dependency notices.

Licensed under **GPL-3.0-only**. See [LICENSE](LICENSE).
