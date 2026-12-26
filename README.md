# VRAMbo

**See what local LLMs do to your PC.** VRAMbo is a Windows hardware monitor that also knows which model is loaded, how fast it replies, what it costs to run, and whether the next one will fit.

Works with LM Studio, Ollama, Unsloth, Strata, Basalt and llama.cpp on NVIDIA graphics cards. AMD and Intel cards are supported too, but haven't been tested on real ones yet. Free and open source, with no account, no telemetry and no driver to install.

[![VRAMbo in motion: live dashboard, looks, color wheel, icons, menus, heat glow, two years of history, models that fit, sessions compared, insights and the overlay](docs/demo.gif)](docs/demo.mp4)

<p align="center"><a href="docs/demo.mp4">Full video</a> · recorded in the app with made-up data</p>

**[Download VRAMbo.exe](https://github.com/Crying1441/VRAMbo/releases/latest)** and run it. There is nothing to install.

> VRAMbo is a small weekend project, made and maintained by just me. If you find a bug or something is confusing, please [open an issue](https://github.com/Crying1441/VRAMbo/issues) and I'll look at it when I can.

## Highlights

- **Live token speed, with no proxy.** Read from what your LLM app already writes down, so your chat app's settings stay as they are.
- **Will it fit?** A verdict on every model you have downloaded, based on what it really took once you have run it.
- **Every run on record.** Speed, tokens, energy, electricity cost and peak temperatures. Pick two runs to compare them.
- **Two years of history** that still shows a spike of a few seconds.
- **Five insights** you won't find in a normal hardware monitor, from how long chats slow a model down to whether your cooler is getting dusty.
- **Alerts** on your PC, your phone or Discord, and a small **overlay** that stays on top of other windows.
- **Looks the way you like.** Five sets of colors, or your own from a color wheel, five icons, four menus, and a glow that turns red when your card gets too hot.
- **Small.** About 30 MB of RAM in the tray and no VRAM, because your models need it more.

## A closer look

### Dashboard

![Dashboard with token speed, VRAM, power, temperatures, load and RAM](docs/dashboard.png)

VRAM, RAM and power are shown against what your PC really has, such as "8.2 / 16 GB". Drag the cards into any order, and choose which ones to show: **Customize** lists only those your PC can fill, each with a word on what it means.

### Make it yours

![The dashboard in four looks: Jungle night, Blue board, Quiet gray and Daylight](docs/looks.png)

Pick a ready-made look in **Settings, Appearance**, or mix your own: colors, icon and icon color, circuit lines in the background, and a dashboard with your graphics memory on top or with separate cards. The menu can be full, icons only, tabs on top, or hidden. The button at the top left switches it, and you can drag its edge. The **heat glow** is a light at the bottom of the window that stays faint while your card is cool, turns amber as it warms up, and red when it is too hot.

![Settings with a color wheel to change single colors](docs/colors.png)

**Your own colors:** click the background, the cards, the text, the accent, the graphs or the warnings and pick any color from the wheel, or type a code such as `#FF0000`. The window changes while you drag. Each color can go back to the original, and so can all of them at once.

### Will it fit?

![Models page with a verdict for every downloaded model](docs/models.png)

What fills your VRAM right now, and a verdict on each downloaded model: fits, tight, fits if you close other programs, or too big. It starts as an estimate and becomes a measurement once you have loaded the model.

### LLM sessions

![Two sessions of the same model in different apps, compared](docs/sessions-compare.png)

VRAMbo notices when a model starts working and files the run under the right app, even though several apps share the same engine. Playing a game while LM Studio sits in the tray doesn't count.

### Insights

<table>
  <tr>
    <td width="50%"><img src="docs/insights-speed.png" alt="Speed vs. context"><br><b>Speed vs. context:</b> how much each model slows down as a chat gets longer</td>
    <td width="50%"><img src="docs/insights-calendar.png" alt="Usage calendar"><br><b>Usage calendar:</b> a year of days by hours, tokens or energy</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/insights-efficiency.png" alt="Efficiency"><br><b>Efficiency:</b> which app runs a model fastest, on the least energy</td>
    <td width="50%"><img src="docs/insights-vram.png" alt="VRAM by app"><br><b>VRAM by app:</b> what filled your VRAM, and when</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/insights-heat.png" alt="Heat curve"><br><b>Heat curve:</b> temperature at the same power, month by month, to spot dust or aging thermal paste</td>
    <td width="50%"><img src="docs/history.png" alt="History"><br><b>History:</b> zoom from two years down to one afternoon, and export to PNG or CSV</td>
  </tr>
</table>

### Overlay

<img src="docs/overlay.png" alt="Overlay with VRAM, RAM, temperature, power, load and token speed" width="186">

A small panel over your other windows. Choose the readings, size and opacity, and let clicks pass through it. Turn it on in Settings or from the tray icon.

### Alerts

In Windows, on your phone through [ntfy](https://ntfy.sh), or in Discord through a webhook:

- a hot GPU core, hotspot or memory junction, and thermal throttling
- VRAM nearly full, or a model overflowing into system RAM, the usual reason replies suddenly become slow
- a loaded model that nobody has used for an hour
- your own limits on any sensor
- a recap when a session ends, and Discord updates at any interval from 10 seconds to 30 days

VRAMbo only watches. It never unloads a model or changes a setting on your hardware.

## Install

1. Download `VRAMbo.exe` from the [latest release](https://github.com/Crying1441/VRAMbo/releases/latest).
2. Put it in any folder you like and run it. It is one file and needs no installer, no .NET and no administrator rights.

Windows may warn that it protected your PC, because the exe isn't signed: signing certificates cost money every year. If you're fine with that, choose **More info**, then **Run anyway**. Each release lists the file's SHA-256, which you can compare with the output of `Get-FileHash VRAMbo.exe` in PowerShell. You can also build it yourself, as described below.

VRAMbo doesn't look for updates. To update, exit it from the tray icon and replace the file. To remove it, first remove the sensor helper in Settings if you set it up, turn off "Start VRAMbo when I sign in" in Settings if you used it, then delete the exe and the folder `%LOCALAPPDATA%\VRAMbo`, which holds your history and settings.

**Coming from RigWatch?** That was VRAMbo's name up to version 2.7. Quit RigWatch, start VRAMbo, and it takes over your history and settings. Then delete `RigWatch.exe`.

### Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). For CPU, motherboard and drive temperatures you also need the "Desktop development with C++" tools of Visual Studio 2022 or its free Build Tools; without them the rest still works. From the project folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1
```

This builds one self-contained `VRAMbo.exe` in `%LOCALAPPDATA%\Programs\VRAMbo` and adds a Start menu shortcut. Add `-StartWithWindows` to start it in the tray when you sign in, or `-Uninstall` to remove it.

### CPU, motherboard and drive temperatures

These are optional and off by default, because Windows only allows them through a kernel driver. VRAMbo doesn't include one, and neither the app nor `setup.ps1` will install one. If you want these readings, you install [PawnIO](https://pawnio.eu) yourself and turn the sensors on in Settings.

Reading them also takes admin rights. VRAMbo doesn't ask for those itself: it sets up a small helper, with one prompt from Windows. The helper is a Windows service in `C:\Program Files\VRAMbo Sensor Helper`, where other programs can't change it without admin rights. It only sends readings, takes no input from VRAMbo, uses no network, and stops about 20 seconds after VRAMbo closes. Settings has a button to remove it. If you deleted VRAMbo first, run this in a PowerShell window opened as administrator:

```powershell
sc.exe stop VRAMboSensorHelper; sc.exe delete VRAMboSensorHelper; Start-Sleep 5; Remove-Item 'C:\Program Files\VRAMbo Sensor Helper' -Recurse
```

You don't need to run VRAMbo as administrator for anything. If you do, it starts LM Studio's `lms.exe` with your normal rights, or not at all if Windows doesn't allow that. In that case Settings says that LM Studio's token speed is unavailable.

Some games' anti-cheat checks which drivers are installed, even while VRAMbo is closed. PawnIO shouldn't be a problem, but it hasn't been tested with any anti-cheat, so nobody can promise it won't get you flagged. If you play games with anti-cheat, leave this off.

## What works with what

- Windows 10 or 11, 64-bit
- A graphics card from NVIDIA, AMD or Intel with a current driver. Integrated graphics are used when there is no card.
- Any of the apps below for the model features.

| | LM Studio | Unsloth | Strata | Basalt | llama.cpp | Ollama | Others |
|---|---|---|---|---|---|---|---|
| Sessions, energy, temperatures | yes | yes | yes | yes | yes | yes | yes |
| Loaded model | yes | yes | yes | yes | yes | yes | no |
| Token speed | yes | yes | yes | yes, unless it needs an API key | with `--metrics`, unless it needs an API key | no | no |
| "Will it fit?" | yes | no | no | no | no | yes | no |

"Others" are matched by program name (Settings, LLM runtimes). VRAMbo never looks for or uses an app's API key.

What each make of GPU reports:

| | NVIDIA | AMD | Intel |
|---|---|---|---|
| Temperature, load, power, VRAM, fan | yes | yes | yes |
| VRAM and load by program | yes | yes | yes |
| Power limit and throttling | yes | no | no |
| Built-in energy meter | yes | no, uses power over time | no, uses power over time |

AMD and Intel support follows their drivers' documented sensors but has not been tried on a real card yet. If a reading is missing or wrong, please open an issue.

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
| Electricity price by state | [U.S. Energy Information Administration](https://www.eia.gov/electricity/monthly/epm_table_grapher.php?t=epmt_5_6_b), home prices for January to October 2026, built in |
| Downloaded models and where they are | LM Studio's and Ollama's own lists, whichever drive the models are on |

Worth knowing:

- Drivers and firmware reserve a little memory, so a 16 GB card has about 15.9 GB usable. VRAMbo shows the fitted size and bases percentages on the usable size. Hover over the value for both.
- "Will it fit?" adds 1.5 GB to the file size for models you haven't loaded yet. The real figure depends on context length and architecture, which is why it is replaced by a measurement as soon as there is one.
- History also has more detailed readings, such as memory clock or P-core load, under "More detail". They can have alerts too.
- "Speed vs. context" needs the full length of a chat with each reply. LM Studio, Unsloth, Strata and Basalt give it; llama.cpp's `--metrics` page doesn't. If Strata's server needs a key, its log leaves the length out for prompts it read in no time, so those replies are skipped.
- "VRAM by app" starts with version 2.3. Older history only has the total.
- Strata and Basalt keep part of a model in RAM on purpose, so the "overflowing into system RAM" alert leaves them out.
- Windows hides the overlay behind games in exclusive full screen. Borderless and windowed games are fine.

## Memory

VRAMbo shares a PC with models that need every gigabyte, so it is kept small. Measured with version 2.7 on a 64 GB PC with 90 sessions of history:

| | RAM in use | VRAM |
|---|---|---|
| In the tray | about 30 MB | 0 |
| Window open | 100 to 130 MB | 0 |

The window is drawn without the graphics card to keep VRAM free. If scrolling feels slow, turn on "Draw the window with the graphics card" in Settings, App. Discord updates every 10 seconds make no measurable difference. The exe is about 200 MB because it isn't compressed: .NET would unpack a compressed one into RAM, which took about 85 MB more.

## Privacy

Everything stays on your PC, in `%LOCALAPPDATA%\VRAMbo`, including your Discord webhook and ntfy topic. The history also holds the names of programs that used at least 0.1 GB of VRAM, for the "VRAM by app" graph. Treat that folder's `settings.json` like a password file and don't share it. Messages leave out your PC's name unless you turn that on. The state you pick for electricity prices is only looked up in a list inside the app. VRAMbo only goes online to send the ntfy or Discord messages you set up. It asks LLM apps for their status over this PC's own loopback address.

LM Studio's log stream contains reply text next to the speed figures. VRAMbo keeps the figures and discards the text as it reads. You can turn this off in Settings, LLM runtimes.

## Development

```powershell
dotnet build
dotnet test
.\tools\build-release.ps1 -OutDir dist\release   # one VRAMbo.exe to give to other people
.\tools\measure-memory.ps1                      # RAM in the tray and with the window open
```

`build-release.ps1` stops if the finished app or the repository contains a Discord webhook, your ntfy topic, user folder, PC name or git email, or if there is a driver, demo code or a package with a known security problem in the app.

- `src/VRAMbo.Core`: sensors, sampling, storage, alerts and LLM tracking, with no UI
- `src/VRAMbo.App`: the WPF app
- `src/VRAMbo.App/Demo`: takes the screenshots and records the video above. It isn't part of a normal build, only of one with `-p:Demo=true`.
- `tests/VRAMbo.Core.Tests`: unit tests
- `tools/VRAMbo.DemoSeed`: fills a folder with a year of made-up history. Point `VRAMBO_DATA_DIR` at it to try the app without touching your own data.

Ideas for later are in [FUTURE-IMPLEMENTATIONS.md](FUTURE-IMPLEMENTATIONS.md).

## License

[MIT](LICENSE). VRAMbo is built on other people's open-source work, listed with its licenses in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and in the app under Settings, About.

VRAMbo isn't affiliated with the makers of the apps and hardware it works with.
