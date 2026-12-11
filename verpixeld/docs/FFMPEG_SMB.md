# FFmpeg with SMB and PulseAudio on a Raspberry Pi

verpixeld plays network shares directly through FFmpeg (`smb://`), with seeking. The FFmpeg package of Raspberry Pi OS has no SMB support, so it has to be built once. PulseAudio output is needed for [Bluetooth sound](BLUETOOTH_AUDIO_SETUP.md).

Not needed for:

- the **Docker image**, which has FFmpeg 9.1 with both
- a Pi that only runs the [receiver](https://github.com/Jan1503/verpixeld-receiver); the host does the decoding

Checked on a Pi 4 with Debian 13 "trixie" and FFmpeg 9.1. Version 8.1 or newer is recommended: YouTube's servers refuse long open requests, and only these versions can ask for pieces (`-request_size`).

## Build

```bash
sudo apt update
sudo apt install -y build-essential pkg-config nasm curl \
    libsmbclient-dev libpulse-dev libasound2-dev libssl-dev \
    libx264-dev libx265-dev libvpx-dev libmp3lame-dev libopus-dev \
    libvorbis-dev libtheora-dev libass-dev libfreetype-dev

mkdir -p ~/ffmpeg-9.1 && cd ~/ffmpeg-9.1
curl -fsSL https://github.com/FFmpeg/FFmpeg/archive/refs/tags/n9.1.tar.gz | tar xz --strip-components=1

./configure --prefix=/usr/local \
    --enable-gpl --enable-version3 \
    --enable-libsmbclient --enable-openssl --enable-libpulse \
    --enable-libx264 --enable-libx265 --enable-libvpx \
    --enable-libmp3lame --enable-libopus --enable-libvorbis --enable-libtheora \
    --enable-libass --enable-libfreetype \
    --disable-doc --disable-ffplay --disable-debug

make -j2
sudo make install
sudo ldconfig
```

Expect one to two hours. `make -j4` is faster, but disturbs a wall that is running on the same Pi.

`--enable-libsmbclient` needs both `--enable-gpl` and `--enable-version3`. The hardware decoders of the Pi (`v4l2m2m`) are found automatically.

## Check

```bash
which ffmpeg                                    # /usr/local/bin/ffmpeg
ffmpeg -hide_banner -protocols | grep -w smb
ffmpeg -hide_banner -devices | grep -E "pulse|alsa"
ffmpeg -hide_banner -decoders | grep h264_v4l2m2m
ffmpeg -hide_banner -h protocol=http | grep request_size
```

Every line must print something. Restart verpixeld afterwards: `sudo systemctl restart rgbdisplay`.

Play something from a share:

```bash
read -rp "User: " U; read -rsp "Password: " P; echo
ffmpeg -hide_banner -i "smb://$U:$P@server/share/video.mkv" -t 5 -f null -
```

Special characters in the password must be percent-encoded here. verpixeld does that itself.

## Update or go back

Keep the old programs before installing a new version:

```bash
mkdir -p ~/ffmpeg-old && cp /usr/local/bin/ffmpeg /usr/local/bin/ffprobe ~/ffmpeg-old/
```

To go back, copy them to `/usr/local/bin/` again. To return to the packaged version, run `sudo make uninstall` in the build folder and `sudo apt install ffmpeg`.

## Troubleshooting

| Problem | What to check |
|---|---|
| `Protocol not found` | Another FFmpeg is used: `which -a ffmpeg`. The service needs `/usr/local/bin` first in its `PATH`, see [Pi setup](RASPBERRY_PI_SETUP.md#6-service) |
| `libsmbclient not found` during `configure` | `pkg-config --modversion smbclient`; install `libsmbclient-dev` |
| `error while loading shared libraries` after a system upgrade | `ldd /usr/local/bin/ffmpeg \| grep "not found"`; a library got a new version, build again |
| Permission denied | Test user and password with `smbclient -L //server -U user` |
| Video stutters | Use a network cable, and check the CPU load: without a hardware decoder for its format, a 4K film is too much for a Pi 4 |
