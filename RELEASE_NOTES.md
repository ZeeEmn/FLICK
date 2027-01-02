# Release notes

### 1.5.1-preview.1

**Added**

 * **Screen recording**: a **Record** tab and an `Alt + F8` shortcut that record the screen until you stop. Quality, frame rate and display are set separately from instant replay
 * Instant replay stops while a recording runs and resumes afterwards, unless it was already paused
 * Recordings are written to disk as they run and saved in the `Recordings` folder inside the clips folder. If the capture process stops, recording continues in a second file. An interrupted recording is finished the next time FLICK starts

**Fixed**

 * Fixed the `Core Audio error 0x80070490` notification when Windows has no default speakers or microphone as FLICK starts (#2)
 * Fixed extra devices under Audio lanes not reconnecting after being removed, or when missing at startup

**Known limitations**

 * Screen recording has only been tested with short recordings on an NVIDIA card, not in full-screen games or on AMD and Intel graphics cards
 * Clips and recordings have no sound from a device until Windows makes it available

### 1.5.0

**Added**

 * **Send to Discord**: added `DiscordConnect`, which connects a channel through OAuth 2.0 with PKCE and a loopback redirect (`webhook.incoming` and `guilds` scopes), so no client secret ships with the app. The access and refresh tokens are revoked after connecting. `DiscordShare` stores webhook URLs encrypted with DPAPI for the current user, uploads through `multipart/form-data`, and sends an empty `allowed_mentions` list so messages cannot ping anyone
 * Uploads are remuxed or re-encoded into a temporary copy that contains only the first (mixed) audio track and no container metadata, so separate microphone and desktop tracks never leave the PC
 * Added **Reset link** and **Disconnect**, which delete the webhook at Discord before removing it locally
 * Added a second replay shortcut, `Alt + F9` by default, that saves the last 30 seconds. The length is configurable, and setting it to Off leaves the key unregistered
 * Added a quiet update check every 30 minutes. Checks never overlap, time out after four seconds and stop on exit. The notification makes no sound and is held back while a full-screen app is running

**Changed**

 * **Breaking:** **Compress for Discord** is replaced by **Send to Discord**. A clip can no longer be compressed without sending it
 * Upgraded NAudio from 2.2.1 to 3.4.0. This includes the fix for `WasapiCapture` ending the process when its device is removed (naudio/NAudio#672)
 * Redesigned the clip preview. While a clip plays, the playhead now follows `CompositionTarget.Rendering` instead of a 100 ms timer, so it moves at the display's refresh rate
 * Added preview shortcuts: Space for play and pause, `M` for mute, and the arrow keys for seeking and volume
 * Size-limited exports now request D3D11VA decoding, use a faster scaler and, on NVENC, a 32-surface queue. The bitrate is corrected up front for encoder overshoot, so an export usually fits on the first pass. A two-minute clip went from 86 s to 21 s on an RTX 2070 SUPER

**Fixed**

 * Fixed replay audio staying on the old endpoint after the default device changed: `AudioReplay` now checks once a second and reopens the capture, and audio already in the buffer is kept
 * Fixed desktop audio and microphone capture not recovering after the device was removed
 * Fixed screenshots of games being saved as black images: capture now uses DXGI Desktop Duplication instead of GDI `BitBlt`, and an all-black frame is reported instead of saved
 * Fixed the preview volume slider jumping to 0% or 100% when clicked beside the thumb, and only being draggable from the thumb itself
 * Fixed the preview scrubber drifting from the pointer near both ends, and frames not updating while dragging
 * Fixed one unavailable shortcut blocking changes to the others

**Known limitations**

 * Extra devices added under Audio lanes do not reconnect after being removed
 * Discord does not give FLICK the channel's name, so channels are listed by server
