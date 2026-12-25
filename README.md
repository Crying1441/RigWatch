# RigWatch

A Windows hardware monitor for people who run LLMs on their own PC. It shows what a normal monitor shows (temperatures, power, VRAM, load, RAM), and also knows which model is loaded, how fast it is replying, what it costs to run, and whether the next model you want to try will fit.

![Dashboard](docs/dashboard.png)

## What it does

**Readings against the real maximum.** VRAM, RAM and GPU power are shown as "9.9 / 16 GB", with a bar, so a recent peak is never mistaken for the size of your card.

**Token speed without a proxy.** RigWatch reads tokens per second, time to first token and token counts from LM Studio's own log stream. You don't have to change where your chat app connects.

**Models page.** See how VRAM is split between the model, other programs and free space, and get a verdict on every model you have downloaded: fits, tight, fits if you close other programs, or too big. Once you have loaded a model, the verdict uses what it really took on your PC instead of an estimate.

**LLM sessions.** Each run is recorded with its model, speed, tokens, energy, joules per token, electricity cost, peak temperatures and throttling. Select two sessions to compare them.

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
- An NVIDIA GPU with a current driver. Without one, only CPU load and RAM are shown.
- LM Studio or Ollama for the model features. Other runtimes are recognized by process name (Settings, LLM runtimes) and get sessions, energy and temperatures.

| | LM Studio | Ollama | Others |
|---|---|---|---|
| Sessions, energy, temperatures | yes | yes | yes |
| Loaded model and "Will it fit?" | yes | yes | no |
| Token speed | yes | no | no |
| Share of the model on the GPU | no | yes | no |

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
| GPU load, power, clocks, VRAM, throttling | NVIDIA's management library (NVML), the same source as `nvidia-smi` |
| Session energy | The GPU's built-in energy meter, or power over time on cards without one |
| VRAM per program, shared GPU memory | The Windows counters behind Task Manager |
| GPU memory junction and hotspot temperature | [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) |
| RAM and CPU load | Windows |

Two things worth knowing:

- Drivers and firmware reserve a little memory, so a 16 GB card has about 15.9 GB usable. RigWatch shows the fitted size and bases percentages on the usable size. Hover over the value for both.
- "Will it fit?" adds 1.5 GB to the file size for models you haven't loaded yet. The real figure depends on context length and architecture, which is why it is replaced by a measurement as soon as there is one.

## Privacy

Everything stays on your PC, in `%LOCALAPPDATA%\RigWatch`. RigWatch only goes online to send the ntfy or Discord messages you set up.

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
