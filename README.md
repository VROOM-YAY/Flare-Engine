# Flare Engine

A memory scanner and editor for Windows games, with **Insight**: it watches values and predicts what
they are — player HP, currency, ammo, speed, position, timers, damage, enemy HP — from how they
behave.

## What it looks like

Flare Engine is a black window laid out like a classic memory scanner:

- A **process bar** at the top showing the game it is attached to.
- **Scan controls** on the right: value type, the value you can see in the game, and the scan modes
  (First Scan, Next Scan, Unknown initial value, increased, decreased, changed, unchanged, between).
- A **results list** on the left with the addresses and values that matched.
- A **bottom half** with two tabs: **ADDRESS LIST** (the values you are keeping, editable and
  freezable) and **INSIGHT** (the behaviour tracker).
- Drag the bar above the bottom half to resize it, and drag rows to reorder them.

## Features

- Exact, unknown-initial-value and comparative scans
- Value types: Byte, 2, 4 and 8 Bytes, Float and Double
- Address list with editing and **Freeze**
- **Insight** behaviour prediction from expected range, idle filtering and hotkey marks
- Results kept on disk instead of RAM, so large scans do not exhaust memory
- Low-priority scan threads that use at most half the cores

## Scanning

1. **Select process**, type the value you see in the game, then **First Scan**.
2. Change the value in the game, then **Next Scan**.
3. Don't know the number? Use **Unknown initial value**, then narrow with increased / decreased /
   changed.
4. Double-click a result to put it in the address list. Edit it there, or tick **Freeze**.

A float typed as `100` matches 99.5 to 100.5; `1.25` matches 1.245 to 1.255.

## Insight

Open the **INSIGHT** tab with a result list (up to 100,000 values), press **Start tracking**, then
play. Behaviour alone only gives an unconfirmed guess; three things make it accurate:

- **Expected range.** Type the lowest and highest the value can be in this game (0 to 5 for five
  hearts, 0 to 100 for 100 HP). Anything that leaves the range is dropped.
- **Idle** (`Ctrl+Alt+5`). Turn it on while nothing is happening; whatever still changes is
  background noise and is filtered out.
- **Marks.** Press a hotkey when something happens:

| Hotkey | Mark | Finds |
| --- | --- | --- |
| `Ctrl+Alt+1` | I took damage | Player HP |
| `Ctrl+Alt+2` | I dealt damage | Damage dealt, enemy HP |
| `Ctrl+Alt+3` | Money changed | Currency / score |
| `Ctrl+Alt+4` | Moving on / off | Speed, position |
| `Ctrl+Alt+5` | Idle on / off | Filters background noise |

A mark counts only if the value changes at marks more often than chance explains.

What it cannot do: a value that never changes while tracked (a fixed damage or max-speed stat) has
no behaviour to read. Find those with a normal scan.

## Install

Windows only (64-bit). Requires Windows 10 or 11 with .NET Framework 4.8 (already included).

```powershell
git clone https://github.com/VROOM-YAY/Flare-Engine.git
cd Flare-Engine
.\build.ps1
```

`build.ps1` produces `bin\FlareEngine.exe` and the self-contained installer
`dist\Flare Engine Setup.exe`. Install it with:

```powershell
.\"dist\Flare Engine Setup.exe"
```

The installer is per-user and does not need administrator rights. It adds shortcuts and an entry in
Windows *Settings → Apps*, and puts `Uninstall Flare Engine.exe` next to `Flare Engine.exe`.

Or run the portable build directly:

```powershell
.\bin\FlareEngine.exe
```

## Run from source

```powershell
.\build.ps1
.\bin\FlareEngine.exe
```

`update.bat` does the same build in one double-click.

## Test

```powershell
.\build.ps1 -Test
```

This runs the end-to-end self-test against `bin\Target.exe`, a small stand-in game.

## Limits

- 64-bit Windows only.
- Games protected by anti-cheat will refuse to be opened. Using a tool like this in online games gets
  accounts banned — use it on single-player games.
- No pointer scanner, debugger, disassembler, speedhack or scripting.

## Licence

Flare Engine is not yet licensed. Choose a licence before distributing it.
