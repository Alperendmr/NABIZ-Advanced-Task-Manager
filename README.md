# NABIZ - Advanced Task Manager & Monitoring Tool

**English** | [Türkçe](README.tr.md)

NABIZ is a task manager and system monitor for Windows 10 and 11. It covers what the built-in Task Manager does and adds more detail, network tools and customization in a smooth, simple interface.

*"Nabız" means "pulse" in Turkish.*

<!-- Screenshots: upload your images to docs/screenshots, then delete this line and the closing line below.
![Processes](docs/screenshots/processes.png)
![Performance](docs/screenshots/performance.png)
-->

## Download

1. Go to the [latest release](../../releases/latest).
2. Download the `.exe` file under **Assets**.
3. Run it. There is nothing to install, and .NET is not required.

> Windows SmartScreen may show a warning because the app is not digitally signed. If you downloaded it from this page and want to continue, choose **More info > Run anyway**. You can also build it yourself from the source code.

## Features

**Processes**
- Tree view that groups processes by app
- Type to find, sortable columns and a column picker
- End, suspend, change priority, set CPU affinity, efficiency mode and memory dump
- Per-process CPU, memory, disk, GPU and network usage

**Performance**
- Live graphs for CPU, memory, disk, GPU and network; hover over a graph to see past values
- A separate graph for each logical processor
- Hardware details such as RAM speed and type, cache sizes, disk model and driver version
- GPU, disk and thermal zone temperatures, where the hardware reports them
- The processes that read and write the most, for each disk

**Network**
- Active connections and the apps that use them
- Built-in tools: ping, trace route, DNS lookup, port check, website test, public IP, Wi-Fi status and more

**Services, startup and more**
- Start, stop and restart services, and change their startup type
- Startup apps with icon, publisher and estimated impact
- App history and users pages

**Convenience**
- Light and dark themes, or follow the system
- Turkish and English interface
- Mini window that stays on top, and a live CPU icon in the notification area
- Optional alerts for high CPU or memory usage
- Settings can be exported and imported

## Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl + F` | Search on the current page |
| `Ctrl + N` | Run a new task |
| `Ctrl + T` | Switch theme |
| `Delete` | End the selected process |
| `F5` | Refresh |
| `Ctrl + Alt + N` | Show or hide NABIZ from anywhere (can be turned on in Settings) |

## Good to know

- **Administrator rights:** NABIZ runs without them, but per-app network usage and some actions on system processes and services need them.
- **CPU temperature:** Windows does not provide the real core temperature without an extra driver. NABIZ shows the thermal zone value reported by the motherboard, which can be lower than the core temperature. Some PCs do not report it at all.
- **Internet access:** The public IP tool connects to `api.ipify.org` when you run it. The other network tools connect to the address you enter.

## Build from source

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), which is included with Visual Studio 2026.

1. Select **Code > Download ZIP** on this page and extract it.
2. Double-click `build.bat`. The first build needs an internet connection to download packages.
3. The app is created at `publish\Nabiz.exe`.

For other processors, run `build.bat arm64` or `build.bat x86` from the command line.

## Built with

C#, WPF and .NET 10, with these packages: `Microsoft.Diagnostics.Tracing.TraceEvent`, `System.Management` and `System.ServiceProcess.ServiceController`.

## Feedback

Found a bug or have an idea? Open an [issue](../../issues) in English or Turkish. For bugs, please include your Windows version, your NABIZ version and a screenshot if possible.

## License

Released under the [MIT License](LICENSE).
