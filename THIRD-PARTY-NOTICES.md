# Third-party software in RigWatch

RigWatch is MIT licensed (see `LICENSE`). RigWatch.exe also contains the open-source components below, unmodified. Their full license texts are in the `licenses` folder and, inside the app, under Settings, About.

| Component | Used for | License | Source |
|---|---|---|---|
| .NET 10 and Windows Desktop runtime | Running the app | MIT, `dotnet-runtime.txt` | https://github.com/dotnet/runtime, https://github.com/dotnet/wpf, https://github.com/dotnet/winforms |
| WPF UI | Window style and controls | MIT, `wpf-ui.txt` | https://github.com/lepoco/wpfui |
| CommunityToolkit.Mvvm | View models | MIT, `communitytoolkit.txt` | https://github.com/CommunityToolkit/dotnet |
| ScottPlot | Charts | MIT, `scottplot.txt` | https://github.com/ScottPlot/ScottPlot |
| SkiaSharp and HarfBuzzSharp, with Skia and HarfBuzz | Drawing charts | MIT and others, `skiasharp.txt` | https://github.com/dotnet/SkiaSharp |
| OpenTK and OpenTK.GLWpfControl | Comes with ScottPlot | MIT | https://github.com/opentk/opentk, https://github.com/opentk/GLWpfControl |
| GLFW | Comes with OpenTK | zlib, `glfw.txt` | https://github.com/glfw/glfw |
| Microsoft.Data.Sqlite | History database | MIT | https://github.com/dotnet/efcore |
| SQLitePCLRaw | History database | Apache 2.0, text in `hidsharp-apache-2.0.txt` | https://github.com/ericsink/SQLitePCL.raw |
| SQLite | History database | Public domain | https://sqlite.org |
| LibreHardwareMonitorLib | Sensors | MPL 2.0, `mpl-2.0.txt` | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| DiskInfoToolkit, RAMSPDToolkit, BlackSharp.Core | Come with LibreHardwareMonitorLib | MPL 2.0, `mpl-2.0.txt` | https://github.com/Blacktempel |
| PawnIO modules | Come with LibreHardwareMonitorLib | LGPL 2.1, `pawnio-modules-lgpl-2.1.txt` | https://github.com/namazso/PawnIO.Modules |
| HidSharp | Comes with LibreHardwareMonitorLib | Apache 2.0, `hidsharp-apache-2.0.txt` | https://software.seekye.com/hidsharp |
| Mono.Posix, System.IO.Ports, System.Management and other System packages | Come with the libraries above | MIT | https://github.com/dotnet |

The source code of every component, including those under the MPL and LGPL, is available at the addresses above.

**No driver is included.** The PawnIO modules are small instruction files inside LibreHardwareMonitorLib. They do nothing unless the PawnIO driver is installed, which RigWatch never does.

Copyright notices for the MIT components without a file of their own:

- ScottPlot: Copyright (c) Scott Harden / Harden Technologies, LLC
- SkiaSharp: Copyright (c) 2015-2016 Xamarin, Inc. Copyright (c) 2017-2018 Microsoft Corporation
- OpenTK: Copyright (c) 2006-2020 Stefanos Apostolopoulos for the Open Toolkit project
- OpenTK.GLWpfControl: Copyright (c) 2022 Team OpenTK
- .NET, WPF, Windows Forms, Microsoft.Data.Sqlite and the System packages: Copyright (c) .NET Foundation and Contributors
- WPF UI: Copyright (c) 2021-2026 Leszek Pomianowski and WPF UI Contributors
- CommunityToolkit.Mvvm: Copyright (c) .NET Foundation and Contributors

The text of the MIT license is the same as in `LICENSE`, with these names in the copyright line.

RigWatch works with LM Studio, Ollama, Unsloth and other apps but is not affiliated with them, or with NVIDIA, AMD, Intel or Discord.
