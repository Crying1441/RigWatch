# RigWatch

A Windows hardware monitor for people who run LLMs on their own PC. It shows what a normal monitor shows (temperatures, power, VRAM, load, RAM), and also knows which model is loaded, how fast it is replying, what it costs to run, and whether the next model you want to try will fit.

![Dashboard](docs/dashboard.png)

## What it does

**Readings against the real maximum.** VRAM, RAM and GPU power are shown as "9.9 / 16 GB", with a bar, so a recent peak is never mistaken for the size of your card.

**Token speed without a proxy.** RigWatch reads tokens per second and token counts from the logs and local status pages that LM Studio, Unsloth, Strata, Basalt and llama.cpp already have. You don't have to change where your chat app connects.

**Knows which app is working.** LM Studio, Unsloth and Jan all run the same engine program, so RigWatch looks at where an engine is installed and what started it. Every session is filed under the right app, and moving from one app to another starts a new session.

**Always-on-top overlay.** VRAM, RAM, GPU temperature and power in a small panel over your other windows. Choose the readings, size and opacity, and let clicks pass through it. Turn it on in Settings or from the tray icon.

![Overlay](docs/overlay.png)

**Models page.** See how VRAM is split between the model, other programs and free space, and get a verdict on every model you have downloaded: fits, tight, fits if you close other programs, or too big. Once you have loaded a model, the verdict uses what it really took on your PC instead of an estimate.

**LLM sessions.** Each run is recorded with its model, speed, tokens, energy, joules per token, electricity cost, peak temperatures and throttling. Filter by app, or select two sessions to compare them.

**Sessions mean LLM work.** GPU load is attributed to the runtime itself, so playing a game while LM Studio sits in the tray doesn't create a session.

**Alerts** in Windows, on your phone through [ntfy](https://ntfy.sh), or in Discord through a webhook:
- hot GPU core, hotspot or memory junction, and thermal throttling
- VRAM nearly full
- a model overflowing into system RAM, the usual reason replies suddenly become slow
- a loaded model that nobody has used for an hour
- your own thresholds on any sensor
- an optional recap when a session ends

**History** for up to two years: 10-second detail for a week, then 5-minute and hourly rows that keep the minimum and maximum, so short spikes stay visible. Charts zoom, pan and export to PNG or CSV.

![LLM sessions](docs/sessions.png)

## Requirements

- Windows 10 or 11, 64-bit
- A graphics card from NVIDIA, AMD or Intel with a current driver. Integrated graphics are used when there is no card.
- Any of the apps below for the model features.

| | LM Studio | Unsloth | Strata | Basalt | llama.cpp | Ollama | Others |
|---|---|---|---|---|---|---|---|
| Sessions, energy, temperatures | yes | yes | yes | yes | yes | yes | yes |
| Loaded model | yes | yes | yes | yes | yes | yes | no |
| Token speed | yes | yes | yes | yes, unless it needs an API key | with `--metrics`, unless it needs an API key | no | no |
| "Will it fit?" | yes | no | no | no | no | yes | no |

"Others" are matched by program name (Settings, LLM runtimes). RigWatch never looks for or uses an app's API key.

What each make of GPU reports:

| | NVIDIA | AMD | Intel |
|---|---|---|---|
| Temperature, load, power, VRAM, fan | yes | yes | yes |
| VRAM and load by program | yes | yes | yes |
| Power limit and throttling | yes | no | no |
| Built-in energy meter | yes | no, uses power over time | no, uses power over time |

AMD and Intel support follows their drivers' documented sensors but has not been tried on a real card yet. If a reading is missing or wrong, please open an issue.

## Install

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). From the project folder:

```powershell
.\setup.ps1 -SkipPawnIO
```

This builds one self-contained `RigWatch.exe` in `%LOCALAPPDATA%\Programs\RigWatch` and adds a Start menu shortcut. Add `-StartWithWindows` to start it in the tray when you sign in, or run `.\setup.ps1 -Uninstall` to remove it.

Leave out `-SkipPawnIO` to also install the PawnIO driver, which CPU, motherboard and drive temperatures need. Those sensors are off until you turn them on in Settings, and they require running as administrator.

## Where the numbers come from

| Reading | Source |
|---|---|
| NVIDIA load, power, clocks, VRAM, throttling | NVIDIA's management library (NVML), the same source as `nvidia-smi` |
| AMD and Intel readings | [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), with Windows' own counters for anything the driver leaves out |
| Session energy | The GPU's built-in energy meter, or power over time on cards without one |
| VRAM per program, shared GPU memory | The Windows counters behind Task Manager |
| Replies from Strata and Basalt | Their local `/health` and `/metrics` pages, or Strata's log when its server needs a key |
| Replies from Unsloth | The log of the llama-server it starts |
| GPU memory junction and hotspot temperature | [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) |
| RAM and CPU load | Windows |

Worth knowing:

- Drivers and firmware reserve a little memory, so a 16 GB card has about 15.9 GB usable. RigWatch shows the fitted size and bases percentages on the usable size. Hover over the value for both.
- "Will it fit?" adds 1.5 GB to the file size for models you haven't loaded yet. The real figure depends on context length and architecture, which is why it is replaced by a measurement as soon as there is one.
- Strata and Basalt keep part of a model in RAM on purpose, so the "overflowing into system RAM" alert leaves them out.
- Windows hides the overlay behind games in exclusive full screen. Borderless and windowed games are fine.

## Privacy

Everything stays on your PC, in `%LOCALAPPDATA%\RigWatch`. RigWatch only goes online to send the ntfy or Discord messages you set up. It asks LLM apps for their status over this PC's own loopback address.

LM Studio's log stream contains reply text next to the speed figures. RigWatch keeps the figures and discards the text as it reads. You can turn this off in Settings, LLM runtimes.

## Development

```powershell
dotnet build
dotnet test
```

- `src/RigWatch.Core`: sensors, sampling, storage, alerts and LLM tracking, with no UI
- `src/RigWatch.App`: the WPF app
- `tests/RigWatch.Core.Tests`: unit tests
- `tools/RigWatch.DemoSeed`: fills a folder with a year of made-up history. Point `RIGWATCH_DATA_DIR` at it to try the app without touching your own data.
