# Rootlet

A small Windows overlay that shows, live, how many upgrade materials you **own** versus how many a
chosen character **needs** (for example `74/165`), for ascension and talents.

| App | Overlay in game |
|---|---|
| ![Rootlet window](docs/app.png) | ![Rootlet overlay over the game](docs/overlay.png) |

## What it does

- Pick a character (the box is also a search), choose "from → to" for the ascension phase and the three talents.
- Shows owned / needed for every material, with a progress bar and rarity colour. Green means you have enough.
- For characters you own, the current level and ascension are read from the game and the ascension goal starts from there.
- Counts update **live** while you play (pick up a flower, the number changes).
- Optional click-through overlay on top of the game, toggled with a global hotkey (default `Ctrl+Shift+O`, changeable in Settings).
  The overlay only appears while the game is running.
- Remembers your last character, goals and overlay position.

## How it works

Rootlet never touches the game. It **passively reads the game's network traffic** (like a packet sniffer) and
decodes the inventory messages.

```
core/     Rust, small: captures + decodes packets, prints JSON lines to stdout
app/      C# WPF: starts the core, owns the UI and the overlay
builder/  C# console: builds rootlet.db (characters, items, costs) from public game data
tests/    xunit tests for the app logic
spike/    throwaway Python tool used to find the packet command ids
tools/    icon generator
```

The material costs live in a local SQLite file, `rootlet.db`, keyed by the same item ids the game sends,
so no name matching is needed.

## Requirements and limits

- Windows 10/11. Needs **administrator** rights (packet capture); the release build asks for it.
- The game must run **windowed or borderless**. Overlays cannot draw over exclusive fullscreen.
- **Start Rootlet before the game logs in.** The encryption key is derived from the login handshake, so
  starting it afterwards shows nothing until you return to the title screen and log in again.
- Packet command ids change with game patches, so after an update the core may need a fix (see `spike/`).
- Not supported yet: Travelers, mora, EXP books. Talent levels are picked by hand (the game does not send them in the way we read).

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
