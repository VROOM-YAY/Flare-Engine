# Flare Engine

A memory scanner and editor for Windows games, with **Insight**: it watches values and predicts
what they are (player HP, currency, ammo, speed, position, timers, damage, enemy HP) from how they behave.

Run `bin\FlareEngine.exe`, or install it with `dist\Flare Engine Setup.exe` (per-user, no administrator rights;
it adds shortcuts and an entry in Windows Settings > Apps, and puts `Uninstall Flare Engine.exe` next to `Flare Engine.exe`).
Rebuild everything with `build.ps1` (uses the C# compiler that ships with Windows);
`build.ps1 -Test` also runs the end-to-end self-test against `bin\Target.exe`, a small stand-in game.

## Scanning

1. **Select process**, type the value you see in game, **First Scan**.
2. Change the value in game, then **Next Scan** (exact, increased, decreased, changed, unchanged, increased/decreased by, between).
3. Don't know the number? Use **Unknown initial value**, then narrow with increased / decreased / changed.
4. Double-click a result to put it in the address list. There you can edit it or tick **Freeze**.

The window is laid out like Cheat Engine: results left, scan controls right, address list underneath.
Drag the bar above the address list to resize it, and drag rows in the list to reorder them.

Value types: Byte, 2, 4 and 8 Bytes, Float, Double. A float typed as `100` matches 99.5 to 100.5; `1.25` matches 1.245 to 1.255.

## Insight

Open the **INSIGHT** tab with a result list (up to 100,000 values) and press **Start tracking**, then play.
Behaviour alone only gives an unconfirmed guess (about 40 to 60%). Three things make it accurate:

- **Expected range.** Type the lowest and highest the value can be in this game (0 to 5 for five hearts,
  0 to 100 for 100 HP). Anything that ever leaves the range is dropped, and a value that tops out exactly
  at your maximum scores higher. Nothing else in the scoring depends on how big the numbers are.
- **Idle** (Ctrl+Alt+5). Turn it on while nothing is happening: stand still at full health, spend nothing.
  Whatever still changes is background noise and is filtered out. Values that change in bulk together
  with many others are scored down the same way.
- **Marks.** Press a hotkey when something happens. One mark already counts; three make it solid:

| Hotkey | Mark | Finds |
| --- | --- | --- |
| Ctrl+Alt+1 | I took damage | Player HP |
| Ctrl+Alt+2 | I dealt damage | Damage dealt, enemy HP |
| Ctrl+Alt+3 | Money changed | Currency / score |
| Ctrl+Alt+4 | Moving on / off | Speed, position |
| Ctrl+Alt+5 | Idle on / off | Filters background noise |

A mark counts only if the value changes at marks more often than chance explains, so a value that
changes all the time does not score just for being busy.

What it cannot do: a value that never changes while tracked (a fixed damage or max-speed stat) has no
behaviour to read. Find those with a normal scan.

## Footprint

- Scan results are kept on disk (temp folder), not in RAM. An unknown-initial-value scan needs as much temp disk as the game's writable memory.
- Scan threads run below normal priority and use at most half the cores (max 4).
- Insight samples 20 times a second and only does work for values that changed. Its sample rate drops automatically so sampling never exceeds about 8% of one core.

## Limits

- 64-bit Windows. Games protected by anti-cheat will refuse to be opened, and using a tool like this in online games gets accounts banned. Use it on single-player games.
- No pointer scanner, debugger, disassembler, speedhack or scripting.
