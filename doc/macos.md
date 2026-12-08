# macOS: build, flash, and configure

## Firmware build

Install SDCC and make (Apple's command line tools include make). With Homebrew:

```sh
brew install sdcc
cd src/firmware
make clean
make all TARGET_CONTROLLER=BBS02
```

The output is `src/firmware/bbs-fw.hex`. Use `BBS02`, not `BBSHD`, for a
BBS02 controller. Clean before changing target controllers: both targets share
object filenames. The Makefile now uses Unix commands on macOS as well as Linux.
The checked-out source identifies itself as firmware **1.5.99**, a development
version. A successful build alone does not establish safe motor operation.

## MCU identification and flashing

Use the Python virtual environment in which you installed stcgal. Close the
configuration tool before using stcgal; only one program can own the serial port.
Connect a Bafang USB programming cable in place of the display. The battery
powers the motor/controller; USB alone does not. Do not flash or configure while
charging the battery.

```sh
source ~/.venvs/stcgal/bin/activate
ls /dev/cu.*
# Substitute your cable's actual port. No file means identification only.
stcgal -P stc15 -p /dev/cu.usbserial-XXXX
```

Switch battery power off before running the command. When prompted to cycle
power, turn it on. BBS02B supported MCUs listed in the upstream README are
`STC15F2K60S2` and `IAP15F2K61S2`. The project reports instability on BBS02;
an eligible MCU is not a guarantee of hardware compatibility or stability.
Retain the identification output and obtain the correct original firmware for
your exact controller before replacing it. Identification is **not** a firmware
backup; stcgal does not offer general read-out of the original program flash.

Only when you are ready to replace the installed firmware:

```sh
# This ERASES/WRITES program flash. Run from the repository root.
stcgal -P stc15 -p /dev/cu.usbserial-XXXX -b 19200 -t 20000 src/firmware/bbs-fw.hex
```

Use the same power sequence. `-t 20000` sets the required 20 MHz oscillator trim
(the argument is in kHz). The 19200-baud transfer was verified on an
IAP15F2K61S2 BBS02 controller; 115200 baud timed out during erase on the same
setup. Do not use DTR autoreset (`-a`) unless your cable has
appropriate external power-switching circuitry.

## Portable configuration tool

The new `src/tool-portable` tool targets macOS 15 or later using .NET 10 and
Avalonia. It shares the
original Windows tool's `Configuration.cs` and `EventLogEntry.cs`, including the
Windows XML file format and configuration versions 1–5 for reading. Only current
configuration version 5 can be written, reset, or calibrated. The existing WPF
Windows UI is unchanged; its shared configuration encoder now rounds voltage
and wheel-size values instead of truncating floating-point representations.

Build with the .NET 10 SDK:

```sh
# From repository root. If dotnet is not on PATH:
export PATH="/usr/local/share/dotnet:$PATH"
dotnet run --project src/tool-portable/Desktop/BBSFW.Desktop.csproj
```

Build a self-contained local Mac application (includes the .NET runtime):

```sh
sh scripts/build-macos-tool.sh
open artifacts/BBSFWTool-osx-arm64.app
# For an Intel Mac, build with: sh scripts/build-macos-tool.sh x86_64
```

The app is locally ad-hoc signed, not notarized for public distribution. The
Apple Silicon build is validated on this development Mac; Intel/Windows/Linux
runtime behavior needs verification on those systems.

### Use

1. Close stcgal. Power the controller from the battery and connect the cable.
2. Refresh ports, select the cable's `/dev/cu.*` port, then Connect.
3. The tool reads the BBS-FW version and controller model and loads settings.
   **Factory Bafang firmware cannot connect to this tool.** An initial timeout
   before BBS-FW is installed does not imply the cable or app is faulty.
4. Save an XML copy of the original settings, then edit System or Assist levels.
5. Write + verify asks for confirmation, writes settings, then reads them back
   and compares the bytes. A successful acknowledgement alone is insufficient.
6. Calibration saves/resets measured battery voltage correction. Event log has
   explicit start/stop and export controls. On connection the tool queries the
   firmware's logging state, including logging left on by another client. USB
   disconnection resets the controls; reconnecting queries the state again.
   The viewer retains a bounded recent log.

All numeric inputs use a decimal point and metric units except wheel size in
inches. "Display imperial units" changes the controller's display setting; it
does not change editor units. Each assist page has levels 0–9. Assist checkboxes
expose the firmware's flags; no checked flags disables that level. PAS and Cruise
are mutually exclusive. Variable PAS and Torque PAS require PAS and cannot be
combined. Torque PAS is only available on TSDZ2. Do not enable options without
understanding their effect on motor behavior.

Portable XML files include an optional `UseFreedomUnits` element so the display
unit setting survives saving and reopening. Windows-tool XML files omit this
element; opening one retains the editor's current display-unit selection.
The Windows tool can read portable files but does not preserve this extension
when it saves them again.

XML may be edited offline after selecting the target controller. Opening a file
does not write to hardware. Import/export validates structure and finite numeric
values so a legacy or out-of-range configuration can be backed up unchanged.
Controller-specific ranges and assist-option combinations are enforced before
writing to hardware. The app requires a successful controller read in the
current connection before permitting a settings write. Current limits follow
the upstream tool (BBS02: 30 A, BBSHD: 33 A, TSDZ2: 20 A); these are software
bounds, not recommendations for your motor, battery, or controller.

### Verification

```sh
dotnet run --project src/tool-portable/Checks/BBSFW.Checks.csproj
```

Checks exercise the XML/binary codec against an independent wire fixture,
all 9901 centivolt values from 1–100 V, all 301 wheel sizes from 10–40 inches,
imperial-unit XML round-trips, legacy/invalid-setting archives, serial framing,
checksums, mock controller read/write/read-back, calibration encoding, version
rejection, timeout handling, and desktop controls in Avalonia's headless
environment. Logging checks cover reconnecting with logging already enabled,
USB unplug, and stopping logging with the first click after reconnecting.
Event checks distinguish packed signed temperatures from unsigned counts/status.
These do not access a physical controller.

Hardware verification on Apple Silicon macOS with an IAP15F2K61S2 BBS02 controller
covered firmware 1.5.99 flashing at 19200 baud, version/configuration reads,
configuration writes and read-back comparison in the portable app. After a full
power cycle, every configuration field and all 20 assist levels matched the saved
profile. Calibration, motor operation, and riding behavior have not been tested.
No firmware is flashed by building/running the app.
