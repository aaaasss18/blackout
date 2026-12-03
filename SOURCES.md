# Sources and licenses

Blackout source is licensed under [GPL-2.0-or-later](LICENSE). Third-party components retain their respective licenses. The case model, interface graphics and simulator screenshot are Blackout assets.

## Third-party binaries

| Binary | Provenance | License and corresponding source |
| --- | --- | --- |
| `PawnIOLib.dll` | [OpenRGB dependency](https://github.com/CalcProgrammer1/OpenRGB/blob/30a250c7df4b38380b24eacd871eaa75d125b9b3/dependencies/PawnIO/PawnIOLib.dll) | [LGPL-2.1-or-later](licenses/PawnIOLib-LGPL-2.1.txt). [PawnIOLib source snapshot](vendor/source/PawnIOLib-aef64eb.zip) from [upstream aef64eb](https://github.com/namazso/PawnIOLib/tree/aef64eb8810d93791dd24d8c318db2e3b119b264). |
| `SmbusI801.bin` | Byte-for-byte match with [PawnIO Modules 0.2.11](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.11). | [LGPL-2.1-or-later](licenses/PawnIOLib-LGPL-2.1.txt). [PawnIO Modules source snapshot](vendor/source/PawnIO.Modules-0.2.11.zip). |
| `hidapi-hotplug.dll` | [OpenRGB x64 dependency](https://github.com/CalcProgrammer1/OpenRGB/blob/da824ccfa81add10e7a1e9b1d739503ff898a3d8/dependencies/hidapi-hotplug-win/x64/hidapi-hotplug.dll). | [BSD license](licenses/hidapi-BSD.txt). [HIDAPI Hotplug fork](https://gitlab.com/OpenRGBDevelopers/hidapi-hotplug) and [HIDAPI upstream](https://github.com/libusb/hidapi). |
| `LibreHardwareMonitorLib.dll` | LibreHardwareMonitor 0.9.6. | [MPL-2.0](licenses/LibreHardwareMonitor.txt). [Corresponding source at revision 3d331e3](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701) and its [source archive](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/archive/3d331e3370efb858411f19511373eff65a218701.zip). |
| `System.*.dll` | Supporting .NET libraries in `vendor/sensors`. | [MIT](licenses/Dotnet-libraries-MIT.txt). [.NET source](https://github.com/dotnet/runtime). |

The build script embeds the libraries and module above. Windows loads the native libraries from local files after verifying their hashes. To rebuild with a locally modified copy, replace the dependency, update its expected hash in `source/BoardRam.cs`, and rebuild Blackout with `source/build.ps1`. The upstream snapshots include the libraries' source and build files.

The signed PawnIO Windows driver is an optional system dependency available from its [maintainer](https://pawnio.eu/).

## Implementation references

- MSI GPU control, ENE memory lighting, ASUS Aura and SMBus transports draw on [OpenRGB](https://github.com/CalcProgrammer1/OpenRGB), particularly [MSIGPUv2Controller](https://github.com/CalcProgrammer1/OpenRGB/tree/master/Controllers/MSIGPUController/MSIGPUv2Controller), the [NvAPI SMBus adapter](https://github.com/CalcProgrammer1/OpenRGB/blob/master/i2c_smbus/Windows/i2c_smbus_nvapi.cpp), [ENE SMBus](https://github.com/CalcProgrammer1/OpenRGB/tree/master/Controllers/ENESMBusController), the [PawnIO SMBus adapter](https://github.com/CalcProgrammer1/OpenRGB/blob/master/i2c_smbus/Windows/i2c_smbus_pawnio.cpp), and [ASUS Aura USB](https://github.com/CalcProgrammer1/OpenRGB/tree/master/Controllers/AsusAuraUSBController/AsusAuraUSBController).
- Corsair USB lighting follows [liquidctl's Commander Pro family protocol](https://github.com/liquidctl/liquidctl/blob/main/liquidctl/driver/commander_pro.py). Windows lighting uses [LampArray](https://learn.microsoft.com/en-us/uwp/api/windows.devices.lights.lamparray).
- NVIDIA readings use the installed driver through [NVAPI](https://docs.nvidia.com/nvapi/group__gpucooler.html) and [NVML](https://docs.nvidia.com/deploy/nvml-api/). Board fan profiles draw on [LibreHardwareMonitor's Super I/O implementation](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Motherboard/SuperIOHardware.cs).
- The reference model uses manufacturer dimensions and component layout as reference. [ASUS board specifications](https://www.asus.com/motherboards-components/motherboards/prime/prime-z790-a-wifi/techspec/) · [MSI cooler specifications](https://www.msi.com/Liquid-Cooling/MPG-CORELIQUID-P22-360/Specification).
