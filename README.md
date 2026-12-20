# BatLedLights

**Beta.** Lights the RGB buttons on a RetroBat arcade cabinet: each game's own colours as you browse and play,
animations for the front end, the screen saver and game start.

It drives Ultimarc LED boards directly over USB, with no extra driver or DLL:

| Board | LEDs |
|---|---|
| I-PAC Ultimate I/O | 96 (32 RGB buttons) |
| PacLED64 | 64 |
| Nano-LED | 60 |

Settings are kept in a few simple files, and a setup window makes them for you.

## Getting started

Download `BatLedLights.exe` and `BatLedLightsSetup.exe` from the latest release and keep them in the same folder.
Open **BatLedLightsSetup.exe** (or double-click BatLedLights.exe, which opens it) to:

- **Cabinet**: say how many players, buttons, Start and Coin buttons, lit joysticks, lit trackballs and menu
  buttons you have, then let the wiring wizard go through the board port by port to find which is which.
- **Games**: pick a system and a game, then paint its buttons. Each system has a default for games without
  colours of their own. **Import MAME colours** copies the original cabinet colours for MAME games from a Colors.ini
  you already have (it comes with LEDBlinky); the file is read where it is and isn't part of BatLedLights.
- **Animations**: start from a ready-made effect (Random colours, Confetti, Rainbow, Rainbow wave, Wave, Breathing,
  Chase, Scanner, Sparkle, Fire, Police, Press Start, Colour flash) built for your buttons, or make your own frame by frame, and play them
  in the window or on the cabinet.
- **When things happen**: choose what plays when RetroBat opens, in the menus, when a game starts and so on, and
  how browsing behaves.
- **Colours**: add your own named colours.
- **Settings**: where RetroBat is, **Connect to RetroBat** (adds the scripts that tell the lights what's
  happening, and offers to switch off old LEDBlinky scripts), the tray icon and update checks.

Everything saves as you go, and the lights pick up changes straight away.

## How it runs

`BatLedLights.exe` has no window, just an icon by the clock while it runs (right-click it to open the setup window,
turn the lights off or quit). The first call starts it in the background, where it keeps the boards open; every
later call passes its command to that copy and exits straight away, so lights change as fast as you scroll.

| Command | What it does |
|---|---|
| `frontend-start` / `frontend-quit` | RetroBat opened or closed |
| `system-selected <system>` | moved to a system |
| `game-selected <system> <game>` | landed on a game in a list: lights its buttons after a short delay |
| `game-start <system> <game>` / `game-stop` | a game launched or ended |
| `screensaver-start` / `screensaver-stop` | screen saver |
| `light <system> <game>` | show a game's colours now |
| `animation <name>` | play an animation |
| `set P1B1=Red P1B2=#00FF00` | light buttons by hand (the rest go off) |
| `off` / `quit` | lights off / stop running |
| `boards` | write the boards it can find to the log |

Add `--simulate` to try it without a board. The log is at `%LocalAppData%\BatLedLights\lights.log`.

## Settings

Kept in `%AppData%\BatLedLights` (or a `config` folder next to the exe, for a portable set-up). All JSON, and
comments are allowed.

**cabinet.json**: each button, its board and the ports for red, green and blue (or `white` for a one-colour LED).
Player buttons are named `P1B1`, `P1B2`... `P1START`, `P1COIN`, a lit joystick `P1JOY`, lit trackballs
`TRACKBALL` (or `TRACKBALL1` and `TRACKBALL2`); menu buttons any name you like.

```json
{
  "buttons": [
    { "name": "P1B1", "board": "UltimateIo", "boardId": 1, "red": 1, "green": 2, "blue": 3 },
    { "name": "EXIT", "board": "UltimateIo", "boardId": 1, "red": 91, "green": 92, "blue": 93 }
  ]
}
```

**systems/&lt;system&gt;.json**: colours for a RetroBat system's games. A game with none of its own uses the
system's `default`; a system with no file uses `systems/_all.json`. Buttons not listed are off.

```json
{
  "default": { "P1B1": "Yellow", "P1B2": "Green", "P1START": "White" },
  "games": {
    "smw": { "P1B1": "Red", "P1B2": "Blue", "P1START": "White" }
  }
}
```

Colours are names (Red, Orange, Sky...), `#RRGGBB`, or `r,g,b` from 0 to 255. Add your own names in
**colours.json**: `{ "Ryu Red": "#E00000" }`.

**animations/&lt;name&gt;.json**: frames shown in turn. `all` sets every button, `buttons` sets single ones, and
`"smooth": true` fades from each frame to the next instead of jumping.

```json
{
  "loop": true,
  "frames": [
    { "ms": 300, "all": "Blue" },
    { "ms": 300, "all": "Off", "buttons": { "P1START": "White", "P2START": "White" } }
  ]
}
```

**settings.json**: which animation plays when, browsing and brightness.

```json
{
  "animations": { "frontEndStart": "", "frontEnd": "", "gameSelected": "", "screenSaver": "",
                  "frontEndQuit": "", "gameStart": "", "gamePlaying": "" },
  "browse": { "lightGames": true, "delayMs": 150, "showForSeconds": 0 },
  "brightness": 100,
  "balance": { "red": 100, "green": 100, "blue": 100 }
}
```

## Building

.NET 8. `dotnet run --project BatLedLights.SelfTest` checks everything that can be checked without a board.
GitHub Actions builds `BatLedLights.exe` on every push and attaches it to releases.

How to talk to the boards was worked out from the MIT-licensed
[PacDriveSDK](https://github.com/benbaker76/PacDriveSDK); none of its code is included.

## Authors

Calum Roberts and Claude (Anthropic). See [CONTRIBUTORS.md](CONTRIBUTORS.md). Licensed under the GPL v3.
