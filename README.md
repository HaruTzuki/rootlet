# Rootlet

A small Windows overlay that shows, live, how many upgrade materials you **own** versus how many a
chosen character **needs** (for example `74/165`), for ascension and talents.

| App | Overlay in game |
|---|---|
| ![Rootlet window](docs/app.png) | ![Rootlet overlay over the game](docs/overlay.png) |

## Install and use

1. Download `Rootlet-win-Setup.exe` from the [latest release](https://github.com/HaruTzuki/rootlet/releases/latest) and run it
   (or use `Rootlet-win-Portable.zip`, no install needed). No .NET install is required.
   Windows SmartScreen may warn about an unknown publisher (the app is not code-signed): **More info -> Run anyway**.
2. Start Rootlet **before** the game logs in. It asks for administrator rights (UAC): this is needed to read the network traffic.
3. Run the game **windowed or borderless**, and log in. The numbers appear after login.
4. Pick a character and the ascension/talent goals. Toggle the overlay with `Ctrl+Shift+O`; "Move overlay" lets you drag it.

Updates are automatic: the app downloads new versions in the background and applies them when you close it, and it refreshes
`rootlet.db` (the material costs) at every start. If nothing shows after a game patch, the packet decoder may need a new release; check the
[issues](https://github.com/HaruTzuki/rootlet/issues).

## What it does

- Pick a character (the box is also a search), choose "from → to" for the ascension phase and the three talents.
- Shows owned / needed for every material, with a progress bar and rarity colour. Green means you have enough.
- For characters you own, the current level and ascension are read from the game and the ascension goal starts from there.
- Counts update **live** while you play (pick up a flower, the number changes).
- Optional click-through overlay on top of the game, toggled with a global hotkey (default `Ctrl+Shift+O`, changeable in Settings).
  The overlay only appears while the game is running.
- Remembers your last character, goals and overlay position.

### Artifacts

- **Rules:** open **Artifacts** in the sidebar and describe the artifact you want: set, slot, main stat, and the substats you care about
  ("at least 3 of these 4"), plus a minimum star rating. Only possible choices are offered (a Flower is always HP, a main stat is never
  also a substat).
- **Your inventory:** the window lists every artifact you own that matches the selected rule. Green means it already fits, amber means it
  fits only if the hidden fourth substat of a fresh artifact turns out to be a wanted one.
- **Pop-up while you farm:** when a new drop matches a rule, a small click-through pop-up appears at the top of the screen (can be turned off).
- **Export for Genshin Optimizer:** the "Export" button writes a file in the GOOD format that you can import into
  [Genshin Optimizer](https://frzyc.github.io/genshin-optimizer/). It contains artifacts only (set, slot, level, stars, main stat, substats,
  the hidden substat, locked, and which character wears it). Sets that Genshin Optimizer does not know yet, and 1-2 star artifacts, are
  skipped and listed in the confirmation message.
- **Stays current in the session:** new drops, upgrades, artifacts consumed as enhancement fodder, lock changes and moving an artifact to
  another character are picked up while Rootlet runs. If Rootlet was not running during a change, the list is correct again at the next login.

## How it works

Rootlet never touches the game. It **passively reads the game's network traffic** (like a packet sniffer) and
decodes the inventory messages.

```
core/     Rust, small: captures + decodes packets, prints JSON lines to stdout
app/      C# WPF: starts the core, owns the UI and the overlay
builder/  C# console: builds rootlet.db (characters, items, costs) from public game data
tests/    xunit tests for the app logic
spike/    throwaway Python tools used to find the packet command ids
tools/    icon generator
```

The material costs live in a local SQLite file, `rootlet.db`, keyed by the same item ids the game sends,
so no name matching is needed.

## Requirements and limits

- Windows 10/11. Needs **administrator** rights (packet capture); the app asks for it (UAC) when it starts.
- The game must run **windowed or borderless**. Overlays cannot draw over exclusive fullscreen.
- **Start Rootlet before the game connects.** The encryption key is derived from the login handshake, so
  starting it afterwards shows nothing. If nothing appears, close the game completely, start Rootlet, then start the game again
  (returning to the title screen is not always enough).
- Packet command ids change with game patches, so after an update the core may need a fix (see `spike/`).
- Not supported yet: Travelers, mora, EXP books, weapons and character builds (the export has artifacts only). Talent levels are picked by hand (the game does not send them in the way we read).

## Build from source

Needs the .NET 10 SDK and Rust (stable, MSVC toolchain).

```powershell
# 1. the database (downloads public game data, writes rootlet.db)
cd builder; dotnet run -- ../rootlet.db

# 2. the packet core
cd ../core; cargo build --release

# 3. the app (copies rootlet.db and rootlet-core.exe next to itself if they exist)
cd ..; dotnet build app -c Release
```

Try the UI without the game and without admin: `Rootlet.App.exe --feed tests/sample-feed.jsonl` (Debug build).
Tests: `dotnet test tests` and `cargo test` in `core/`.

## Contributing

`main` is protected: changes go through a pull request that the owner reviews and approves. Please open an
issue first for anything bigger than a small fix. Use the issue templates.

## Disclaimer

Rootlet is a free, non-commercial hobby project. It is **unofficial**: it is not affiliated with, endorsed by or
approved by the game's publisher, and using third-party tools may go against the game's terms of service.
You use it at your own risk. Game names, items and artwork belong to their respective owners.

## Credits

- [konkers/irminsul](https://github.com/konkers/irminsul) and
  [konkers/auto-artifactarium](https://github.com/konkers/auto-artifactarium) (MIT, © Erik Gilling): packet capture
  and decoding library, and the key file `core/keys/gi.json`.
- Material and cost data: Dimbreath's public data repository, read by `builder/`.

## License

[MIT](LICENSE). The third-party parts keep their own licenses (see Credits).

Made by [HaruTzuki](https://github.com/HaruTzuki).
