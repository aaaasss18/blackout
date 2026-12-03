# Blackout

A portable Windows workbench for PC lighting, cooling and hardware monitoring. Edit RGB zones on a 3D PC model, link fans to measured RPM, and keep the readings you care about on the workbench.

**[Download for Windows](https://github.com/aaaasss18/blackout/releases/latest)** · [Русский](README.ru.md) · [Hardware compatibility](docs/compatibility.md)

![Blackout showing a 3D PC, a colour editor, scene previews and a pinned RPM reading in simulator mode](docs/workbench.png)

## Start here

1. Extract `Blackout-3.7-Portable.zip` to a writable folder and open `Blackout.exe`. The app targets Windows 10/11 x64 with .NET Framework 4.8.
2. Use **Lights off** to turn off supported lighting, or select a component and open **Colour & effects**. **Send** applies the preview.
3. Use **Fans** for RPM, preset groups and fan tests. Open a reading under **Sensors** to pin it or view its history.

Try the editor without hardware through **Menu → Settings → Open simulator**, or run `Blackout.exe --simulator`. A 2D view is available under **View & graphics**.

## What you can do

- **Lighting and LCDs** — create scenes with per-zone RGB/RGBW controls, effects and brightness where supported. Crop and rotate images for compatible displays.
- **Cooling** — use measured fan RPM on the model, run an eight-second test, and set curves or presets on supported channels. A group change can be cancelled. Pumps have separate controls.
- **Monitoring** — pin up to three sensors, view session minimums and peaks, and export up to five minutes of readings to CSV.
- **Scene library** — reorder scenes and export the whole reel. Imports show a preview and keep existing scenes.

Device support is determined per adapter, zone and driver. [See the tested hardware and requirements.](docs/compatibility.md)

## Local data

Profiles, preferences and diagnostics stay in the portable `Data` folder. The editor and simulator run offline without an account or administrator access. The optional OpenRGB adapter connects to a local SDK. Review diagnostic files before sharing them.

## Build

Use Windows x64 with .NET Framework 4.8 and the Windows 10 or 11 SDK. From the repository root in PowerShell:

```powershell
.\source\build.ps1
.\source\build.ps1 -Console -OutputPath "$PWD\Blackout-check.exe"
.\Blackout-check.exe --self-test
```

Blackout is licensed under [GPL-2.0-or-later](LICENSE). See [third-party sources and licenses](SOURCES.md) and the [adapter interface](ADAPTERS.md).
