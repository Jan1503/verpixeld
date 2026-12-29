# verpixeld — agent notes

.NET 10 LED-wall host. Sibling checkouts (same parent folder):

```
verpixeld/           this host (web UI, media, outputs, docker/)
CanvasManagement/    engine, extensions, filters, deploy.ps1
pixplane/            BGRA → bit-plane UDP (256×128 datagrams), RGB UDP for verpixeld-receiver
pixtone/             48 kHz stereo and panel data → UDP for the audio panels
verpixeld-panel/     RP2350 + W6300 firmware
verpixeld-receiver/  C++ receiver for a Pi with a HUB75 wall (picture, sound as a PixTone board, USB camera as MJPEG)
regie-panel/         ESP32-P4 touch panel (C), uses this host's API
verpixeld-audio/     audio panels; linux/ is the reTerminal page, uses this host's API
verpixeld-homeassistant/  integration, uses this host's API
```

Before an address or a field of an answer goes away or changes, search all of these for it (`git grep`): a panel builds some paths from parts, so search for `/api/` and read, not only for the whole address. They change together with the host.

Projects in this repo:

- `verpixeld.Orchestrator` — the program people start (assembly `verpixeld`): web page, HTTPS and certificate, list of walls, their processes, forwarding. It drives no wall and must not reference `verpixeld.Wall` or CanvasManagement.
- `verpixeld.Wall` — one wall: canvases, output, media, Home Assistant, its API (`WebApi/EndpointMap.cs`). One process per wall.
- `verpixeld.Contracts` — messages between the two (`WallStart`, `WallShared`, `WallStatus`); no references.
- `verpixeld.Common` — logging, `ApiResponse`, certificate, `InstallPaths`, `SettingsFile`, Home Assistant client; must not reference CanvasManagement.

`ProjectBoundaryTests` checks the references. `verpixeld.Tests/Baseline` lists every route and Home Assistant id; a wanted change there is recorded with `VERPIXELD_UPDATE_BASELINE=1`. `OrchestratorTests` starts the real thing with real wall processes. `HomeAssistantService` keeps the states; `HaBridgeFeed` hands them to the extensions (`HomeAssistantBridge`).

Do not flash firmware unless the user asks. Do not commit `docker/verpixeld-nas.tar`.

## Hosts

| Host | Output | Persist | Audio |
|------|--------|---------|-------|
| Raspberry Pi | GPIO HUB75, network, HDMI `/dev/fb0`, SPI | next to `verpixeld.dll` | Pulse/ALSA/Bluetooth |
| NAS Docker (`verpixeld:nas`) | **network only** | walls, plugins and fonts on `/app/Data`, list of walls on `/app/Config` | none — never open ALSA `default` |
| Windows | simulation + preview | next to the DLL | none required |

Do not run the Pi host and the NAS container at the same time (both send UDP 7777).

Docker: after any change to the host (C#, wwwroot, docker) or plugins that ship in the image:

```powershell
D:\Development\RGB-Display\verpixeld\docker\build.ps1 -Tar
```

Import `docker/verpixeld-nas.tar` in Portainer (Images → Import), then recreate the container. Skip the rebuild only if the user says so. `-SkipVlc` leaves LibVLC out.

## Display / network wall

- One wall process, one `CanvasManager`, one `OutputRuntime`, one wall. All walls are equal: nothing may ask whether a wall is "the main one" or the only one. What differs between them is in `WallStart` (id, name, port, folder, Home Assistant names, local outputs, secret), which the orchestrator writes as one JSON line to the process's standard input. Closing that input ends the wall, so none survives the orchestrator.
- `WallProcesses` starts, asks (`/internal/status`) and informs (`/internal/shared`, always the whole state) the walls; `/internal/…` needs the secret and is never reachable from outside. `WallForwarder` passes `/wall/{id}/…` on, and everything nobody answers to the default wall. Who is the default is the orchestrator's business only.
- In wall code take paths from `AppPaths`, never from `AppContext.BaseDirectory`, or walls share a file; Home Assistant ids and topics go through `WallScope.HaId` / `Topic`; in the page use `API_BASE` for every address and `wallKey()` for browser storage that names layouts or canvases.
- A wall reads only its own `Data/Walls/<id>/Config/appsettings.json`. Image defaults and environment variables go into it once: `WallMigration` at the first start, `WallStore.Add` for a new wall. The orchestrator reads `WebServer` only.
- Home Assistant access, AI access, network shares and saved radio stations belong to all walls. `SharedStore` (`Config/shared.json`) is the only place that saves them, `SharedEndpoints` the only one that changes them (under `/api` and `/wall/{wall}/api`), and after a change `WallProcesses.ShareAsync` has told every wall before the answer goes out. A wall reads `WallScope.Shared` when it needs them, listens to `WallScope.SharedChanged` if it keeps something made from them, and never writes them to a file. `SharedSettings` is immutable: an unchanged object means nothing to tell.
- Audio panels belong to the orchestrator: `PanelStore` (`Config/panels.json`) knows them, `PanelLender` lends control (what a panel shows, its keys) and sound to the walls, each on its own. Every wall gets its whole list every 2 s (`/internal/panels`, `WallPanels`) and lets go after 6 s of silence. A panel is taken from the old wall first; only its answer or the end of the lease frees it for the next, so two walls never send to it. `PixToneOutputService` takes the list through `Lend` and saves nothing but volume and mute. Use `Controlled` for what a panel shows and `AudioHosts` for sound; neither implies the other.
- `WallLeftovers` removes the copies the walls once had of all this, at the first start that finds `shared.json` and `panels.json` already there. Whoever moves something else from the walls to the orchestrator adds it there.
- On/off, brightness and night mode of all walls go through `WallProcesses.LightAsync` (`/internal/light`). In a wall only `NightModeManager` decides how bright it is: `SwitchWall`, `Dim`, `SetEnabled`. Setting `CanvasManager.Brightness` next to it lasts until its next tick.
- Remote controls (the Home Assistant integration [verpixeld-homeassistant](https://github.com/Jan1503/verpixeld-homeassistant)) read `WallStateService` through `/api/state/events` and put things over the layout with `ShowService` (`/api/show`, canvas `Show`, never saved with a layout). Raise `HostVersion.Api` when they may rely on something new, and `<Version>` in `Directory.Build.props` with every release.
- Alarms (`PanelAlerts`), rooms and door (`PanelHomeService`) and address changes (`PanelWatch`) are the orchestrator's too. `PanelWatch` looks for a lost panel by its name in the whole subnet: never start a test copy with the names of real panels.
- An RP2350 panel is 256×128 PixPlane bit-planes; a `verpixeld-receiver` (Pi) takes plain RGB in its own size (`NetworkPanelTarget.Rgb`). The virtual wall is the bounding box of placed panels; the host crops each panel's part.
- Same origin on every panel = clone. Gaps stay black. Overlap is allowed.
- `CanvasManager.Resize` can change the composite live. Overlay canvases (MediaPlayer, HA toast, voice, camera, startup) follow the wall. User canvases keep their size — stretch them in Studio.
- Settings → Network: type IPs (Docker cannot scan), drag tiles or Side by side / Stack. Saving writes `WallWidth`/`WallHeight` and `App.DisplayWidth`/`DisplayHeight`.

## Web UI

Plain ES in `verpixeld.Orchestrator/wwwroot`: `index.html` is the page of every wall (`/wall/{id}/`), `walls.html` with `js/overview.js` the overview (`/walls`). Do not add `?v=` to script/style URLs: the host serves index.html with a content hash on every local `.js`/`.css` (`AssetVersioning`), so a changed file is fetched at once and unchanged ones stay cached. Text that is not ours (canvas, scene, file, device, station names; titles) goes into HTML only through `escapeHtml` (helpers.js; it also escapes quotes, so attributes are safe). No inline handlers (`onclick=`, `oninput=` …), neither in index.html nor in JS templates: controls carry a marker (`data-action`, `data-input`, `data-change`, `data-keydown`, `data-submit`, `data-pointerdown`) and values in `data-*`, and the owning feature file wires them with `wire(container, { click: { name: (el, event) => … }, … })` or, for a rendered list or dialog, `onAction(container, { name: (dataset, el, event) => … })` (helpers.js; both delegate, so re-rendered content needs no rebinding, and they bind once per container). `dataAttrs({...})` / `markerAttrs(event, { action, ...data })` build escaped marker attributes in templates. Under delegation `return false` does nothing (call `event.preventDefault()`), and a direct listener on an ancestor must not `stopPropagation()` clicks it does not own. Every script is an ES module: index.html loads `js/main.js` (plus the classic `ui/splash.js`, which must paint first), main.js imports the modules in start order, and each module imports what it uses (`import { api } from '../core/api.js'`). Never add another `<script>` for a module (a module loaded once with `?v=` and once through an import runs twice). Imports carry no hash: the host serves unversioned JS/CSS with `Cache-Control: no-cache`. Base modules (`constants.js`, `core/api.js`, `utils/helpers.js`, `ui/toast.js`, `ui/modal.js`) import nothing from features, so they are evaluated first; start-up code runs through `onReady(...)`, which waits for DOMContentLoaded, so no module touches another's constants while the graph is still being evaluated. Names stay off `window`; the few `window.X` left (`api`, `toast`, `mediaState` …) are read that way on purpose. Check with `deno lint` and the rules `no-undef`, `no-import-assign`, `no-redeclare` (browser globals excepted) after moving code between files. An element moved out of its container at runtime (the Studio dropdowns go to `<body>` while open) needs its own `wire`, the container's delegation no longer sees it. Never set `el.onclick = …` on a marked control (it runs in addition to the wired handler). No browser dialogs: `showConfirm({...})` and `showPrompt({...})` (modal.js) answer once and close only themselves, so they work on top of another dialog. Studio is `layer-editor.js`. Media tab plays on a dedicated MediaPlayer overlay (not Main).

## Logging

`ILogger<T>` by constructor injection. `HostLoggerProvider` prints `[TAG] message` (warnings/errors marked) and feeds the web log (level filter). The tag is the class name without Service/Endpoints/Manager; keep an established tag with `[LogTag("ROTATE")]`. Message templates, not interpolation: `_log.LogWarning("Seek failed: {Message}", ex.Message)`. Errors are `LogError`, recoverable trouble `LogWarning`. A class that creates logged children takes `ILoggerFactory` and passes `loggers.CreateLogger<Child>()`. Static endpoint classes set a `private static ILogger Log` in their `Map…` method. `Console.WriteLine` only where no logger exists yet (startup before the host is built, static helpers); the web log guesses its level from the wording.

## Tests / deploy

```powershell
dotnet test D:\Development\RGB-Display\verpixeld\verpixeld.Tests\verpixeld.Tests.csproj
```

Pi bundle: `CanvasManagement/deploy.ps1` (linux-arm64). verpixeld only: `dotnet publish -o <folder>` in `verpixeld.Wall`, then in `verpixeld.Orchestrator` with the same folder.

## Do not

- Rewrite DI / introduce Serilog / split god classes unless the task is that file.
- Change PixPlane packing geometry.
- Auto-stretch existing Studio canvases when the wall grows.
