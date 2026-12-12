# Raspberry Pi setup

Checked on a Raspberry Pi 4 with Raspberry Pi OS (Debian 13 "trixie", 64 bit) and a 384×192 HUB75 wall in December 2026.

## Which program does the Pi need?

| | [verpixeld receiver](https://github.com/Jan1503/verpixeld-receiver) | verpixeld on the Pi |
|---|---|---|
| **Use it when** | verpixeld runs somewhere else (NAS, PC, another Pi) and this Pi only drives the panels | The Pi is on its own and has no other host |
| **Runs on the Pi** | One small C++ program, about 12 MB of memory | .NET, FFmpeg, yt-dlp, the whole web UI |
| **Layouts, media, updates** | On the host | On the Pi |
| **Sound** | USB sound card | USB sound card, PulseAudio, Bluetooth |
| **USB camera** | Passed on to the host | Used directly |
| **Guide** | [README of the receiver](https://github.com/Jan1503/verpixeld-receiver#install) | This page |

Several walls are easiest with one host and a receiver on each Pi, see [One host, several walls](../README.md#-one-host-several-walls).

Both can be installed on the same Pi, but only one can run at a time: they use the same pins and ports. [Changing over](#changing-over-to-the-receiver) is at the end of this page.

---

## 1. Prepare the system

```bash
sudo apt update && sudo apt full-upgrade -y
sudo apt install -y git g++ make curl unzip v4l-utils alsa-utils smbclient
```

For a HUB75 wall on the GPIO pins:

- **Switch the onboard sound off.** The LED library needs its hardware, so the headphone socket cannot be used. Take a USB sound card.
  ```bash
  echo "blacklist snd_bcm2835" | sudo tee /etc/modprobe.d/blacklist-rgb-matrix.conf
  ```
- **Keep one CPU core for the LED refresh.** Add `isolcpus=3` to the end of the single line in `/boot/firmware/cmdline.txt`.

Reboot afterwards.

## 2. .NET runtime

verpixeld needs the ASP.NET Core 10 runtime, not the SDK:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh
sudo bash dotnet-install.sh --channel 10.0 --runtime aspnetcore --install-dir /opt/dotnet
/opt/dotnet/dotnet --list-runtimes     # expect Microsoft.AspNetCore.App 10.x
```

## 3. FFmpeg and yt-dlp

The FFmpeg of Raspberry Pi OS cannot open network shares (`smb://`). Build it once: [FFmpeg with SMB and PulseAudio](FFMPEG_SMB.md). Without network shares, `sudo apt install ffmpeg` is enough.

For YouTube, take the current yt-dlp binary; the packaged version is too old:

```bash
sudo curl -L https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_linux_aarch64 -o /usr/local/bin/yt-dlp
sudo chmod a+rx /usr/local/bin/yt-dlp
```

yt-dlp also wants a JavaScript runtime for YouTube, [Deno](https://github.com/denoland/deno/releases) by default. The Docker image has it. Without it verpixeld falls back to another YouTube client, which works for fewer videos. `sudo yt-dlp -U` updates yt-dlp, which helps when YouTube suddenly stops working.

## 4. LED library (GPIO wall only)

```bash
git clone https://github.com/hzeller/rpi-rgb-led-matrix
make -C rpi-rgb-led-matrix/lib
mkdir -p ~/verpixeld
cp rpi-rgb-led-matrix/lib/librgbmatrix.so.1 ~/verpixeld/
```

Its README explains the wiring and the options for your panels. They belong into the `Matrix` section of `appsettings.json`.

## 5. Copy verpixeld to the Pi

Build the `deploy/` folder on your PC as described in the [README](../README.md#installation), then copy it from a shell that has rsync (Linux, macOS, WSL):

```bash
rsync -av --exclude /appsettings.json deploy/ pi@<pi>:/home/pi/verpixeld/
```

The first time, also copy an `appsettings.json` made from `appsettings.example.json`, with `"OutputMode": "gpio"` and the size of your wall.

> **Do not add `--delete`** unless you also exclude everything the Pi keeps in that folder: `/Config`, `/Data`, `/Media`, `/Images`, `/appsettings.json`, `/server.pfx` and `/librgbmatrix.so.1`. Otherwise layouts, favorites, settings and media are gone.

## 6. Service

Create `/etc/systemd/system/rgbdisplay.service`:

```ini
[Unit]
Description=RGB-Display (verpixeld)
Wants=network-online.target
After=network-online.target

[Service]
ExecStart=/opt/dotnet/dotnet verpixeld.dll
WorkingDirectory=/home/pi/verpixeld/
Environment=DOTNET_ROOT=/opt/dotnet
Environment=HOME=/root
Environment=PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
Restart=on-failure
RestartSec=5

[Install]
WantedBy=multi-user.target
```

It runs as root, because the LED library needs access to the hardware. `PATH` starts with `/usr/local`, so your own FFmpeg is used before a packaged one.

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now rgbdisplay
sudo journalctl -u rgbdisplay -f
```

The web UI is at `http://<pi>:5000` and `https://<pi>:5001`. It has no login: keep the Pi in your home network.

---

## What is where

Everything is in `/home/pi/verpixeld/`:

| Path | Purpose |
|------|---------|
| `appsettings.json` | Web server. Output, matrix and Home Assistant are taken from here at the very first start only, then they are in the settings of the wall |
| `Config/` | `orchestrator.json`: the list of walls; `shared.json`: Home Assistant and AI access, network shares and radio stations of all walls; `panels.json`: the audio panels; `panel_home.json`: favorites and door on them; `.share_key`: the key of the share passwords. Other files here are from before 2026-12-12 and no longer used |
| `Data/Walls/<id>/` | Everything of one wall: `Config/` with its settings, `Data/` with layouts, schedules, favorites, history, gallery |
| `Media/` | Local videos, music and sounds |
| `Extensions/`, `Filters/`, `Fonts/` | Plugins and bitmap fonts |
| `server.pfx` | HTTPS certificate |

**Backup:** `appsettings.json`, `Config/`, `Data/` and, if you use them, `Media/` and `Images/`. The backup contains passwords and tokens.

## Updating

```bash
ssh pi@<pi> "sudo systemctl stop rgbdisplay"
rsync -av --exclude /appsettings.json deploy/ pi@<pi>:/home/pi/verpixeld/
ssh pi@<pi> "sudo systemctl start rgbdisplay"
```

[UPDATE.md](https://github.com/Jan1503/canvasmanagement/blob/main/UPDATE.md) has the longer list, including system, runtime and icon updates.

## Reboot button

The power button on the overview page (`/walls`) runs `systemctl reboot`. If the log says `Interactive authentication required`, allow it in `/etc/polkit-1/rules.d/10-allow-reboot.rules`:

```javascript
polkit.addRule(function(action, subject) {
    if (action.id == "org.freedesktop.login1.reboot" ||
        action.id == "org.freedesktop.login1.reboot-multiple-sessions") {
        return polkit.Result.YES;
    }
});
```

This lets every user of the Pi reboot it, which is fine for a device that only drives a wall.

## HTTPS certificate

Browsers allow the camera of a phone only over HTTPS. verpixeld creates a self-signed certificate (`server.pfx`) when it starts for the first time, so the browser shows a warning once. Upload your own or create a new one on the overview page. By hand:

```bash
rm /home/pi/verpixeld/server.pfx
sudo systemctl restart rgbdisplay
```

## Changing over to the receiver

When a NAS or another host takes over the wall:

1. Install the [receiver](https://github.com/Jan1503/verpixeld-receiver#install) on the Pi and enter the panel settings from the `Matrix` section on its page.
2. `sudo systemctl disable --now rgbdisplay` and `sudo systemctl enable --now verpixeld-receiver`
3. On the host: open the overview (`/walls`), add a wall with the address of the Pi.

Layouts do not move by themselves. Keep `~/verpixeld`; the way back is the same two commands the other way round. Do not let the Pi and the host drive the same panels at the same time.

## Troubleshooting

| Problem | What to check |
|---|---|
| The service does not start | `sudo journalctl -u rgbdisplay -n 100`; often the runtime (`/opt/dotnet/dotnet --list-runtimes`) or a typo in `appsettings.json` |
| Web UI works, the wall stays dark | The log says whether GPIO failed; verpixeld then goes on as a simulation. Is `librgbmatrix.so.1` next to `verpixeld.dll`? Is the receiver running as well? `systemctl is-active verpixeld-receiver` |
| `snd_bcm2835` error | Step 1, then reboot |
| Page not reachable | `sudo ss -tlnp \| grep -E ":(5000\|5001)"` |
| Network shares: "Protocol not found" | `ffmpeg -protocols \| grep smb` must print `smb`; see [FFmpeg](FFMPEG_SMB.md) |
| Flicker | `isolcpus=3`, `GpioSlowdown`, a good power supply; the LED library's README has more |
