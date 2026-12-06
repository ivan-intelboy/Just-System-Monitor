# Just System Monitor (Beta 1)

Minimalist, fast, open-source PC hardware monitoring, session logger, and customizable gaming overlay for Windows 11/10 — inspired by the clarity of AMD Adrenalin metrics and the flexibility of MSI Afterburner / Steam overlays. Потребление ОЗУ моей программой составляет до 200 Мб, что значительно меньше аналогов
## ⬇️ Скачать / Download

> **[👉 Скачать Just System Monitor (Beta 1, Windows x64 Portable .zip)](https://github.com/ivan-intelboy/Just-System-Monitor/releases/latest/download/JustSystemMonitor-Beta1-win-x64-Portable.zip)**
>
> *Или откройте [страницу релизов (Releases)](https://github.com/ivan-intelboy/Just-System-Monitor/releases/latest). Распакуйте архив и запустите `JustSystemMonitor.exe`.*
<img width="1918" height="925" alt="image" src="https://github.com/user-attachments/assets/d691e671-4680-4235-8a36-396c502a94a9" />
<img width="634" height="360" alt="image" src="https://github.com/user-attachments/assets/21b322e5-58ac-4d7f-baa6-37efb454723e" />



> [!WARNING]
> **Anti-Cheat & Administrator Privileges Notice / Предупреждение об античитах и правах администратора**
> - **Administrator rights** are required to read motherboard Super I/O sensors, CPU power/clocks, fan speeds, and ETW frame-presentation telemetry (`DXGI` / `DxgKrnl`).
> - **Safe Overlay Mode:** Just System Monitor uses a transparent Windows TopMost click-through overlay (works in Borderless / Windowed games) and does **not** inject DLLs into game processes.
> - **Online Games with Kernel Anti-Cheat:** Hardware monitoring drivers (such as `LibreHardwareMonitorLib` / `WinRing0` / `PawnIO` kernel drivers) and global keyboard/mouse hooks or ETW/overlay windows may be flagged or blocked by strict kernel-level anti-cheats (e.g., Riot Vanguard, FACEIT AC, Easy Anti-Cheat, BattlEye). Use at your own discretion in competitive online games with active kernel anti-cheats.

---

## Key Features / Основные возможности

- **First-Launch Wizard (`RU / EN`)**: Instant language switch (`Continue in English` / `Русский`) and global hotkey setup right on first launch.
- **Minimalist Gray + Orange UI**: Clean dashboard with expandable AMD-Adrenalin-style sensor rows (`расшир. v`), circular gauges, live graphs, and `-` collapse buttons on metrics and columns.
- **Custom Layout Mode («Как в мобильных играх»)**: Drag and reposition cards/blocks, resize, adjust opacity, and save your layout inside profiles.
- **Multi-Profile System (`конфиг v`)**: Create, duplicate, switch, and edit profiles combining monitored sensors, dashboard layout, colors, and overlay settings.
- **Two Overlay Modes + Full Configurator**:
  - **MSI Mode**: Vertical color-grouped stats with optional inline graphs.
  - **Steam Mode**: Compact horizontal top bar with FPS (`Cur / ↓Min / ↑Max`), mini-graphs, CPU, GPU, VRAM, and RAM.
- **Session Logger & Preview (`● Журнал`)**: Record chosen sensors even with the overlay disabled; preview interactive timelines with `Min / Avg / Max / 1% Low` and export to `.csv`, `.json`, or `.png`.
- **Advanced Metrics (`Доп. показатели`)**:
  - **Fan Curves (`Temp ↔ RPM`)**: Live temperature-vs-RPM curves for CPU cooler and case fans (bind any fan to CPU, GPU, motherboard, or `Max(CPU, GPU)`).
  - **RAM Latency Benchmark (`ns`)**: Built-in pointer-chasing microbenchmark for L1 / L2 / L3 cache and DRAM latency in nanoseconds + memory bandwidth.
  - **Monitor Hz vs FPS Sync**: Real-time monitor refresh rate detection, frame time, `1% / 0.1% Low`, VRR range & missed present tracking.
  - **Input Lag & Peripherals**: Raw mouse polling rate (`Hz`), polling jitter, input-to-present latency estimate, interactive click latency test, and Bluetooth / XInput controller battery levels.
  - **PSU Monitor & 80+ Efficiency Estimator**: Direct telemetry for supported USB PSUs plus real-time DC load, estimated efficiency, wall draw, and heat loss calculator for standard PSUs, alongside `+12V / +5V / +3.3V` rail stability.

## Build from Source

Requires **.NET 8 SDK** on Windows 10/11 (x64):

```powershell
cd src
dotnet restore
dotnet build -c Release
dotnet publish JustSystemMonitor/JustSystemMonitor.csproj -c Release -r win-x64 --self-contained false -o ..\App
```

## License

[MIT](LICENSE)
