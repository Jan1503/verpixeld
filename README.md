<p align="center">
  <img src="docs/walls.jpg" alt="verpixeld's overview: four walls with live pictures (an aquarium with a diver's clock, the night sky, three analog clocks, a kart race), above them on/off, brightness and night mode for all walls" width="900">
</p>

<div align="center">

# 🎨 verpixeld

### LED Matrix Control System

*Transform your RGB LED matrix into a dynamic, controllable display*

[![.NET 10](https://img.shields.io/badge/.NET-10.0-purple?style=for-the-badge)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Raspberry%20Pi%20%2B%20NAS%20Docker%20%2B%20network%20panel-red?style=for-the-badge)](https://www.raspberrypi.org/)
[![License](https://img.shields.io/badge/License-GPL--3.0--or--later-blue?style=for-the-badge)](#-license)

</div>

---

## 🌟 What is verpixeld?

**verpixeld** is a .NET 10 LED display host: it composes multi-layer canvas content and drives it from one web UI. It started on a Raspberry Pi with HUB75 panels and now talks to several output backends. **Network output** can run on the Pi or in **Docker on a NAS** (linux-x64); GPIO still needs the Pi.

| `App.OutputMode` | Backend | Typical hardware |
|------------------|---------|------------------|
| `gpio` | [rpi-rgb-led-matrix](https://github.com/hzeller/rpi-rgb-led-matrix) | Pi GPIO → HUB75 wall |
| `network` | [PixPlane](https://github.com/Jan1503/pixplane) UDP :7777 | [verpixeld-panel](https://github.com/Jan1503/verpixeld-panel) (RP2350 + W6300, ICND1065L 256×128), or a Pi with a HUB75 wall of any size that runs the verpixeld receiver |
| `hdmi` | Linux framebuffer `/dev/fb0` | HDMI → sender card (Colorlight / Novastar style) |
| `spi` | SPI `VPX2` bit-planes | Pi → RP2040 receiver bridge |
| `simulation` | no-op + MJPEG preview | Any machine, no panel |

Switch backends in **Settings → Output**. Network / HDMI / SPI / simulation can live-swap when the pixel size matches. GPIO always needs a process restart (the native matrix library owns realtime GPIO). GPIO init failure falls back to simulation so the web UI stays up.

The canvas engine, extensions and filters live in the sibling [CanvasManagement](#-related-projects) library. Desktop capture is [DeskCast](https://github.com/Jan1503/deskcast).

Whether you want to show the time, display weather information, run animations, stream your camera, play YouTube videos, or create collaborative pixel art – verpixeld provides a unified platform with:

- 🧱 **Several walls, one host** — Every wall has its own layouts, schedule, media player and settings; see [One host, several walls](#-one-host-several-walls)
- 🍓 **Slim Pi receiver** — A Raspberry Pi with a HUB75 wall, an HDMI screen or both becomes a network display with sound, a USB camera and game controllers: one small program, no .NET
- 🎮 **Controllers at the wall** — Gamepads at the Pi, by cable or Bluetooth, play the games on the wall; two controllers, two players
- 🖥️ **Beautiful Web Control Panel** — Control everything from any device with a browser
- 🧩 **Plugin Architecture** — Extend functionality with custom content extensions
- 🎨 **Real-time Visual Filters** — Apply effects like blur, color correction, and more
- 📐 **Flexible Layouts** — Multi-canvas support with independent layers and opacity
- ⏰ **Smart Scheduling** — Automate content changes based on time
- 🌙 **Night Mode** — Automatic brightness adjustment for different times of day
- 📷 **Camera Streaming** — Stream live video from your phone to the display
- ✏️ **Drawing Mode** — Create pixel art directly on the display
- 🎬 **Media Player** — Full video/audio playback with YouTube, network shares, and local files
- ⭐ **Favorites & History** — Save and quickly replay media with remembered settings
- 🔊 **Audio output** — PulseAudio, Bluetooth, or a network board ([PixTone](https://github.com/Jan1503/pixtone), UDP 7779). The boards are under Settings → Panels, their volume under Settings → Audio, even when nothing is playing. Extensions share that one stream and stay quiet while a movie owns it.
- 📹 **Camera Motion Alerts** — Auto-switch to a camera feed when motion is detected
- 🖼️ **Image & Video Upload** — Upload photos or stream video clips from any device to the display
- 🏠 **Home Assistant Integration** — Live tiles (sensor, grid, graph, energy, weather, now-playing, climate, waste, departures), **whole dashboards made in Home Assistant**, configurable wall toasts, and the wall itself as an MQTT device (notify, layout, brightness, night mode)
- 🧲 **Live Layer Editor** — Drag, resize, duplicate, lock, nudge and undo canvases over the live preview; per-canvas brightness, opacity, and overlap hatching
- 🕒 **Rich Clocks & Extensions** — Flexible Digital Clock (12/24h, BDF/seven-segment, glow, colour cycle) plus many extensions: games (Pac-Man, Snake, Pong, Tetris, Pixel Plumber, Street Crosser, Rainbow Breakout, Bubble Pop, Bomber Maze, Fruit Fall, Space Invaders, Dino, Flappy Bird, Neon Pinball, Neon Riders, Marchers), Weather, News Ticker, Now Playing, Falling Sand, and more
- 🎮 **Play games from Studio** — The wall has no keyboard. Keys in the browser invoke **Controls** methods (`KeyboardShortcut`) on the selected game canvas; AutoPilot stops on the first key
- 🤖 **AI Art Generation** — Generate images with Azure OpenAI or OpenAI, with image-to-image stylization, gallery storage, and scheduled auto-generation
- 🎙️ **Voice Assistant** — Hands-free voice commands with wake word detection, fast-path instant execution, intent classification, spoken responses with audio ducking, via Azure Speech + OpenAI
- 🎵 **Music Search & Radio** — Search and play YouTube Music songs, start endless genre radio, or tune into internet radio stations (Radio Browser) by voice or through the web UI
- 📹 **Voice Camera Control** — Show or dismiss camera feeds (IP/RTSP alert camera or USB webcam) by voice command
- 📺 **Live Matrix Preview** — Real-time MJPEG stream of the LED matrix output viewable from the web UI, with scalable pixelated rendering
- 🖥️ **Simulation Mode** — Run the full application without physical LED hardware for development and testing
- 🔒 **Certificate Management** — Upload custom HTTPS certificates or regenerate self-signed ones through the web interface
- 📡 **Network panels** — Find them in the network, also from a Docker container, bind by chip-id (DHCP-safe), place several 256×128 panels on a wall (drag, side by side, or stacked; same spot clones), identify-flash, live 8/14-bit depth from visible canvases, and a 9-point seam curve for the ICND scan-home columns
- 🖥️ **HDMI / SPI outputs** — Drive a sender card via framebuffer, or an RP2040 SPI bridge
- 🪟 **DeskCast** — Windows region/window capture straight to the panel (PixPlane) or into verpixeld via the Network Stream Player (TPM2.NET)

---

## 🧱 One host, several walls

One verpixeld, on a NAS for example, can run every wall in the house. Each wall shows its own content. A wall is either a network panel or a Raspberry Pi with HUB75 panels and the slim [verpixeld receiver](https://github.com/Jan1503/verpixeld-receiver).

```mermaid
flowchart LR
    UI["Browser"] --> O
    HA["Home Assistant"] <--> W1 & W2
    subgraph HOST["NAS, PC or Pi"]
        O["Orchestrator<br/>web page, list of walls"]
        O --> W1["Living room"]
        O --> W2["Hallway"]
    end
    W1 -- picture --> P["Network panels<br/>RP2350, 256×128 each"]
    W2 -- "picture and sound" --> R["Raspberry Pi receiver<br/>HUB75 wall of any size"]
    R -- "USB camera" --> W2
```

| | |
|---|---|
| **Own content per wall** | Layouts, schedule, rotation, night mode, media player, image settings and a Home Assistant device of its own |
| **Little on the Pi** | The receiver needs about 12 MB of memory and a quarter of one Pi 4 core at 30 pictures/s on 384×192 |
| **Sound at the wall** | Videos, radio and games play on the sound card of the Pi |
| **Camera at the wall** | A USB camera on the Pi can be a canvas in the Studio. It is off until you switch it on at the receiver, runs only while it is used, and only the host that drives the wall gets the picture |
| **Games at the wall** | Gamepads at the Pi, by cable or paired over Bluetooth on the receiver's page, play the game on the wall. A second controller is player 2 in games that have one |
| **HDMI at the wall** | The receiver can show the picture on a TV, sharp and scaled by the display hardware, or 1:1 for the sending card of a large LED wall, with or without HUB75 panels |
| **All walls at once** | The overview switches all walls off and on, sets their brightness and their night mode |
| **All walls are equal** | Each one is its own process, started and watched by the orchestrator, which drives no wall itself. If one ends, it is started again while the others keep running |

**Add a wall:** install the receiver on the Pi (or connect a panel), open the overview (the 🧱 at the top of a wall's page, or `/walls`), enter a name and the address. Size, format and sound card are recognised.

A Pi can still run verpixeld on its own with `gpio` output. How the parts work together is under [Architecture](#%EF%B8%8F-architecture).

---

## 🔗 Related projects

Local layout (siblings under `RGB-Display/`):

```
verpixeld/           this host (web UI, media, outputs)
  docker/            NAS image (Dockerfile, compose, build.ps1)
CanvasManagement/    canvas engine, extensions, filters, deploy.ps1
pixplane/            BGRA → bit-plane UDP library
pixtone/                48 kHz stereo → paced UDP for audio boards and the Pi receiver
verpixeld-audio/        RP2350 + WM8960 firmware (2.8" and 3.5" front panel), linux/ for the reTerminal
DesktopStreamer/     DeskCast (Windows capture)
verpixeld-panel/     RP2350 + W6300 firmware
verpixeld-receiver/  Pi with a HUB75 wall as a network display with sound and camera (C++)
```

| Repo | Role |
|------|------|
| [verpixeld](https://github.com/Jan1503/verpixeld) | This application |
| [canvasmanagement](https://github.com/Jan1503/canvasmanagement) | Canvas engine, extensions, filters, `deploy.ps1` |
| [pixplane](https://github.com/Jan1503/pixplane) | Panel protocol (stream, discovery, `/cmd`) |
| [verpixeld-receiver](https://github.com/Jan1503/verpixeld-receiver) | Slim Pi program: shows on a HUB75 wall what a verpixeld host sends, plays its sound, hands on a USB camera |
| [pixtone](https://github.com/Jan1503/pixtone) | Audio protocol (48 kHz stereo, volume, preview, cover) |
| [verpixeld-audio](https://github.com/Jan1503/verpixeld-audio) | Audio-board firmware, 2.8" ILI9341 and 3.5" ILI9488; the same board as a Linux service (reTerminal) |
| [regie-panel](https://github.com/Jan1503/regie-panel) | Regie: 10.1" ESP32-P4 touch panel for the wall, music, home, cameras and the front door |
| [phosphor-radio](https://github.com/Jan1503/phosphor-radio) | Phosphor: ESP32-S3 Wi-Fi radio with a VFD, also a verpixeld speaker |
| [verpixeld-panel](https://github.com/Jan1503/verpixeld-panel) | ICND1065L firmware 1.7 |
| [deskcast](https://github.com/Jan1503/deskcast) | Windows desktop → panel or verpixeld |
| [rpi-rgb-led-matrix](https://github.com/hzeller/rpi-rgb-led-matrix) | GPIO HUB75 driver (not vendored) |

CanvasManagement is the shared framework ([Jan1503/canvasmanagement](https://github.com/Jan1503/canvasmanagement)).

---

## What's new

Dated from the public GitHub history so you can follow what landed when. Newest first.

### 2027-01-02 — The door remembers who rang

- At every real ring (not a test ring) verpixeld keeps a picture of the first door camera, for 30 days, in
  `Config/door-rings/` next to `panel_home.json`. `/api/panel/home/door` lists them (`rings`: time and label, newest
  first), `/api/panel/home/door/ring.jpg?t=&w=&h=` gives one at the size asked for. Regie shows them under
  "Last ring" from p4-0.2.4.

### 2026-12-31 — Twelve new extensions

- **New**: Black Hole, City at Night, Train Ride, Ink in Water, Growing Patterns, Demoscene, Ant Farm, Aircraft Radar, Marble Clock, Neon Pinball, Neon Riders and Marchers. The [README of CanvasManagement](https://github.com/Jan1503/CanvasManagement#whats-new) shows them.
- Extensions can keep data over a restart: the ant colony goes on where it was. The files are in `Data/Walls/<id>/Data/Extensions`.
- Extensions can follow the music an audio panel plays: Ink in Water does.

### 2026-12-29 — Restart an extension

- `POST /api/canvas/{name}/extension/restart` starts what runs on a canvas afresh and keeps its settings. The touch panels use it: Regie needs p4-0.2.3 and the reTerminal its page of the same day, older ones still ask for addresses that are gone.

### 2026-12-29 — One way to all settings of an extension

- **Studio**: what a canvas shows is listed below the preview. A click on an item opens its settings beside the preview: presets, actions and the settings in groups, lists as pages of their own. This replaces the gear, the four squares and the dialog. What a preset, an action or a remote control changes is shown at once, a value that is not possible says why next to its field, and **Reset** brings every default back. The Studio follows the light and dark theme.
- **From outside**: `/api/canvas/{name}/extension` reads and changes the settings of the extension on a canvas, chooses a preset and calls an action (see the API table below). Every answer to a change has the values as they are now, and `/api/state/events` tells of changes. This replaces `assign`, `stop`, `configure`, `restart`, `invoke`, `methods` and `content/{canvas}` under `/api/layout`. The Home Assistant integration needs version 1.4.0 for `verpixeld.call_method`.
- **Rotation**: what you change on an item while it is on the wall belongs to the item, also when a remote control or an action changed it. An item that is moved, copied or taken off the list no longer mixes up which one is on display.

### 2026-12-20 — Dashboards made in Home Assistant

- **HA Dashboard** shows a dashboard of Home Assistant on the wall. Make it there with the usual editor, then give a canvas the extension and pick the dashboard with 🔍. What is saved in Home Assistant is on the wall at once. The cards are drawn anew for LEDs, see [CanvasManagement](https://github.com/Jan1503/canvasmanagement).
- With [verpixeld-homeassistant](https://github.com/Jan1503/verpixeld-homeassistant) 1.1 dashboards are in the list **Extension** of every wall, and the actions `show_dashboard` and `show_entities` put a dashboard or a few values up for a while.
- A dashboard with several views shows them in turn. Pick one with 🔍, or set how long each stays (`Seconds Per Page`, 0 = no turning).
- `GET /api/homeassistant/dashboards` lists them with their views.
- **Dashboards that make themselves:** `Home` and `Energy` are in the same list. They find rooms, weather, doors, lights, people and the energy dashboard in Home Assistant, so there are no entities to pick. Both also come as a demo with made-up values that runs without Home Assistant.
- What is shown for a while now covers every canvas. Studio put new ones above it, and above the toasts.

### 2026-12-18 — Smoke alarm on Phosphor

- A smoke, carbon monoxide or gas alarm now also reaches boards with a small text screen ([Phosphor](https://github.com/Jan1503/phosphor-radio) from 0.13.0): it stops whatever plays, shows the room and beeps. They do not get the doorbell.

### 2026-12-18 — A restarted LED panel is back at full speed

- A panel that lost power or restarted was taken for a slow network: its frame rate stayed low (about 15 instead of 25 fps) for up to an hour. It now goes on at the speed it had before. See [pixplane](https://github.com/Jan1503/pixplane).

### 2026-12-12 — All walls at once

- **Off, brightness and night mode for all walls.** The overview (`/walls`) has one bar for the whole house, and every card shows whether its wall is off, how bright it is and whether its night mode runs (🌙). A wall that is off stays off when its schedule changes, and comes back with the brightness that is right by then. A brightness set by hand holds until the next change between day and night. Times and levels stay each wall's own.
- For programs: `POST /api/walls/light` with any of `{"on": false, "brightness": 40, "nightMode": true}`. The answer names the walls that could not be reached.
- **Old copies go.** Once `Config/shared.json` and `Config/panels.json` exist, the next start removes what the walls still have of it in `Data/Walls/<id>/`: access data of Home Assistant and the AI services, network shares with their key, the panel list, rooms and door, and the list of radio stations. The files of the version before the split (directly in `Config/` and `Data/`) stay.
- **Analog Clock in 14 styles** (CanvasManagement): station clock, diver, chronograph, neon, skeleton, radar, planets and more, readable from 32 pixels up.
- **A coral reef and a wood fire** (CanvasManagement): the aquarium is drawn anew and follows the time of day; the new Fireplace burns with simulated flames and crackles on the wall's audio panel.
- **Cover pictures of 4K films** need a sixth of the memory they did, and each is made once, however many panels ask for it.
- The web page lost about 3,300 lines nobody used any more, among them the old layouts page the Studio replaced.

### 2026-12-12 — A panel can change its wall

- **Panels belong to the house, not to a wall.** With several walls, Settings → Panels has two choices per panel: "Shows" is the wall it displays and controls, "Sound" the wall whose sound it plays. One does not need the other, so the music goes on where it was while a panel looks after another wall. No new firmware is needed. With a single wall nothing changes.
- If the wall a panel shows is down for more than 15 seconds, the default wall stands in until it is back.
- **Doorbell and smoke alarm reach every panel with a full screen**, whichever wall it shows and even if no wall runs. Rooms, favorites and door settings are the same on all panels.
- A change of the sound panels takes effect while something plays, no longer with the next track.
- The first start collects the panel lists of all walls in `Config/panels.json` and the door settings in `Config/panel_home.json`.
- **Choose the wall at the panel itself.** Regie and the Linux panel app show the wall's name at the top. A tap opens live pictures of all walls to pick another one (needs their current version).
- For programs: `GET /api/panels`, `POST /api/panels/{name or address}/wall?id=`, `POST /api/panels/{name or address}/sound?id=` (no id: silent). The older `/api/audio/pixtone/panels` still answers.

### 2026-12-12 — All walls are equal

There is no first or main wall any more. verpixeld is an orchestrator that drives no wall itself, and any number of wall processes that know nothing of each other. The new overview page (`/walls`) shows all of them with a live picture, adds, renames, restarts and removes them, and has what belongs to no wall: the HTTPS certificate, the restart of the machine or container, and a log of everything. With a single wall, opening verpixeld still takes you straight to its page.

Every wall has its page under `/wall/<id>/` and its API under `/wall/<id>/api/…`. One of them is the **default wall**: it answers addresses that name no wall, so panels, scripts and automations that call `/api/…` work as before. You choose it on the overview.

**The same for all walls:** the connection to Home Assistant, the access to the AI services, network shares and saved radio stations exist once. Change them on the page of any wall, and every wall has the change at once. Whether a wall shows toasts, when it makes AI pictures and what it played stays its own. At the first start the copies the walls had so far come together: of the access data those of the default wall count, shares and stations of all walls are united. If a share password cannot be read, the log says so and you enter it again.

**Updating:** the first start copies the settings and data of the former host wall to `Data/Walls/<id>/` and writes `Config/orchestrator.json`. Nothing old is changed or deleted, so going back to the version before is possible; what you change in the new version is not in the old files then. Names in Home Assistant stay the same. Settings from environment variables (`Network__Host`, `App__…`) are read once, at that first start; only `WebServer__…` is still read at every start.

### 2026-12-11 — Game controllers and HDMI at a Pi receiver

The [receiver](https://github.com/Jan1503/verpixeld-receiver) 1.2 reads gamepads at the Pi, plugged in or paired over Bluetooth on its page, and sends their buttons back to the host that drives the wall. verpixeld presses the keys of the game on that wall, with the same rules as a gamepad in the Studio: A is Space, Start is Enter, the d-pad and left stick are the arrow keys, unless the game binds `PadA`, `PadStart`, ... itself. Several controllers work at once. The first one to press a button is player 1, the next one player 2. A game with two-player controls binds `Pad2A`, `Pad2Left`, ...; a game without them takes every controller as player 1. A controller that falls silent lets go of its buttons, so a lost packet never leaves a key held.

The receiver can also show the picture on the Pi's HDMI port: scaled in whole multiples with sharp pixels on a TV, or one LED per screen pixel for the sending card of a large LED wall. It can do that next to the HUB75 panels or instead of them.

### 2026-12-11 — Several independent walls on one host

Settings → **Walls** adds a second (third …) wall with its own layouts, schedule, rotation, night mode, media player and settings. Give it a name and the address of its panel: an RP2350 panel, or a Raspberry Pi with a HUB75 wall that runs the slim [verpixeld receiver](https://github.com/Jan1503/verpixeld-receiver). Size and format come from the panel. A picker at the top of the page switches between the walls; the page of an extra wall is `/wall/<id>/`, its API `/wall/<id>/api/…`.

Each extra wall is its own verpixeld process, started and watched by the host (about 150 MB without video). It listens on the host itself only, starts again when it ends, and stops with the host. Its files are in `Data/Walls/<id>/`, so a container needs no new volume or port. A new wall starts with copies of the Home Assistant connection, image correction, network shares, AI keys and radio stations; after that nothing is shared except media files, extensions, filters and fonts (since 2026-12-12 connection, shares, keys and stations are the same for all walls). Home Assistant gets one device per wall ("verpixeld Hallway"), the names of the first wall stay as they were. Notification toasts are off on a new wall until you turn them on.

To make one big picture out of several panels, stay with Settings → Network.

### 2026-12-11 — Sound and USB camera of a Pi receiver

A Raspberry Pi with the [receiver](https://github.com/Jan1503/verpixeld-receiver) 1.1 brings its sound card and a USB camera along. The sound of the wall comes out there: a new wall uses it right away, an existing one after choosing the receiver as audio output. The camera appears in the camera lists of the Studio and the Create tab once it is switched on at the receiver's page. The Studio's camera dialog also lists local cameras again.

### 2026-12-11 — Text on Home Assistant tiles is no longer cut off

Labels and values that are too wide for their tile now get a narrower bitmap font instead of losing their first and last letters. See [canvasmanagement](https://github.com/Jan1503/canvasmanagement).

### 2026-12-11 — Panels have their own settings section

Settings → Panels shows every audio panel as a card: what it is, its screen, address, Wi-Fi or cable with the signal, uptime, delay and firmware. "Sound here" (with several walls: "Shows" and "Sound") and "Dim with wall" are on the card; the width of the wall picture is under Advanced and automatic by default. Settings → Audio keeps the host's own outputs and the panels' common volume. A panel counts as online when `/status` answers or any datagram of it arrived (`VALV`, once a second), so a busy Wi-Fi no longer shows it offline.

### 2026-12-07 — Home, doorbell and smoke alarms on the panels

- **Home** for the big panels (`/api/panel/home`): Home Assistant by room, favorites, the front door with up to two cameras, all smoke detectors with their battery.
- **Alerts** (`VALR`): the doorbell and a smoke alarm take over every full panel, with the door cameras or the room. `POST /api/panel/home/alert/test?kind=ring` (or `smoke`) shows one for 20 s.
- **Music queue** in verpixeld, shared by all panels; weather, cameras and scaled pictures for them as well.

### 2026-11-29 — Several audio panels, reTerminal, House View

- **Several panels.** Settings → Panels (until 2026-12-11 under Audio) lists every audio panel (RP2350 boards, the reTerminal, [Regie](https://github.com/Jan1503/regie-panel)). Each one that is on gets play state, lists, title, cover, clock and the wall picture, and its keys work; the ones marked "Sound" play it from one schedule (one stream, mirrored). Each panel has its own picture width and "Dim with wall". The old single board setting becomes the first panel. A panel that stops answering turns red within 5 s and no longer holds up the others.
- **Panel brightness.** "Dim with wall" lets a panel's own screen follow the wall brightness and night mode (`VSET` byte 13); without it the panel's own slider rules.
- **Wall picture in full size.** Panels that report `"jpg":1` (the Linux board) get the wall in its real size as JPEG (`VJPG`) instead of 480-wide RGB565, about 10–15 KB a frame. The feed wakes when a frame is ready and keeps 30 fps (it used to settle near 20, and a panel that was off cut it to 5).
- **Sound from YouTube** is read 4 s ahead (PixTone): bursts from the network no longer leave gaps in the stream.
- **Panel lists** carry the default layout and, for big panels, names up to 95 bytes. Titles never carry user names, passwords or tokens from stream addresses.
- **House View** (CanvasManagement): cameras from Frigate's go2rtc as a band or grid, with its own setup page for joining neighbouring cameras. Extensions can bring setup pages; the host serves them from the extension (`/extensions/<type>/<file>`). docker-compose maps `host.docker.internal` so the container reaches restreams on the NAS.
- **Big panels use the API.** verpixeld keeps the address its web UI is opened under (also behind Docker's port mapping) and sends it to the panels (`VAPI`); the reTerminal browses radio, YouTube Music, the media library, layouts, alarms and cameras through it.
- **Covers and titles from Jellyfin/Kodi.** A film's picture is its folder's `folder.jpg` or `logo.png` (then `poster.jpg`, `<name>-poster.jpg`, the season's or show's picture, the embedded cover, and only then a telling frame from 10 % in, not the black first seconds); `/api/media/cover?path=` serves folder pictures for the panels' library. The panel title comes from the `.nfo` or a `Title (Year)` folder instead of the release name in the tags.
- **Fixes:** starting a film while the radio played crashed the stop (two callers disposing one FFmpeg process) and left "radio" set, so the film counted as sound only; the music search retries and reports YouTube's error instead of an empty list; audio-only YouTube falls back to a format with sound when no audio-only one is offered.
- **Quieter log:** the night schedule logs once per switch, health every 60 s, render statistics every 60 s.

### 2026-11-22 — Media player, internet radio, audio board as a remote

- **Media layer.** Video plays on its own layer `MediaPlayer` (z 200: above the layout, below alerts and toasts), not on Main. Move and resize it in Studio while something plays; verpixeld keeps the place and size (`MediaLayer` in the settings). If a video's canvas disappears (Main deleted or recreated, a layout loaded), the video carries on on the media layer at the same position. A new video on another canvas clears the old frame.
- **Player bar.** Redesigned after the radio card: state line, picture of what plays (video frame, embedded cover, station logo, YouTube thumbnail), large play button, drag-to-seek progress bar, `LIVE` for radio, volume with its value. Mute and volume act on the audio board when it is the output. Play on a stopped bar starts the last thing again from any source.
- **Seeking.** The position waits at the target until the first frame (or the first sound) of the restarted FFmpeg; a seek no longer counts as the end of playback; quick seeks queue and the last one wins.
- **Audio tracks** are listed for whatever plays (library, share, favorite, history, panel); each new film starts on track 1; favorites remember their track.
- **Favorites and history** find library files in Docker (`Media/…`), get pictures for network files and embedded covers, store library-relative paths, never store a share password, and replays move to the top of "Recently played". Music playlists are the folder of the started track.
- **Faster status.** Library listings are cached for a minute (the status poll used to walk the whole NAS three times a second).
- **Internet radio** (Media → 📻 Radio): saved stations, Radio Browser search, song titles from the stream, station covers, alarms, songs heard and remembered, sleep timer.
- **Audio board panel.** The 3.5" verpixeld-audio panel is a remote: transport, favorites, radio, layouts, wall brightness, wall spectrum, shuffle, repeat, sleep, alarm, A/V sync, remember song. A restarted board gets its title and cover again.
- **Home Assistant:** a second MQTT device `verpixeld audio`.

### 2026-11-21 — Audio board display

The same RP2350 can wear a 2.8" ILI9341 or a 3.5" ILI9488. Both show volume, mute, title, clock, VU, a wall preview and cover art. The 2.8" preview is the 160-wide mode, doubled to 320×240. The 3.5" preview is 160, 240 or 480, letterboxed. Cover art is 80×80 on the 3.5" and 40×40 on the 2.8". Firmware, pinout and the two sketches are in [verpixeld-audio](https://github.com/Jan1503/verpixeld-audio).

### 2026-11-19 — Network audio board

A second RP2350 can be the wall’s speaker. Add it in Settings → Panels, or type its IP when Docker cannot scan the LAN. Media and Studio video send 48 kHz stereo as PixTone. Volume and mute apply with no movie open. Turbo Kart and any other extension that uses `ICanvas.Audio` share that output and give it up while a movie is actually playing. The sender lives in [pixtone](https://github.com/Jan1503/pixtone); the clips and their licenses live in CanvasManagement.

### 2026-10-17 — Several network panels on one wall

Settings → Network lists every panel of the wall. **Add panel** searches the network and adds the ones you pick, or all of them; **Identify** shows number, name and address on the panel itself, and **Show numbers** does it on all of them while you arrange the wall. In a Docker bridge network, where broadcasts end at the bridge, the search asks every address around the one you opened verpixeld with, around your browser and around the panels it already knows. An address can be typed in too. Every change is saved at once. Each panel is a tile on a board. Drag it, or use **Side by side** / **Stack**. The same spot clones the picture onto every panel. Any other arrangement builds a virtual wall from the bounding box and sends each panel only its own part. A panel reports its size and format when it is added: RP2350 panels are 256×128 and get bit-planes, a verpixeld receiver gets plain RGB in the size of its wall. Both can share one wall. Gaps stay black. Overlap shows the same pixels on both. Saving the layout grows the compositor without a restart. Chip-id binding still resolves every entry at boot.

Video and YouTube started from **Media** follow that live size, so playback covers the whole wall instead of staying on the first panel. Studio scales its stage into the space between the side panes. Canvases that were made for one panel stay where they are until you stretch them.

The NAS image plays VLC with audio off. There is no sound card, and retrying ALSA was filling the log and stalling the picture. Plugin DLLs on the Data volume are replaced when the image copy changes, so an update is not stuck on the first seed.

Shared present-time / genlock is still the note in [MULTI_NETWORK_PANELS.md](docs/MULTI_NETWORK_PANELS.md).

### 2026-08-29 — Voice settings live with the other AI settings

**Apply to Display** now has **Dismiss from Display** next to it (Generate, Stylize, Gallery, History). Save to Gallery hashes the PNG: the same image is not written again under a new timestamp; a second click asks whether to keep another copy. Voice settings are grouped (Speech, mic, listening, spoken answers, commands) with a short note under each field. Azure AI Foundry uses one key for OpenAI and Speech — leave Speech key empty to reuse the Azure OpenAI key.

Speech key, microphone, TTS, ducking and wake-word upload moved from the Voice subtab into **AI → Settings**, together with voice image defaults. **Save All Settings** writes Azure/image/chat and voice in one go. The Voice tab is listen / push-to-talk only.

### 2026-08-28 — AI Art for the LED wall

Generated images are **center-cropped** to the wall aspect and **nearest-neighbour** scaled (pixel-art / 8-bit also posterize). Previews use the live display size. **Save to Gallery** writes a PNG. Gallery and history can send an image to **Stylize**. Apply draws an overlay on the **selected canvas**, not always full-screen. Auto-generate shows last/next run and **Run now**. History stores files under `Data/AiHistory/` instead of base64 in JSON. Content-filter and rate-limit errors show as plain toasts.

### 2026-08-27 — Studio layout tools, container restart

Studio can **duplicate** a canvas (geometry, brightness, opacity, extension + params, rotation playlist). Inspector has **per-canvas brightness**, **lock position & size**, and **lock aspect**. Arrow keys nudge 1 px (Shift = snap grid); Alt+Arrow always nudges so games keep their own arrows. Ctrl+Z / Ctrl+Y undo move, resize, z-order, opacity and brightness. The selected box hatches pixels covered by a higher z-order layer.

The header **reboot** button detects Docker (`DOTNET_RUNNING_IN_CONTAINER` / `/.dockerenv`) and **stops the process** instead of `systemctl reboot`. Compose `restart: unless-stopped` brings the container back; the NAS is not rebooted. On a Pi it still reboots the host.

Settings → Output greys out **HDMI**, **SPI** and **Hardware (GPIO)** in Docker — those need Pi devices. Network and Simulation stay. The API rejects a switch to the blocked modes so a stale config cannot enable them.

### 2026-08-26 — Studio keyboard for games, Docker media paths

The LED wall has no keyboard. Studio now binds keys to extension methods whose `Category` is **Controls** (`wwwroot/js/features/game-input.js`). Shortcuts show as `<kbd>` on the action buttons. Typing in inputs is ignored; key-repeat is ignored. The first key takes over from AutoPilot — see the game list in [CanvasManagement](https://github.com/Jan1503/canvasmanagement).

Layer editor **Add Media** lists the recursive NAS library (`GET /api/media/videos`) with a wait state so a large share does not look frozen. Video rotation resolves files against `Media/` as well as `Media/Videos/`, so a Docker mount with movies at `Media/Movies/…` actually plays.

### 2026-08-24 — Docker on a NAS, local media browser

The host can run as a **linux-x64 Docker image** (`verpixeld:nas`) on TrueNAS / Portainer and send PixPlane UDP to the wall. GPIO, HDMI, SPI and Pulse/ALSA stay on the Pi — the container is **network output only**. Do not run the Pi host and the container at the same time (both would send to UDP 7777).

Build on a machine with Docker: `docker/build.ps1 -Tar`, then Portainer **Images → Import**. Compose example: `docker/docker-compose.yml` (set `Network__Host` to the panel IP). Volumes: **Data** (layouts, plugins, fonts), **Config** (settings overlay, certs, seam JSON), **Media** (NAS library, typically read-only). The image bakes Fonts / Extensions / Filters and seeds them into Data. Config saves go to `/app/Config` so a recreate does not keep GPIO or a Pi resolution from the bundled JSON.

The image compiles **FFmpeg 7.1 with libsmbclient** (Ubuntu’s ffmpeg has no `smb` protocol), plus **smbclient**, **yt-dlp**, and **LibVLC** so the VLC Media Player extension can load. LibVLC adds a lot of size (codecs + plugins). Skip it if you only use FFmpeg/yt-dlp: `docker/build.ps1 -SkipVlc -Tar` (or `docker build --build-arg VLC=0`). YouTube and Network Shares work without compiling FFmpeg on the NAS. There is no sound card in the container: video still plays; ALSA is skipped so FFmpeg does not die before the first frame. VLC always starts with `--no-audio` in this image, even if `/proc/asound` lists a card that cannot be opened. `homeassistant.local` is mDNS — Docker bridge DNS will not resolve it; use the LAN IP or `extra_hosts`.

**Local Media** is the same folder browser as Network Shares (`GET /api/media/browse`). Docker lists `/app/Media`; the Pi still uses `Media/Videos` and `Media/Audio` next to the DLL. MKV/HEVC duration comes from `format.duration` (stream duration is often `N/A`), so the seek bar works. Nested paths play without `%2F` 404s.

Packed UDP send stays on a latest-wins thread. High-motion video stays dirty-deltas in [PixPlane](https://github.com/Jan1503/pixplane) (keys = first frame + 1s recovery).

The Pi install path is unchanged: persist next to `verpixeld.dll`, Pulse/ALSA audio, `~/verpixeld/Media/Videos`.

### 2026-08-23 — Composition root, scheduler, tests

The host is built from DI. `Program` parses CLI and runs Kestrel; `AddVerpixeldHost` registers the process-lifetime graph. `OutputRuntime.Start()` runs on first resolve so `CanvasManager` is sized from the live renderer. `HostOrchestrator` loads the default scene and wires the clock scheduler — timed layouts call `ILayoutLoaderService.LoadLayoutAsync` again (that path had been disconnected).

Media targeting empty/`Main` plays on a dedicated **MediaPlayer** overlay canvas so Main stays free for extensions. HA toast / voice / camera-alert overlays stay in Studio for placement but are not valid content-picker targets.

`verpixeld.Tests` (xUnit, no hardware/Kestrel) covers filter-parameter roundtrip, layout files in a temp directory, seam JSON (including legacy `columns` → 14-bit), the Main→MediaPlayer remap, and the scheduler handler. `dotnet test` from this repo runs on Windows without a Pi.

Studio: Camera Alert sits under Create (with the USB camera), GPIO/seam/HA use in-box disclosure arrows, and the media warning names the canvas that actually plays video.

### 2026-08-22 — Home Assistant: wall as a device, and better toasts

The wall can register as an MQTT device in Home Assistant (needs the MQTT integration / Mosquitto addon). Settings → Home Assistant → **Register devices over MQTT**.

| Entity | What it does |
|--------|----------------|
| `notify.verpixeld_wall` | Send a toast from automations (`notify.send_message`). MQTT notify entities have **no state**, so HA shows this as “unknown” — that is expected. |
| `text.verpixeld_toast` | Text field on a dashboard: type, submit, toast on the wall |
| `sensor.verpixeld_last_toast` | Last toast text; attributes hold title, severity, time |
| `select.verpixeld_layout` | Load a saved layout |
| `number.verpixeld_brightness` | Global brightness 0–100% |
| `switch.verpixeld_night_mode` | Enable the night-mode **schedule** (not “dim right now”) |
| `binary_sensor.verpixeld_night_active` | `on` only while the configured night window is in effect |

Wall toasts (persistent notifications, MQTT notify, dashboard text, or REST) are configurable: duration, BDF font, colours, default severity. Prefix HA `notification_id` with `error:`, `warning:`, `success:` or `info:` (or put `[error]` in the title) to pick the accent. Test from Settings without going through HA.

REST fallbacks: `POST /api/homeassistant/notify`, `POST /api/homeassistant/toast`.

Departure boards live in [CanvasManagement](https://github.com/Jan1503/canvasmanagement) as the **HA Departures** tile (HVV / HAFAS / RMV line badges).

### 2026-08-22 — Seam LUTs per colour depth, plugin hot-reload

Settings → Output → Network → **Seam correction** has separate **14-bit** and **8-bit** curves. Opening a tab live-locks the panel to that depth (`livemode`) so you calibrate the LUT you actually use. Plugin DLLs load from a memory copy; Settings → Plugins → **Reload plugins** (or `POST /api/plugins/reload`) picks up a new extension/filter without restarting the process.

### 2026-08-21 — 9-point scan-home seam curve

The ICND columns 63 / 127 / 191 / 255 get a 9-point 8-bit remap (plus optional gain/lift) before gamma. Host-side **Wall grey** fills the panel so you can match a neighbour column without the firmware test pattern bypassing the LUT. See [Scan-home seam correction](#scan-home-seam-correction).

### 2026-08-20 — Live 8/14-bit colour depth

Network walls follow the **max** `PanelColorBits` of visible canvases and switch with firmware 1.7 `livemode` — no panel reboot. Hide a 14-bit video canvas and a clock-only layout can drop back to 8-bit. See [Live 8/14-bit colour depth](#live-814-bit-colour-depth).

### 2026-08-19 — Public host

Initial public import: .NET 10 host, web UI, GPIO / network / HDMI / SPI / simulation outputs, media, voice, and the [CanvasManagement](https://github.com/Jan1503/canvasmanagement) sibling for canvases, extensions and filters.

---

## Scan-home seam correction

The four columns **63, 127, 191 and 255** on the 256×128 ICND wall do not match their neighbours. Highlights are too hot, shadows are too dead. That is a **known hardware issue**, not a bug in the composer.

### Why those four columns

The wall is two stacked 128×128 modules, 64-scan, with landscape mapping (`cfg_landscape + cfg_rot_cw + cfg_flip_x + cfg_flip_y`). `rowaddr 0` of each 1/64 scan group lands on those X coordinates. It is the **same physical first-line offset, shown four times** — not four module joints.

The offset is **nonlinear** (an S-curve): darker than the neighbour in the shadows *and* brighter in the highlights. Gain+lift (`out = in * Gain + Lift`) can squash contrast but cannot invert that curve. Chip registers (REG03 and similar) were already exhausted. Extra 595 slots, OE blanks or mux-phase tweaks on the RP2350 desynchronise the 595 from the ICND and add ghosts. The line cannot be made physically linear in firmware.

### What verpixeld does instead

[PixPlane](https://github.com/Jan1503/pixplane) remaps the 8-bit source **on those columns only**, before gamma:

```
9-point curve → 256-entry 8-bit LUT  →  global colour LUT  →  optional dither  →  Gain / Lift
```

Settings → Output → Network → **Seam correction** has two tabs (**14-bit** / **8-bit**). Each depth has its own curve — 14-bit video and 8-bit clocks do not match with one LUT. Opening a tab live-switches the panel to that depth (`livemode`); leaving Settings hands depth back to the visible canvases.

1. Pick the tab you want to match. Wait until the hint says the panel is locked to that depth.
2. Set **Gain/lift → 1 / 0** so only the curve is in play.
3. Turn **Wall grey** on (host fills the wall — firmware `t f` bypasses the LUT and cannot calibrate it).
4. Nudge the knot for that grey (`in 128`, `in 32`, …) until column 63 matches 62. Repeat at a few levels.
5. **Save seams** writes that tab into `seam_correction.json` (hot-reloaded). The four columns share one curve per depth.

A legacy file with only `columns` becomes the **14-bit** profile; 8-bit starts as identity. The file also keeps a top-level `columns` array (14-bit) so older readers still load something. You can paste a full 256-entry `lut` / `lutR` array. DeskCast still has a single PixPlane curve.

<!-- PHOTO seam-uncorrected: wall grey ramp, four scan-home columns -->
<!-- PHOTO seam-corrected: same after the 9-point curve -->
<!-- PHOTO seam-ui: Settings seam curve + wall-grey slider -->

This remains a **workaround**. The hardware is still wrong; the host just sends different PWM on those columns so they *look* like the rest of the wall.

## Live 8/14-bit colour depth

14-bit video looks right; 8-bit clocks and games run at a higher fps with fewer UDP drops. The RP2350 cannot keep both framebuffer layouts in 520 KB SRAM (14-bit×2 ≈ 448 KB, 8-bit×3 ≈ 384 KB), so older firmware needed a **reboot** to switch.

Firmware **1.7** adds `livemode 8|14`: reallocate RAM, no flash write, no reboot. verpixeld uses that whenever the **visible** canvases change:

| Canvas | Counts toward wall depth? |
|--------|---------------------------|
| Visible, opacity ≥ ~0.01 | Yes (`PanelColorBits` 8 or 14, default 14) |
| Hidden, or nearly transparent | No |
| HDMI / SPI / GPIO / simulation | Property ignored (those outputs are 8-bit bitmaps) |

Wall bits = **max** of the visible set. One 14-bit video canvas forces the whole panel to 14-bit; hide it and a clock-only layout can drop back to 8-bit without restarting verpixeld or the panel.

Sequence (network output only): stop UDP → `livemode` → wait until `/status` reports the new `bits` → reopen the streamer. `Network.ColorBits` in `appsettings.json` is still the **boot** default and must match firmware at process start. Live switches are not persisted — a power cycle comes back at that boot value.

Per-canvas control: studio inspector / canvas JSON `panelColorBits`. The type lives on `ICanvas` in [CanvasManagement](https://github.com/Jan1503/canvasmanagement). PixPlane’s `SetColorModeLiveAsync` is the HTTP call; `SetColorModeAsync` remains save+reboot for a permanent default.

---

## ✨ Features

### 🖼️ Display Management

| Feature | Description |
|---------|-------------|
| **Multi-Canvas System** | Layer multiple content sources with independent z-ordering, opacity, and brightness |
| **Layout Profiles** | Pre-defined layouts: FullScreen, HeaderContent, ThreePanel, SplitView, Dashboard |
| **Custom Overlays** | Create positioned overlay canvases for notifications, clocks, etc. |
| **Hot Reload** | Change content and settings without restarting |
| **Several walls** | Independent walls on one host, each with its own layouts, schedule and player — see [One host, several walls](#-one-host-several-walls) |
| **Output backends** | `gpio` / `network` / `hdmi` / `spi` / `simulation` — pick in Settings |
| **Panel discovery** | Network search, also from Docker + bind by `PanelId`; identify flash on the wall |
| **Seam correction** | 9-point 8-bit remap (+ optional gain/lift) for ICND scan-home columns 63/127/191/255 — see [Scan-home seam correction](#scan-home-seam-correction) |
| **Live colour depth** | 8/14-bit switch from visible canvases, no panel reboot (firmware 1.7+) — see [Live 8/14-bit colour depth](#live-814-bit-colour-depth) |
| **Image correction** | Global gamma / contrast / brightness / white-balance (all modes) |

### 🧩 Extensions (Content Plugins)

Extensions are dynamically loaded plugins that provide content for canvases:

- Clock displays (analog in 14 styles, digital, flip, word, Tetris, world time)
- Weather information
- RSS/News feeds
- Image slideshows
- Animations and visualizations
- Custom content via plugin API

### 🏠 Home Assistant Integration

Pull live state from Home Assistant over its WebSocket API (long-lived token, kept server-side). Tiles are CanvasManagement plugins; the connection, toasts and MQTT device live in the host.

**Tiles** (assign an extension to a canvas; searchable entity picker, `mdi:` icons):

- **HA Dashboard** — a dashboard made in Home Assistant, with its sections, widths, views and visibility, or a plain list of entities. Cards: tile, entity, entities, glance, gauge, history graph, weather, thermostat, media, clock, markdown and more. The account of the token needs access to the dashboard
  - `template:home` — clock, weather with a moving sky, the temperature of every room, and one line for lights, open windows and who is at home. It needs rooms (areas) in Home Assistant; a temperature sensor chosen in the settings of a room is the one shown
  - `template:energy` — where power comes from and what uses it, and the hours of today. It needs the energy dashboard of Home Assistant
  - `template:security` — a shield for "all secure", "open" or "alarm", with locks, doors and windows, smoke and water detectors, motion, who is at home and what happened last. A contact that does not report is shown as such, not as closed. It only shows what Home Assistant knows and is no alarm system
  - `template:room` — one room: temperature now and over the last 24 hours, humidity, lights, windows, heating, CO₂, music, motion. Pick the room under `View`; without one all rooms take turns
  - `template:home-demo`, `template:energy-demo`, `template:security-demo`, `template:room-demo` — the same with made-up values, without Home Assistant
  - To arrange them yourself, put `custom:verpixeld-home`, `-room`, `-security` and `-energy` cards, or parts of them such as the sky or the shield, on a dashboard of your own: see [docs/HA_CARDS.md](docs/HA_CARDS.md)
  - If one takes the wrong sensor, name the right one in `Use Entities` or the wrong one in `Leave Out Entities`
- **HA Sensor** — one entity: value + unit + icon, threshold colouring, on/off badge, “last changed” age, state remapping, optional history sparkline
- **HA Grid** — several entities on one canvas
- **HA Graph** — history line/area for a numeric entity, seeded from the HA History API
- **HA Energy** — house / solar / grid / battery as a ring or split bar
- **HA Weather** — `weather.*` condition + temperature with an animated sky (Open-Meteo Weather remains as a no-HA fallback)
- **HA Now Playing** — `media_player.*` title / artist / progress
- **HA Climate** — `climate.*` current vs setpoint arc, coloured by `hvac_action`
- **HA Waste** — next bin dates from HA date sensors
- **HA Departures** — HVV / HAFAS / RMV-style board (coloured line badges, destination, countdown or clock time). Needs a sensor whose `departures` / `next` attribute is a JSON list

**Wall toasts** — HA persistent notifications as a bottom banner (z=340). Settings → Home Assistant → Toast: enable, duration, BDF font, colours, default severity. Per-toast severity from `notification_id` prefix (`error:`, `warning:`, `success:`, `info:`) or `[error]` in the title.

**MQTT device** — with Mosquitto / MQTT integration, the wall appears under **Devices → verpixeld**. Notify + dashboard text for toasts, layout select, brightness, night-mode schedule switch, night-active binary sensor. Native HA notification drawer (the bell) stays HA-side; use `persistent_notification` if you want both the bell and the wall.

**Audio board device** — with an audio board selected, a second device **verpixeld audio** appears: volume, mute, now playing, playback state, radio station, play/pause, stop, next, previous, remember song, sleep timer, alarm, next alarm, wall spectrum and board online (topics `verpixeld/audio/#`).

**Integration** — [verpixeld-homeassistant](https://github.com/Jan1503/verpixeld-homeassistant) adds every wall to Home Assistant without MQTT: light, media player with search, queue and announcements, live picture, layouts, alarm clock, and extensions, cameras or pictures for a while on top of the layout. Home Assistant finds the host by itself when both are connected and MQTT is there. It has everything the MQTT devices have, so those can be switched off then.

**REST:** `GET /api/homeassistant/status`, `GET /api/homeassistant/entities`, `GET /api/homeassistant/dashboards`, `POST /api/homeassistant/toast`, `POST /api/homeassistant/notify`.

### 🧲 Live Layer Editor

- Drag, resize and reorder canvases directly over the live MJPEG preview
- **Rotate** shows several items on one canvas in turn, with its own interval and fade or instant change. **Sync all canvases** makes every canvas of the layout switch at the same moment
- **Duplicate** copies size, position (offset), appearance, extension config and rotation steps
- Per-canvas **opacity**, **brightness**, **z-order**, **rename**, **hide**, **lock**, **aspect lock**, and **transparent background**
- Arrow-key nudge (1 px / Shift+grid); Alt+Arrow when a game owns the arrows; Ctrl+Z undo
- Overlap hatching on the selected canvas where a higher layer covers it
- Align / fit tools in the inspector; snap defaults to 4 px; stage refits on window resize
- Extensions reflow to the new size automatically

### 🎨 Visual Filters

Real-time post-processing filters applied to the entire display:

- **Color Adjustments**: Brightness, contrast, saturation, hue shift
- **Effects**: Blur, sharpen, pixelate, noise
- **Artistic**: Color tint, gradient overlay, vignette
- **Corrections**: Gamma, color temperature

### 📅 Scheduling

Automated layout switching based on time with daily/weekly schedules, priorities, and manual override. When a slot fires, the host loads that saved scene (`ILayoutLoaderService`).

### 🌙 Night Mode

Automatic brightness management with configurable time ranges (default 22:00–07:00), day/night brightness, and a gradual transition. The Home Assistant switch only **enables the schedule**; `binary_sensor.verpixeld_night_active` is `on` while that window is actually in effect. Outside the window the panel stays at day brightness (often 100%).

A brightness set for all walls on the overview holds until the next change between day and night; a wall that is off stays off through it.

### 📷 Camera Streaming

Stream live video from any device camera to the display with configurable FPS and real-time downsampling. A USB camera can be connected to the host or to the Pi receiver of a wall.

### ✏️ Drawing Mode

Interactive drawing with freehand tools, shapes, color picker, and the ability to save/load drawings.

### 🎬 Media Player

Full video and audio playback system powered by FFmpeg:

- **Media layer** — By default video plays on its own canvas `MediaPlayer` (z 200, above the layout, below alerts and toasts), so Main keeps its content. Move and resize it in Studio while something plays; the place and size are kept (`MediaLayer` in the settings) and a playing video follows within a second. Pick another canvas under "Target Canvas" to play there instead. When the playing canvas goes away (deleted, recreated, layout loaded) the video continues on the media layer
- **Player bar** — State, picture of what plays, transport, drag-to-seek progress bar, `LIVE` for radio, volume and mute (on the audio board when it is the output). Play on a stopped bar starts the last item again, whatever its source (`POST /api/media/replay`)
- **Audio tracks** — Track list of whatever plays (`GET /api/media/audio-tracks-current`); a new film starts on track 1
- **Local files** — Folder browser (same UX as Network Shares). Docker: the `/app/Media` mount. Pi: `Media/Videos` and `Media/Audio` next to the DLL
- **Network Streaming** — Native SMB/CIFS via FFmpeg libsmbclient (image includes it; on the Pi compile with `--enable-libsmbclient`)
- **YouTube** — Stream YouTube videos via `yt-dlp` with automatic format selection
- **Generic Streams** — Play any HTTP/HTTPS/RTSP/RTMP stream URL directly (e.g. IP cameras)
- **Audio-Only Mode** — Efficient playback for MP3/FLAC/etc without video decoding overhead
- **Bluetooth Audio** — Output audio to Bluetooth speakers via PulseAudio
- **A/V Sync Control** — Real-time audio/video synchronization with configurable offset (±5 seconds)
- **Configurable Video Scaling** — Choose FFmpeg scale filter per stream (area, lanczos, bicubic, gauss, etc.)
- **Hardware Acceleration** — V4L2 M2M hardware decoding on Raspberry Pi for efficient video playback
- **Seeking Support** — Full seek support for local and network files. The position holds the target until the restarted FFmpeg shows its first frame; quick seeks queue and the last one wins
- **Metadata Extraction** — ID3 tags and container metadata (title, artist, album, etc.)
- **Playlist Support** — The folder of the started track, with shuffle, repeat and auto-advance
- **Pause/Resume** — Signal-based pause using SIGSTOP/SIGCONT (Linux)
- **Pre-buffering** — Configurable frame buffering for smooth A/V sync on network streams
- **Audio Visualizer** — Real-time FFT-based audio visualization with multiple modes and color schemes

### ⭐ Favorites & History

Save and replay your media with full context:

- **Favorites** — Save any currently playing media (video, audio, YouTube, network stream) with a custom name
- **A/V Sync Remembered** — Audio sync offset is saved per-favorite and re-applied on playback
- **Audio Track Remembered** — The audio track chosen when saving is used whenever the favorite starts (web, panel, auto-play, Home Assistant)
- **Scale Filter Remembered** — The chosen video scaling algorithm is saved and restored
- **Thumbnail Extraction** — Pictures for favorites and history: a video frame, or the cover embedded in an audio file; network files get theirs in the background. A replay keeps the picture
- **Recently Played History** — Persistent list of recently played media with one-click replay
- **Auto-Play** — Sequential or shuffled playback through your entire favorites list with animated loading screens between tracks

### 📹 Camera Motion Alerts

Automatic camera feed display triggered by motion detection webhooks:

- **Webhook Trigger** — Simple `POST /api/alert/trigger` endpoint for any camera's HTTP action
- **Auto-Display** — Pauses current media playback and shows camera stream on a high-priority overlay canvas
- **Auto-Dismiss** — Configurable timeout (5–120 seconds) with automatic return to normal
- **Re-trigger Reset** — Consecutive motion events reset the timeout timer
- **Manual Dismiss** — Dismiss button in the GUI or via API
- **Resume Playback** — Automatically resumes paused media when the alert ends
- **Animated Connecting Screen** — Surveillance-style animated overlay while the camera stream connects
- **Double-Buffered Rendering** — Decode pipeline decoupled from display for flicker-free camera feed
- **RTSP Optimized** — TCP transport, low-latency flags, and tuned probe settings for IP cameras
- **Configurable Scale Filter** — Choose the downscaling algorithm for the camera stream
- **Persistent Config** — Stream URL, timeout, and settings saved to disk

### 🖼️ Image & Video Upload

Upload media directly from any device (phone, tablet, desktop) to the LED matrix:

- **Photo Upload** — Select or drag-drop images (JPG, PNG, GIF, WebP) to instantly display on the matrix
- **Video Upload** — Load video files, seek to any frame, and stream frames to the display at configurable FPS
- **Drag & Drop** — Full drag-and-drop support in the web interface
- **Auto-Scaling** — Images automatically scaled to the display resolution
- **Uses Existing Pipeline** — Leverages the `/api/draw/apply/{canvasName}` endpoint, no new backend needed

### 🤖 AI Art Generation

Generate unique artwork for your LED matrix using AI image generation:

- **Azure OpenAI (Default)** — Supports DALL-E 3 and GPT Image models via Azure credits
- **OpenAI (Alternative)** — Direct OpenAI API support for DALL-E 3, GPT Image 1, GPT Image 1 Mini
- **Text-to-Image** — Describe what you want and the AI generates it; results are cropped to the wall aspect and nearest-neighbour scaled (pixel-art / 8-bit posterize)
- **Image-to-Image** — Upload a photo, or send a gallery/history image, and have the AI stylize it
- **Style Presets** — Pixel Art, Retro 8-bit, Neon Synthwave, Abstract, Photograph, Watercolor, Oil Painting, Comic, Minimalist, Cyberpunk
- **Quality Control** — Low/Medium/High quality settings to balance speed and detail
- **Generation History** — Browse and re-apply past generations; PNG files on disk, not base64 in JSON
- **Scheduled Auto-Generation** — Prompts and intervals, last/next run in the UI, **Run now** to fire one immediately
- **Live Preview** — Pixelated preview at the live display resolution before applying
- **Gallery with Overlay Display** — Save generated images to a gallery, browse thumbnails, stylize again, and apply to a **selected canvas** via an overlay (z=250) that stays above running extensions until dismissed
- **Gallery Slideshow** — Auto-cycle through gallery images with configurable interval and shuffle/sequential order
- **Persistent Configuration** — API keys and schedule settings saved to disk

### 🎙️ Voice Assistant

A full voice assistant that listens for a wake word, understands spoken commands in any language, and responds with actions and spoken audio:

- **Wake Word Detection** — Trigger with a custom keyword (Azure Custom Keyword `.table` model)
- **Unified Keyword + STT Pipeline** — Single audio stream for keyword detection and cloud speech-to-text, eliminating the gap between wake word and command recognition
- **Follow-Up Listening** — If you pause after the wake word ("Hey Pixel" ... "wie spät ist es?"), the system automatically listens for your follow-up command
- **Fast-Path Instant Commands** — Simple commands like "Stop", "Pause", "Leiser", "Kamera aus" execute instantly without LLM roundtrip (~0ms vs 1-3s)
- **Intent Classification via LLM** — Complex commands are routed through Azure OpenAI (GPT-4o/GPT-5) to classify intent and generate a natural-language response
- **Text-to-Speech** — Spoken responses via Azure TTS with configurable voice (German/English voices available)
- **Audio Ducking** — Music volume is automatically lowered during voice responses and restored afterward, so TTS is always clearly audible over background music (configurable volume level)
- **Non-Blocking Feedback** — After the assistant speaks, the response text stays visible on the display for a reading period while the listen loop resumes immediately, so you can speak a new command without waiting
- **Smart Overlay Management** — AI images, camera feeds, and feedback overlays are automatically dismissed when a new voice command is received
- **Stale Audio Prevention** — Audio capture is paused during command processing (LLM, image generation, TTS) and resumed with fresh audio when listening restarts, ensuring instant wake word detection
- **Content Filter Resilience** — When Azure's content filter blocks or drops the LLM response, the system falls back to local intent detection (recognizing German draw commands like "male", "zeichne" automatically)
- **Push-to-Talk** — Manual trigger via web UI button in addition to wake word

Supported voice commands:

| Command Type | Examples | Action |
|---|---|---|
| **AI Image Generation** | "Male einen Drachen", "Paint a sunset" | Generates and displays an AI image (auto-dismissed on next command) |
| **Questions & Chat** | "Wie spät ist es?", "Tell me a joke" | LLM answers, response spoken aloud |
| **Media Control** | "Pause", "Nächstes Lied", "Stop" | Controls media player playback (fast-path, instant) |
| **Volume** | "Lauter", "Leiser", "Ton aus" | Adjusts media volume (fast-path, instant) |
| **Brightness** | "Licht an", "Display aus", "Helligkeit auf 80" | Adjusts LED matrix brightness (fast-path for on/off) |
| **Extension Switching** | "Zeig die Uhr" | Switches active display extension |
| **Music Search** | "Spiele Bohemian Rhapsody", "Play something by Daft Punk" | Searches YouTube Music and plays the top result |
| **Music Radio** | "Spiele Trance Musik", "Spiele Jazz" | Starts endless genre radio — shuffled playback with auto-refill |
| **Internet Radio** | "Spiele Techno Radio", "Play jazz radio" | Searches and plays a live internet radio station |
| **Show Camera** | "Zeig mir die Kamera", "Zeig USB-Kamera" | Shows alert (IP/RTSP) or local USB camera on the display |
| **Hide Camera** | "Kamera aus", "Kamera stopp" | Dismisses any active camera feed (fast-path, instant) |

### 🎵 Music Search & Radio

Search and play music from YouTube Music or internet radio — by voice or through the web interface:

- **YouTube Music Integration** — Search for songs, artists, or albums using the YouTubeMusicAPI (no API key required)
- **Songs vs Music Videos** — Toggle between audio tracks (with album art) and actual music videos
- **Audio-Only Mode** — Play songs without overlaying the display, keeping the current content visible (default for voice commands)
- **Voice-Triggered** — Say "Hey Pixel, spiele Bohemian Rhapsody von Queen" to search and play instantly
- **Genre Radio** — Say "Hey Pixel, spiele Trance Musik" to start endless genre playback with shuffled tracks and automatic queue refill
- **Internet Radio** — Search and play live internet radio stations by genre using the Radio Browser API (free, no API key required)
- **Radio page** (Media → 📻 Radio) — Saved stations with logos (play, reorder, rename, remove), search by name, genre and country sorted by plays, votes, trend or bitrate, genre chips, stations by stream address, recently played, song titles read from the stream (ICY), earlier songs, previous / next station, import and export as JSON
- **Sleep timer** — 15 minutes to 2 hours; the audio board fades out over the last 20 seconds (`/api/sleep`)
- **Radio alarm clock** — Alarms with weekdays, station, target volume and fade-in on the Radio page (`/api/alarms`); the first alarm is also on the audio board's panel
- **Songs** — Every song title heard on the radio, and songs remembered from the panel, the web page or Home Assistant, each one click away from a YouTube Music search (`/api/songs`)
- **Wall spectrum from the audio board** — The visualizer can run on the audio board's spectrum, so the wall gets one without a local audio device
- **Home Assistant: audio board** — A second MQTT device `verpixeld audio`: volume, mute, now playing, playback state, radio station, play/pause, stop, next, previous, remember song, sleep timer, alarm, next alarm, wall spectrum, board online
- **Audio board panel** — The 3.5" verpixeld-audio panel plays favorites and radio stations, loads layouts, sets wall brightness, shuffle, repeat, sleep timer and A/V sync
- **Click-to-Play Results** — Search results displayed as a list with title, artist, album, and duration
- **yt-dlp Playback** — Uses the existing media player pipeline (yt-dlp + FFmpeg) for reliable playback
- **Error Handling** — Restricted or unavailable videos show a clear error message in the UI and via voice

### 🖥️ System Console

Live backend log streaming to the web interface:

- **Real-time Log Viewer** — All `Console.WriteLine` output captured and streamed to a dedicated Console tab
- **Search & Filter** — Filter logs by keyword in real-time
- **Auto-scroll** — Follows new output automatically with pause/resume control
- **Ring Buffer** — Memory-efficient circular buffer keeps recent log history

### 🎵 Audio Output & Bluetooth

Comprehensive audio output management:

- **Sound at the wall** — Network audio boards and the sound card of a Pi receiver, over [PixTone](https://github.com/Jan1503/pixtone)
- **PulseAudio Integration** — Full control over audio routing and volume
- **Bluetooth Discovery** — Scan, pair, and connect Bluetooth speakers from the web interface
- **Device Selection** — Switch audio output between ALSA, PulseAudio sinks, and Bluetooth devices
- **Volume Control** — System-wide volume adjustment with mute toggle
- **Real-time Updates** — Server-Sent Events for instant UI feedback on volume/device changes

### 📺 Live Matrix Preview

Real-time visualization of the LED matrix output in the web browser:

- **MJPEG Stream** — Live video stream of the composited canvas output, viewable from the Settings tab
- **Zero Overhead** — Frames are only encoded when a viewer is connected; no performance cost when inactive
- **Scalable View** — Adjustable 1x–4x scale slider with pixelated rendering for crisp pixel visibility
- **All Modes** — Works in both hardware mode (remote monitoring) and simulation mode (development)
- **Snapshot API** — Single-frame JPEG capture via `/api/preview/frame`

### 🖥️ Simulation Mode

Run verpixeld without physical LED matrix hardware:

- **No Hardware Required** — Set `"App": { "OutputMode": "simulation" }` (or the older `"SimulationMode": true` when `OutputMode` is empty)
- **Full Feature Parity** — All services, extensions, media playback, and the web UI work identically
- **Live Preview** — Use the Live Matrix Preview to see the canvas output without an LED panel
- **Development Friendly** — Develop and test on Windows/Mac/Linux without a Raspberry Pi

### 🔒 Certificate Management

Manage HTTPS certificates through the web interface:

- **Certificate Info** — View current certificate details (subject, issuer, expiry, thumbprint, self-signed status)
- **Custom Upload** — Upload a `.pfx` / `.p12` certificate with password on the overview page (`/walls`)
- **Regenerate** — Generate a new self-signed certificate with current local IPs/hostnames
- **Auto-Generation** — Self-signed certificate created automatically on first run if none exists
- **Configurable Path** — Override certificate path and password in `appsettings.json`

---

## 🏗️ Architecture

Two programs lie in one folder:

| Program | What it does |
|---------|--------------|
| **Orchestrator** (`verpixeld.dll`, the one you start) | Web page, HTTPS and certificate, list of walls (`Config/orchestrator.json`), settings all walls have in common (`Config/shared.json`: Home Assistant and AI access, network shares, radio stations), the audio panels and which wall has them (`Config/panels.json`), rooms, doorbell and smoke alarm on them (`Config/panel_home.json`), start and supervision of their processes, and the way to them: `/wall/<id>/…` goes to that wall, everything that names none to the default wall. It has no canvas, no output and no player |
| **Wall** (`verpixeld.Wall.dll`, one process per wall) | Everything below. It listens on the machine itself only, reads and writes `Data/Walls/<id>/`, and knows no other wall |

```mermaid
flowchart TB
    B["Browser, panels, scripts"] -- "HTTP / HTTPS" --> O["Orchestrator"]
    O -- "starts it, says who it is" --> A["Wall process<br/>Data/Walls/living-room"]
    O -- "passes requests on" --> A
    O --> C["Wall process<br/>Data/Walls/hallway"]
    A --> OA["its panels and speakers"]
    C --> OC["its panels and speakers"]
```

The two share only `verpixeld.Contracts` (messages) and `verpixeld.Common` (logging, certificate, settings files, Home Assistant client); neither references the other, and a test keeps it that way. Media files, extensions, filters and fonts are shared by all walls.

Inside a wall, the **composition root** is `AddVerpixeldHost`: singletons for one process / one display. Hardware `Initialize` happens inside the `OutputRuntime` factory so width/height are known before `CanvasManager` is constructed. After `app.Build()`, `HostRuntime.Start` starts the render loop and HA; `WallStartup.StartLocalModeAsync` loads the default scene and starts playlist, rotation, and the layout scheduler.

```text
┌─────────────────────────────────────────────────────────────────┐
│                       Web Control Panel                         │
│                     (HTML/CSS/JavaScript)                       │
│  Tabs: Layouts│Schedule│Canvas│AI│Media│Effects│Voice│Console│  │
└─────────────────────────────────────────────────────────────────┘
                                │
                                ▼
┌─────────────────────────────────────────────────────────────────┐
│                        ASP.NET Core API                         │
│  ┌──────────┐ ┌──────────┐ ┌──────────┐ ┌──────────┐            │
│  │  Layout  │ │  Media   │ │ YouTube  │ │Favorites │            │
│  │Endpoints │ │Endpoints │ │Endpoints │ │Endpoints │            │
│  ├──────────┤ ├──────────┤ ├──────────┤ ├──────────┤            │
│  │  Alert   │ │   AI     │ │  Audio   │ │  Log     │            │
│  │Endpoints │ │Endpoints │ │Endpoints │ │Endpoints │            │
│  ├──────────┤ ├──────────┤ ├──────────┤ └──────────┘            │
│  │  Voice   │ │  Music   │ │ Preview  │                         │
│  │Endpoints │ │Endpoints │ │Endpoints │                         │
│  └──────────┘ └──────────┘ └──────────┘                         │
└─────────────────────────────────────────────────────────────────┘
                                │
                                ▼
┌─────────────────────────────────────────────────────────────────┐
│                         Core Services                           │
│  ┌────────────────┐ ┌────────────────┐ ┌─────────────────────┐  │
│  │LayoutManager   │ │ContentManager  │ │ ScheduleManager     │  │
│  ├────────────────┤ ├────────────────┤ ├─────────────────────┤  │
│  │MediaPlayerSvc  │ │ AlertService   │ │ FavoritesService    │  │
│  ├────────────────┤ ├────────────────┤ ├─────────────────────┤  │
│  │AudioOutputSvc  │ │AiImageService  │ │ NetworkShareService │  │
│  ├────────────────┤ ├────────────────┤ ├─────────────────────┤  │
│  │ LogService     │ │AiChatService   │ │ MusicSearchService  │  │
│  ├────────────────┤ ├────────────────┤ ├─────────────────────┤  │
│  │VoiceCommandSvc │ │RadioBrowserSvc │ │ FrameStreamService  │  │
│  ├────────────────┤ ├────────────────┤ ├─────────────────────┤  │
│  │AlarmService    │ │MediaProbeSvc   │ │ FfmpegCapabilities  │  │
│  └────────────────┘ └────────────────┘ └─────────────────────┘  │
└─────────────────────────────────────────────────────────────────┘
                                │
                                ▼
┌─────────────────────────────────────────────────────────────────┐
│                          Canvas Management                      │
│             (Multi-layer composition, z-ordering & filters)     │
│                                                                 │
│  z=100: Extensions   z=200: Media   z=250: AI/Gallery Overlay   │
│  z=300: CameraAlert  z=340: HA Toast  z=350: VoiceFeedback      │
└─────────────────────────────────────────────────────────────────┘
                                │
                                ▼
┌─────────────────────────────────────────────────────────────────┐
│                       OutputRuntime                             │
│                  (one active IMatrixRenderer)                   │
│  ┌──────────┐ ┌──────────┐ ┌──────────┐ ┌──────────┐ ┌────────┐ │
│  │  gpio    │ │ network  │ │   hdmi   │ │   spi    │ │  sim   │ │
│  │ HUB75    │ │ PixPlane │ │ /dev/fb0 │ │ VPX2     │ │preview │ │
│  │ rpi-rgb  │ │ UDP:7777 │ │  HDMI    │ │ spidev   │ │        │ │
│  └──────────┘ └──────────┘ └──────────┘ └──────────┘ └────────┘ │
│                        │                                        │
│                        ▼                                        │
│               ┌──────────────────┐                              │
│               │ FrameStreamSvc   │ ──► MJPEG Live Preview       │
│               │ (on-demand JPEG) │                              │
│               └──────────────────┘                              │
└─────────────────────────────────────────────────────────────────┘
```

### 🎵 Media Player Architecture

```text
┌─────────────────────────────────────────────────────────────────┐
│                      MediaPlayerService                         │
│              (Orchestrates video/audio playback)                │
│  ┌───────────────┐  ┌──────────────────┐  ┌──────────────────┐  │
│  │  VideoPlayer  │  │ AlsaAudioService │  │ NetworkShareSvc  │  │
│  │  (FFmpeg)     │  │  (System Volume) │  │ (SMB Credentials)│  │
│  └───────────────┘  └──────────────────┘  └──────────────────┘  │
│  ┌───────────────┐  ┌──────────────────┐  ┌──────────────────┐  │
│  │ YouTubeService│  │ FavoritesService │  │ Auto-Play Queue  │  │
│  │  (yt-dlp)     │  │ (JSON Persist)   │  │ (Sequential/Shuf)│  │
│  └───────────────┘  └──────────────────┘  └──────────────────┘  │
│  ┌───────────────┐  ┌──────────────────┐                        │
│  │MediaProbeSvc  │  │FfmpegCapabilities│                        │
│  │(metadata/info)│  │(avail/hw checks) │                        │
│  └───────────────┘  └──────────────────┘                        │
└─────────────────────────────────────────────────────────────────┘
                                │
                                ▼
┌─────────────────────────────────────────────────────────────────┐
│                      AudioOutputService                         │
│         (PulseAudio/ALSA routing, Bluetooth management)         │
└─────────────────────────────────────────────────────────────────┘

┌─────────────────────────────────────────────────────────────────┐
│                        AlertService                             │
│          (Camera motion alerts, independent canvas z=300)       │
│  ┌───────────────┐  ┌──────────────────┐  ┌──────────────────┐  │
│  │ FFmpeg Decode │  │ Double-Buffered  │  │  Auto-Dismiss    │  │
│  │ (RTSP/HTTP)   │  │ Display Loop     │  │  Timer           │  │
│  └───────────────┘  └──────────────────┘  └──────────────────┘  │
└─────────────────────────────────────────────────────────────────┘
```

**Supported Protocols:**

- `smb://` — SMB/CIFS network shares (requires FFmpeg with libsmbclient)
- `rtsp://` — RTSP camera streams (TCP transport, optimized for IP cameras)
- `http://` / `https://` — HTTP streams, HLS, HTTP-FLV
- `rtmp://` — RTMP streams
- YouTube URLs — via `yt-dlp` automatic format extraction
- Local filesystem paths

---

## 🚀 Getting Started

### Prerequisites

Depends on the output you use:

| Path | You need |
|------|----------|
| **Network panel** | Panel flashed with [verpixeld-panel](https://github.com/Jan1503/verpixeld-panel), LAN, `OutputMode: "network"` (Pi **or** Docker on a NAS) |
| **Docker on a NAS** | linux-x64, Portainer/TrueNAS, `docker/build.ps1 -Tar` — network output only; see [Docker on a NAS](#docker-on-a-nas) |
| **Pi as receiver** | Raspberry Pi with a HUB75 wall and the [verpixeld receiver](https://github.com/Jan1503/verpixeld-receiver#install); verpixeld runs on another machine |
| **Pi GPIO HUB75** | Raspberry Pi 4 (or 3) that runs verpixeld itself, HUB75 wall, [rpi-rgb-led-matrix](https://github.com/hzeller/rpi-rgb-led-matrix) |
| **HDMI wall** | Pi with `/dev/fb0` + sender card, `OutputMode: "hdmi"` |
| **SPI bridge** | Pi SPI enabled + RP2040 firmware, `OutputMode: "spi"` |
| **Dev / no hardware** | Any OS, `OutputMode: "simulation"`, Live Preview in Settings |
| **Desktop mirroring** | [DeskCast](https://github.com/Jan1503/deskcast) on Windows → panel (`:7777`) or verpixeld Network Stream Player (`:65506`) |

Common stack:

- .NET 10.0 ASP.NET Core Runtime (framework-dependent publish)
- FFmpeg with SMB support for network shares (on the Pi see the [build guide](docs/FFMPEG_SMB.md); the Docker image already includes it plus yt-dlp)
- `yt-dlp` (optional, YouTube — install a current binary, not the apt package)
- Sibling checkouts: `CanvasManagement`, `pixplane`, `pixtone`, and rpi-rgb-led-matrix one level up (see step 1)

### Installation

1. **Clone the siblings**
   ```bash
   git clone https://github.com/Jan1503/verpixeld.git
   git clone https://github.com/Jan1503/canvasmanagement.git CanvasManagement
   git clone https://github.com/Jan1503/pixplane.git
   git clone https://github.com/Jan1503/pixtone.git
   # The project refers to the C# binding of the LED library here, also for builds without GPIO:
   git clone https://github.com/hzeller/rpi-rgb-led-matrix.git '../!Repos/rpi-rgb-led-matrix'
   # Copy the template, then edit OutputMode / Network.Host / Matrix size.
   cp verpixeld/verpixeld.Orchestrator/appsettings.example.json verpixeld/verpixeld.Orchestrator/appsettings.json
   # appsettings.json is gitignored (LAN IPs, cert password, HA token).
   ```

2. **GPIO only — build rpi-rgb-led-matrix** (on the Raspberry Pi)

   ```bash
   git clone https://github.com/hzeller/rpi-rgb-led-matrix
   make -C rpi-rgb-led-matrix/lib
   mkdir -p ~/verpixeld
   cp rpi-rgb-led-matrix/lib/librgbmatrix.so.1 ~/verpixeld/
   ```

   Skip this step for network / HDMI / SPI / simulation.

3. **Build & gather everything** from the **CanvasManagement** folder (bundles the app + all extensions, filters and fonts):
   ```powershell
   ./deploy.ps1 -Configuration Release -Rid linux-arm64 -FontsSource <folder-with-clean-.bdf-files>
   ```
   Or build just verpixeld: `dotnet publish -c Release -r linux-arm64 -o <folder>` in `verpixeld.Wall/`, then the same in `verpixeld.Orchestrator/` with the same folder. To try it on your PC: `dotnet run --project verpixeld.Orchestrator`.

   Host tests (no Pi, no panel): `dotnet test` from this repository (`verpixeld.Tests`). Canvas engine tests live in the [CanvasManagement](https://github.com/Jan1503/canvasmanagement) sibling.

4. **Deploy to Raspberry Pi**
   ```bash
   rsync -av --exclude /appsettings.json deploy/ pi@raspberrypi:/home/pi/verpixeld/
   ```
   Do not add `--delete`: settings, layouts and media are in the same folder on the Pi.

5. **Pick an output** in `appsettings.json` (or later in the web UI):
   ```json
   "App": { "OutputMode": "network", "DisplayWidth": 256, "DisplayHeight": 128 }
   "Network": { "Port": 7777, "ColorBits": 14, "PanelId": "<chip-id or empty>" }
   ```
   `ColorBits` is the boot default (`8` or `14`) and must match the firmware at startup. After that, verpixeld live-switches the panel to the highest `panelColorBits` of visible canvases (network output only). Empty `PanelId` uses `Network.Host`; a bound id is looked up at boot and again whenever the panel stops answering, so it keeps its place when its address changes (DHCP-safe).

6. **System, runtime and service of the Pi** — see the [Raspberry Pi Setup Guide](docs/RASPBERRY_PI_SETUP.md). For updates, [UPDATE.md](https://github.com/Jan1503/canvasmanagement/blob/main/UPDATE.md).

7. **Web UI**
   - HTTP: `http://<pi-ip>:5000`
   - HTTPS: `https://<pi-ip>:5001`

### Docker on a NAS

Network output only. The Pi host must be **stopped** while the container sends to UDP 7777.

1. On a machine with Docker Desktop (linux-x64):
   ```powershell
   powershell -NoProfile -File docker/build.ps1 -Tar
   ```
   Produces `docker/verpixeld-nas.tar` (`verpixeld:nas`). Fonts, extensions and filters are baked in. LibVLC is on by default (VLC player). Omit it for a smaller image: `docker/build.ps1 -SkipVlc -Tar`.

2. Portainer: **Images → Import** that tar (not “Build from upload”). Tag `verpixeld:nas`. `pull_policy: never`.

3. Stack from `docker/docker-compose.yml`. Set `Network__Host` to the **panel** IP: it becomes the first wall when the container starts for the first time. After that change panels in the web page. Example volume layout:
   - host data → `/app/Data` (layouts, plugins, fonts)
   - host config → `/app/Config` (list of walls, web server settings, `server.pfx`)
   - NAS media library → `/app/Media` (read-only is fine)

   Do not bind the same host path to Data and Config. Do not create `Videos/` / `Audio/` folders inside a NAS library from the container.

4. Web UI: `http://<nas-ip>:5000` (HTTPS off in the image). Local Media browses `/app/Media` folder by folder.

`DOTNET_RUNNING_IN_CONTAINER` (or `/.dockerenv`) switches persist paths: Pi keeps files next to the DLL; Docker keeps the web server settings in `/app/Config` and plugins/fonts on the Data volume. The walls are in `Data/Walls/` either way. File watchers on `/app` are disabled so Kestrel starts when Data/Config/Media are mounts. The power button of a wall's page restarts that wall; the one on the overview reboots a Pi, and in Docker it exits the process — keep `restart: unless-stopped` so Docker starts it again.

Bridge DNS has no mDNS: use a LAN IP for Home Assistant, or `extra_hosts`.

---

## 🔌 API Reference

verpixeld exposes a comprehensive REST API for integration with external systems.

### Key Endpoints

| Method | Endpoint | Description |
|--------|----------|-------------|
| `GET` / `POST` | `/api/walls` | All walls with state, size, memory and light (on, brightness, night mode), plus id, version and API level of the host / add one `{name, host}` |
| `PUT` / `DELETE` | `/api/walls/{id}` | Rename `{name}` / remove |
| `GET` | `/api/walls/panels` | LED panels found in the network and the wall that uses each (UDP 7778 + HTTP `/status`, takes about 3 s); `?address=` asks only that one |
| `POST` | `/api/walls/light` | Switch or dim all walls: `{on, brightness, nightMode}`, each optional (brightness 1–100) |
| `POST` | `/api/walls/{id}/light` | The same for one wall |
| `POST` | `/api/walls/{id}/restart` | Restart one wall |
| `PUT` | `/api/walls/{id}/default` | Make it the default wall, which answers addresses that name none |
| any | `/wall/{id}/api/…` | The endpoints below for this wall; without `/wall/{id}` the default wall answers |
| `GET` | `/api/state` | Everything a remote control needs in one answer: light, layout, what is on the canvases, player, sleep timer. `lists` changes when layouts, favorites, stations or remembered songs do |
| `GET` | `/api/state/events` | The same as server-sent events: once at the start and again after every change. `settings` of a content goes up when a setting of its extension changes |
| `GET` | `/api/extensions/available` | All extensions with their parameters (type, limits, default), presets and actions |
| `GET` | `/api/canvas/{name}/extension` | The extension on a canvas: description, parameters, presets, actions and `settings`, the values now |
| `PUT` / `DELETE` | `/api/canvas/{name}/extension` | Put an extension on a canvas: `{extension, settings}` (`settings` optional) / take it away |
| `PATCH` | `/api/canvas/{name}/extension/settings` | Change only the parameters named, e.g. `{"ShowSeconds": false}`. If one is not possible, none is changed and `detail` says why for each |
| `POST` | `/api/canvas/{name}/extension/restart` | Start the extension afresh with its settings |
| `DELETE` | `/api/canvas/{name}/extension/settings` | Bring every setting back to its default |
| `POST` | `/api/canvas/{name}/extension/presets/{id}` | Give the extension the look of a preset |
| `POST` | `/api/canvas/{name}/extension/actions/{action}` | Do something the extension offers: `{arguments: [...]}`, optional |
| `GET` / `POST` / `DELETE` | `/api/show` | Something over the whole wall for a while: `{extension, config}`, `{cameras: [addresses of one camera]}` or `{image}`, each with optional `title` and `seconds`. The layout below goes on; `DELETE` ends it early |
| `GET` | `/api/media/status` | Full media player status (playback, position, metadata, alert state) |
| `GET` | `/api/media/browse` | Folder listing for Local Media (`path=` relative to the Media root) |
| `POST` | `/api/media/play/{filename}` | Play a local video file |
| `POST` | `/api/media/pause` | Toggle pause/resume |
| `POST` | `/api/media/stop` | Stop playback |
| `POST` | `/api/media/seek` | Seek to position (`position=` seconds or `percent=`) |
| `POST` | `/api/media/replay` | Start the last played item again (any source) |
| `GET` | `/api/media/current-thumbnail` | Picture of what plays now |
| `GET` | `/api/media/audio-tracks-current` | Audio tracks of what plays now |
| `POST` | `/api/media/audio-track` | Switch audio track (`index=`) |
| `GET` | `/api/radio/stations` | Saved radio stations, the same on all walls (also `POST`, `PUT /{id}`, `DELETE /{id}`, `/{id}/play`, `/{id}/move`) |
| `GET` | `/api/radio/search` | Radio Browser search (`name`, `tag`, `country`, `order`) |
| `GET` | `/api/radio/now` | Station, song title, earlier songs, sleep timer |
| `GET`/`POST` | `/api/alarms` | Radio alarms (`DELETE /{id}`, `/{id}/test`, `/stop`, `/stop?player=true` ends the radio too, `/enabled?on=false` switches all off and `on=true` those back on) |
| `POST` / `DELETE` | `/api/announce` | A sound file over what plays: `{url, volume}`. Music, film or radio gets quiet, goes on and is loud again afterwards. Needs an audio panel; `DELETE` ends it |
| `POST` | `/api/spectrum?on=true` | Wall spectrum on or off |
| `POST` | `/api/identify` | The wall shows its name for some seconds |
| `GET` | `/api/songs` | Songs heard on the radio and remembered (`POST /save`) |
| `GET`/`POST` | `/api/sleep` | Sleep timer (`minutes=`; 0 = off) |
| `POST` | `/api/media/scale-filter` | Set the video scaling algorithm |
| `GET` | `/api/media/scale-filters` | List available FFmpeg scale filters |
| `POST` | `/api/youtube/play` | Play a YouTube URL or generic stream (`{url, loop, audioOnly, title}`; `audioOnly` plays without a picture) |
| `GET` | `/api/favorites` | List all favorites |
| `POST` | `/api/favorites/add-current` | Save currently playing media as favorite |
| `POST` | `/api/favorites/{id}/play` | Play a saved favorite |
| `POST` | `/api/favorites/auto-play/start` | Start auto-play through favorites |
| `POST` | `/api/favorites/auto-play/stop` | Stop auto-play |
| `GET` | `/api/history` | Get recently played history |
| `POST` | `/api/alert/trigger` | **Webhook**: Trigger camera motion alert |
| `POST` | `/api/alert/dismiss` | Dismiss active camera alert |
| `GET` | `/api/alert/status` | Get alert status and configuration |
| `POST` | `/api/alert/configure` | Configure camera stream URL and timeout |
| `POST` | `/api/ai/generate` | Generate an image from a text prompt |
| `POST` | `/api/ai/edit` | Image-to-image: stylize an uploaded photo |
| `POST` | `/api/ai/apply` | Apply a generated image to the display (overlay) |
| `POST` | `/api/ai/dismiss` | Dismiss the image overlay from the display |
| `GET` | `/api/ai/gallery` | List saved gallery images |
| `GET` | `/api/ai/gallery/{filename}` | Get a gallery image as base64 |
| `DELETE` | `/api/ai/gallery/{filename}` | Delete a gallery image |
| `GET` | `/api/ai/status` | AI provider status and configuration |
| `POST` | `/api/ai/configure` | Configure AI provider (Azure/OpenAI) for all walls |
| `POST` | `/api/ai/schedule` | Configure scheduled auto-generation |
| `GET` | `/api/ai/history` | Get generation history |
| `GET` | `/api/voice/status` | Voice assistant status, config, and last command info |
| `POST` | `/api/voice/configure` | Configure voice settings (speech key, TTS, language, etc.) |
| `POST` | `/api/voice/start` | Start voice listening |
| `POST` | `/api/voice/stop` | Stop voice listening |
| `POST` | `/api/voice/trigger` | Manual push-to-talk trigger |
| `POST` | `/api/music/search` | Search YouTube Music (songs or music videos) |
| `POST` | `/api/music/play` | Play a music search result or search-and-play by query |
| `GET`/`POST` | `/api/music/queue` | Songs that wait. Add one with `{url, title, artist, where, sound}` (YouTube or a file; `where`: `now`, `next`, `last`) or `{query, where}`; `DELETE /{index}`, `/clear`, `/skip`, `/video?on=` |
| `GET` | `/api/audio/status` | Audio output and Bluetooth status |
| `GET` | `/api/logs` | Recent console log entries (`count=`; `/poll?since=` for the new ones) |
| `GET` | `/api/preview/stream` | MJPEG live stream of the LED matrix output |
| `GET` | `/api/preview/frame` | Single JPEG snapshot of the current frame |
| `GET` | `/api/preview/status` | Preview stream status (client count, active state) |
| `GET` | `/api/settings/certificate` | Current HTTPS certificate information |
| `POST` | `/api/settings/certificate/upload` | Upload a custom PFX/P12 certificate |
| `POST` | `/api/settings/certificate/regenerate` | Regenerate self-signed certificate |
| `GET` | `/api/settings/outputs` | Snapshot of active/saved output mode and per-backend options |
| `PUT` | `/api/settings/output` | Switch output mode (`gpio` / `network` / `hdmi` / `spi` / `simulation`) |
| `GET` | `/api/settings/network/stats` | Live per panel stream: pacing now / learned ceiling, sent Mbit/s, fps sent / unchanged / composed, time per frame for pack / send / ack wait / idle, ack round trip avg / max, ack timeouts, key requests, frames skipped while the panel was busy (shown under Settings → Network → Live per panel) |
| `GET` | `/api/diag/cpu-profile?seconds=10` | CPU profile of the wall process (EventPipe sample profiler, 2..30 s): busy share per thread, entry point and method; button "CPU profile" under Settings → Network |
| `POST` | `/api/settings/network/identify` | Show number, name and address on the panel `{host}`, or on every panel of the wall without one |
| `GET`/`POST` | `/api/settings/seam` | Per-depth seam curve + gain/lift (`bits`: 8 or 14; network path) |
| `POST` | `/api/settings/seam/mode` | Lock panel to 8/14 while calibrating (`{ "bits": 8\|14\|0 }`) |
| `POST` | `/api/settings/seam/preview` | Host-side wall grey (`{ "level": 0..255 }` or `-1` to stop) |
| `POST` | `/api/plugins/reload` | Unload+reload extension and filter DLLs; restore running canvases |
| `GET` | `/api/homeassistant/status` | HA connection, entity count, MQTT device snapshot |
| `PUT` | `/api/homeassistant/access` | Address and token for all walls (`enabled`, `baseUrl`, `token`; what is missing stays) |
| `GET` | `/api/homeassistant/entities` | Known HA entities (`?q=` / `?domain=`) |
| `POST` | `/api/homeassistant/toast` | Queue a wall toast (does not go through HA): `{message, title, severity, seconds}` |
| `POST` | `/api/homeassistant/notify` | Same overlay as MQTT `notify.verpixeld_wall` (REST / `notify.rest`) |
| `GET` | `/api/panel/home` | Rooms for the panels (`/area?id=`, `/detectors`, `/door`, `/door.jpg`, `/door/ring.jpg?t=`) |
| `GET` | `/api/panel/home/alert` | Doorbell or smoke alarm now (`POST /test?kind=ring\|smoke`, `POST /dismiss`) |
| `GET` | `/health` | Health of all walls, the worst one counts (503 when unhealthy); `/wall/{id}/health` for one |
| `GET` | `/api/system/logs` | Log of the orchestrator with the lines of all walls |

### Camera Alert Webhook

The camera alert system is designed for easy integration with IP cameras. Configure your camera's motion detection to call:

```bash
curl -X POST http://<verpixeld-host>:5000/api/alert/trigger
```

No body, no authentication, no parameters needed. The endpoint returns `200 OK` immediately. Compatible with Reolink, Hikvision, Dahua, and any camera that supports HTTP webhook actions.

---

## 🎙️ Voice Assistant & AI Setup

The voice assistant and AI art features require Azure cloud services. This section covers everything needed to get them running.

### Azure Resources Required

You need **two** Azure resources (both have generous free tiers):

| Resource | Used For | Free Tier |
|---|---|---|
| **Azure OpenAI** | Image generation + intent classification (chat) | Pay-as-you-go (see costs below) |
| **Azure Speech Services** | Speech-to-text, text-to-speech, wake word | 5 hours STT + 500K TTS chars/month free |

### Step 1: Create Azure OpenAI Resource

1. Go to [Azure Portal](https://portal.azure.com/) > **Create a resource** > search **"Azure OpenAI"**
2. Select your subscription and resource group
3. Choose a region (e.g. `swedencentral`, `eastus`) — check [model availability](https://learn.microsoft.com/en-us/azure/ai-services/openai/concepts/models)
4. Select pricing tier **Standard S0**
5. Click **Create**

Once created, note:
- **Endpoint**: Found in **Keys and Endpoint** (e.g. `https://myresource.openai.azure.com/`)
- **API Key**: Found in **Keys and Endpoint** (Key 1 or Key 2)

### Step 2: Deploy Models in Azure OpenAI

You need **two** model deployments:

#### Image Model (for AI art generation)

1. Go to [Azure AI Foundry](https://ai.azure.com/) or Azure Portal > your OpenAI resource > **Model Deployments**
2. Click **Create new deployment**
3. Select model: **gpt-image-1** (recommended) or **dall-e-3**
4. Name the deployment (e.g. `gpt-image-1`)
5. Click **Create**

#### Chat Model (for voice assistant intent routing & Q&A)

1. Click **Create new deployment** again
2. Select model — recommended options (best to cheapest):
   - **gpt-5** — Best quality, 75% cheaper input tokens than GPT-4o, 400K context
   - **gpt-5-mini** — Great quality, very cheap ($0.25/M input tokens)
   - **gpt-4o** — Proven reliable, widely available
   - **gpt-4o-mini** — Budget option, adequate for intent classification
3. Name the deployment (e.g. `gpt-5-mini` or `gpt-4o`)
4. Click **Create**

> **Cost note:** Each voice command makes one chat call (~100-300 tokens) for intent classification. With `gpt-5-mini` that's about $0.0001 per command. Even heavy use (100 commands/day) costs less than $1/month.

### Step 3: Create Azure Speech Services Resource

1. Go to [Azure Portal](https://portal.azure.com/) > **Create a resource** > search **"Speech"**
2. Select **Speech Services**
3. Choose your subscription, resource group, and region
4. Select pricing tier **Free F0** (5 hours STT + 500K TTS characters/month) or **Standard S0**
5. Click **Create**

Once created, note:
- **Key**: Found in **Keys and Endpoint** (Key 1)
- **Region**: e.g. `westeurope`, `eastus`

### Step 4: (Optional) Create a Custom Wake Word

A custom wake word (e.g. "Hey Pixel") allows hands-free activation:

1. Go to [Speech Studio](https://speech.microsoft.com/) > **Custom Keyword**
2. Click **Create new model**
3. Enter your wake word phrase (e.g. "Hey Pixel")
4. Click **Create** and wait for training (~10 minutes)
5. Download the `.table` model file
6. Upload it via the verpixeld Voice Settings in the web UI

### Step 5: USB Microphone Setup (Raspberry Pi)

The voice assistant requires a USB microphone on the Raspberry Pi:

```bash
# Verify USB mic is detected
arecord -l

# Check PulseAudio sees it
pactl list sources short
```

The microphone source name (e.g. `alsa_input.usb-Lenovo_Lenovo_510_Camera-...`) will appear in the voice settings dropdown.

### Step 6: Configure in verpixeld Web UI

1. **AI Art tab > Settings subtab:**
   - Provider: Azure
   - Azure Endpoint: `https://yourresource.openai.azure.com/`
   - Azure API Key: your key
   - Image Deployment: `gpt-image-1` (from Step 2)
   - Chat Deployment: `gpt-5-mini` (from Step 2)
   - Speech key: leave empty on Azure AI Foundry (same key as Azure OpenAI). Only fill this for a standalone Speech resource.
   - Region: Foundry / Speech region (e.g. `westeurope`)
   - Speech Language: `de-DE` (German) or `en-US` (English)
   - Microphone: Select your USB mic from the dropdown
   - Voice Responses: Enabled
   - TTS Voice: Choose a voice (e.g. `Conrad (DE, Male)`)
   - Audio Ducking: Enabled (lowers music volume during speech)
   - Duck Volume: 15% (how quiet music gets during speech)
   - Upload wake word `.table` file (optional, from Step 4)
   - Click **Save All Settings**

2. **AI Art tab > Voice subtab:**
   - Click **Start Listening**

### Voice Assistant Architecture

```text
┌──────────────┐      ┌─────────────────────────────────┐
│  USB Mic     │────▶│  Unified Keyword + STT Pipeline │
│  (parec)     │      │  (single audio stream)          │
│  persistent  │      │  1. On-device keyword detection │
└──────────────┘      │  2. Cloud STT (same stream)     │
                      └───────────────┬─────────────────┘
                                      │ transcription
                                      ▼
                            ┌─────────────────────┐
                            │  Fast-Path Matcher  │──▶ instant execution
                            │  (local, no LLM)    │    (stop, pause, etc.)
                            └─────────┬───────────┘
                                      │ no match
                                      ▼
                            ┌──────────────────┐
                            │  Azure OpenAI    │
                            │  Chat (GPT-5)    │
                            └────────┬─────────┘
                                     │ JSON intent + response
                                     ▼
                           ┌───────────────────┐
                           │ VoiceCommandRouter│
                           │  Intent Dispatch  │
                           └─────────┬─────────┘
              ┌────────┬──────┬──────┼──────┬────────┬────────┬────────┐
              ▼        ▼      ▼      ▼      ▼        ▼        ▼        ▼
          ┌───────┐┌──────┐┌─────┐┌─────┐┌──────┐┌───────┐┌──────┐┌───────┐
          │ Image ││Media ││Q&A  ││Brig-││Music ││Music  ││Camera││Exten- │
          │ Gen   ││Ctrl  ││     ││htns ││Search││Radio  ││Show/ ││ sion  │
          └───────┘└──────┘└─────┘└─────┘└──────┘└───────┘│ Hide │└───────┘
                                                          └──────┘
                                     │
                                     ▼
                            ┌──────────────────┐
                            │   Azure TTS      │────▶ Speakers
                            │  (paplay output) │
                            │  + Audio Ducking │
                            └──────────────────┘
```

---

## 🔊 Audio & Bluetooth Setup (Raspberry Pi)

verpixeld supports audio playback via ALSA or PulseAudio, with optional Bluetooth speaker support. **Docker on a NAS has no sound card** — the sound goes to network audio panels or to the Pi receiver of a wall.

> **Quick Start (Pi)**: A USB sound card works through ALSA without extra setup. The headphone socket cannot be used together with a HUB75 wall on the GPIO pins. A Pi with the [receiver](https://github.com/Jan1503/verpixeld-receiver) plays the sound of its wall by itself.

For Bluetooth speaker support, you need to:

1. Install PulseAudio with Bluetooth modules
2. Configure PulseAudio in system-wide mode
3. Set up D-Bus permissions for the `pulse` user
4. Pair your Bluetooth speaker
5. Compile FFmpeg with PulseAudio support

Detailed setup guides are in the `docs/` folder:

| Guide | Description |
|-------|-------------|
| **[Audio & Bluetooth Setup](docs/BLUETOOTH_AUDIO_SETUP.md)** | Complete step-by-step guide for PulseAudio, Bluetooth pairing, system configuration, and troubleshooting |
| **[FFmpeg Compilation](docs/FFMPEG_SMB.md)** | Compiling FFmpeg with PulseAudio output and SMB network share support |
| **[Raspberry Pi Setup](docs/RASPBERRY_PI_SETUP.md)** | Pi as host or as receiver, runtime, service, updates, HTTPS certificate, reboot button |

### Quick Bluetooth Test

Once set up, verify your Bluetooth audio from the command line:

```bash
# Check Bluetooth is enabled
bluetoothctl show | grep "Powered:"

# Check PulseAudio sees Bluetooth sink
pactl list short sinks | grep bluez

# Test audio output
paplay /usr/share/sounds/alsa/Front_Left.wav
```

---

## 📚 Libraries & Dependencies

verpixeld is built on the shoulders of giants. The following libraries make this project possible:

### Core Framework

| Library | Purpose | License |
|---------|---------|---------|
| [.NET 10.0](https://dotnet.microsoft.com/) | Runtime and base framework | MIT |
| [ASP.NET Core](https://github.com/dotnet/aspnetcore) | Web server and API framework | MIT |

### Graphics & Rendering

| Library | Purpose | License |
|---------|---------|---------|
| [SkiaSharp](https://github.com/mono/SkiaSharp) | 2D graphics rendering, canvas operations | MIT |
| [rpi-rgb-led-matrix](https://github.com/hzeller/rpi-rgb-led-matrix) | HUB75 LED matrix hardware driver (`gpio` mode) | **GPL-2.0-or-later** |
| [PixPlane](https://github.com/Jan1503/pixplane) | Network panel stream, discovery, seam types | MIT |

### Fonts

| Resource | Purpose | License |
|----------|---------|---------|
| BDF Fonts | Bitmap fonts for LED display text rendering | Various (Public Domain / MIT) |

### Media & Streaming

| Tool / Library | Purpose | License |
|----------------|---------|---------|
| [FFmpeg](https://ffmpeg.org/) | Video/audio decoding, scaling, streaming, and audio output | LGPL/GPL |
| [yt-dlp](https://github.com/yt-dlp/yt-dlp) | YouTube URL extraction and format selection | Unlicense |
| [YouTubeMusicAPI](https://github.com/IcySnex/YouTubeMusicAPI) (NuGet) | YouTube Music search (songs, videos, albums) — no API key required | GPL-3.0 |

### AI & Voice

| Library | Purpose | License |
|---------|---------|---------|
| [Microsoft.CognitiveServices.Speech](https://www.nuget.org/packages/Microsoft.CognitiveServices.Speech) (NuGet) | Azure Speech SDK — wake word detection, speech-to-text, text-to-speech | MIT |

### Web UI

| Library | Purpose | License |
|---------|---------|---------|
| [Google Fonts (Orbitron, Rajdhani, JetBrains Mono)](https://fonts.google.com/) | UI typography | OFL |

---

## 🙏 Acknowledgments

Special thanks to:

- **[Henner Zeller](https://github.com/hzeller)** for the incredible [rpi-rgb-led-matrix](https://github.com/hzeller/rpi-rgb-led-matrix) library that makes LED matrix control possible on the Raspberry Pi
- **[The Mono Project](https://github.com/mono)** for [SkiaSharp](https://github.com/mono/SkiaSharp), providing powerful cross-platform 2D graphics
- **[The .NET Team](https://github.com/dotnet)** for the excellent .NET 10 runtime and ASP.NET Core framework
- **[IcySnex](https://github.com/IcySnex)** for [YouTubeMusicAPI](https://github.com/IcySnex/YouTubeMusicAPI), enabling YouTube Music search without an API key
- **The open-source community** for countless tools, libraries, and inspiration
- **All contributors** who help improve this project

---

## 🤖 AI Assistance Disclosure

Portions of this application's code were generated with the assistance of AI tools. The AI was used as a coding assistant to help with:

- Code generation and refactoring
- Documentation writing
- UI/UX improvements
- Bug fixing and optimization

All AI-generated code has been reviewed and integrated by the project maintainer. The use of AI tools is intended to accelerate development while maintaining code quality and functionality.

---

## ⚠️ Copyright / third-party brands

This is a personal LED-display project. It is **not affiliated with** id Software, ZeniMax, Microsoft, Nintendo, Namco, The Tetris Company, Disney, Google, YouTube, Home Assistant, VLC, or any other trademark holder named below.

**Fan-style extensions** (Pac-Man, Tetris Clock, Space Invaders, Dino Runner, Flappy Bird, Snake, Pong, Matrix rain) draw original SkiaSharp shapes. They do not ship ripped sprite sheets. They are still *inspired by* commercial games — keep that in mind if you redistribute.

**Quake 3 Screensaver** currently embeds:

- vector traces of the **official Quake III Arena logo** (`Logo/q3logo.svg`, `q3symbol.svg`, `q3text.svg`)
- a BDF named **Q3Arena-Tech** (`Fonts/q3arena.bdf`)

Those are **game assets / trademarks**, not covered by the id Tech 3 GPL (engine source only). They must **not** go into a public GitHub tree. The C# screensaver code can stay; replace or omit the logo/font before publishing CanvasManagement.

**Do not commit** runtime secrets: `server.pfx`, `Config/` (`shared.json` with API keys and the Home Assistant token, SMB `.share_key`), `appsettings.json` with real passwords/IPs. Use a sanitized template.

If you believe something here infringes your rights, contact the maintainer and it will be reviewed and removed if necessary.

---

## 📄 License

**GNU General Public License v3.0 or later**

Copyright (c) 2022-2026 Jan R. Wrage

This program is free software: you can redistribute it and/or modify it under
the terms of the GNU General Public License as published by the Free Software
Foundation, either version 3 of the License, or (at your option) any later
version.

This program is distributed in the hope that it will be useful, but WITHOUT
ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS
FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.

You should have received a copy of the GNU General Public License along with
this program. If not, see <https://www.gnu.org/licenses/>.

### Why GPL-3.0?

This application uses several libraries licensed under the GNU GPL:

- **[rpi-rgb-led-matrix](https://github.com/hzeller/rpi-rgb-led-matrix)** — GPL-2.0-or-later (`gpio` output)
- **[YouTubeMusicAPI](https://github.com/IcySnex/YouTubeMusicAPI)** — GPL-3.0

PixPlane is MIT and does not change the combined-work license. Because YouTubeMusicAPI requires GPL-3.0 and rpi-rgb-led-matrix permits "GPL-2.0 *or later*",
the combined work must be distributed under **GPL-3.0-or-later** to satisfy both licenses.

**What this means for you:**

- You can freely use, study, and modify this software
- You can distribute copies of this software
- You can distribute modified versions
- If you distribute this software (modified or not), you must:
  - Make the source code available
  - License your modifications under GPL-3.0 or later
  - Include this license notice

For the full license text, see the [LICENSE](LICENSE) file or visit
<https://www.gnu.org/licenses/gpl-3.0.html>

---

<div align="center">

**Made with ❤️ and lots of ☕**

*© 2022-2026 Jan R. Wrage*

</div>
