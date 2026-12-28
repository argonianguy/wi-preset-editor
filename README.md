# WI Preset Editor

An unofficial desktop editor for **Wicked Island** character presets. Move the sliders, see the character change in
3D, and save straight into the game's preset folder.

![The editor with one of the game's presets open](screenshot.png)

- Body and face sliders, with the names the game uses
- Hairstyle, hair position and size, hair, skin and eye colours, makeup and lipstick
- Tattoos, including your own, and glowing eyes and tattoos
- The pose and idle animation of the game's character-creation screen (with pause), or a plain A-pose
- The clothes of that screen, to show or hide
- Undo and redo, and a quick look back at the saved version
- A raw JSON view for everything else

The 3D model isn't included: it belongs to the game's developer. You export it once from your own copy of the game
with the exporter in this repository, and the files stay on your computer.

> This is a fan project. It isn't made or endorsed by the developer of Wicked Island.

## What you need

- Wicked Island, installed through Steam
- Linux. This is where the editor is developed and tested, with the game running through Proton. Windows is untested:
  the editor's code should be portable, but there are no build instructions for it yet.
- About 300 MB of disk space
- WebKitGTK 4.1. Most desktop distributions from 2022 or later have it or offer it (`webkit2gtk4.1` on Fedora,
  `libwebkit2gtk-4.1-0` on Debian and Ubuntu, `webkit2gtk-4.1` on Arch).

## Setup

Download `wi-preset-editor-…-linux-x64.tar.gz` from the
[releases page](https://github.com/argonianguy/wi-preset-editor/releases) and unpack it where you want to keep it. Run
the commands below from that folder.

To build it yourself instead, see [Building from source](#building-from-source).

### 1. Get the game's mappings

The exporter needs a `.usmap` file, which describes the game's data format. You create it by running the game once
with [UE4SS](https://github.com/UE4SS-RE/RE-UE4SS).

1. Back up your saves and presets (see [Where presets are stored](#where-presets-are-stored)).
2. Download UE4SS. The game uses Unreal Engine 5.8, so you need a version that supports it. The
   [experimental build](https://github.com/UE4SS-RE/RE-UE4SS/releases/tag/experimental-latest) `v4.0.0-82` works.
3. Unpack it into `WickedIsland/Binaries/Win64` in the game's folder, so that `dwmapi.dll` and the `ue4ss` folder are
   next to the game's `.exe`.
4. Copy the folder `AutoDumpUSMAP` from the download into `ue4ss/Mods`, and add this line to
   `ue4ss/Mods/mods.txt`:

   ```
   AutoDumpUSMAP : 1
   ```

5. On Linux, set the game's launch options in Steam to:

   ```
   WINEDLLOVERRIDES="dwmapi=n,b" %command%
   ```

6. Start the game, wait about 30 seconds in the main menu, and quit. There is now a `.usmap` file in the `ue4ss`
   folder.
7. Copy it to the unpacked folder, next to `wi-preset-editor`, as `WickedIsland.usmap`. The name has to match.
8. Remove `dwmapi.dll` and the `ue4ss` folder from the game again, and clear the launch options.

### 2. Export the model

```bash
exporter/wi-export all
```

The exporter finds the game through Steam. If it can't, add `--game "/path/to/steamapps/common/Wicked Island"`. On
the first run it also downloads the Oodle library, which it needs to unpack the game's files.

The result is in `models`.

### 3. Install the editor

```bash
./install.sh
```

This installs the editor for your user only, as `~/.local/bin/wi-preset-editor`, and adds **WI Preset Editor** to the
app menu. You can also start `./wi-preset-editor` without installing it.

### 4. First start

The editor asks for two folders:

- **Models folder:** `models` from step 2
- **Presets folder:** the game's own folder, which the editor suggests if it finds it

You can change both later with **Folders…**.

## Using it

- Pick a preset on the left, or start with **New**.
- **Save** (Ctrl+S) overwrites the open preset. **Save as…** (Ctrl+Shift+S) makes a new one.
- **Open…** (Ctrl+O) opens a preset from any other folder.
- Drag in the 3D view to turn the character, and scroll to zoom. **Reset view** brings it back.

**Game light** approximates the light and colour grading of the game's character-creation screen; **Studio** is an even, bright light for judging shapes. Colours still differ somewhat from the game, and its jiggle physics aren't reproduced.

**Clothes** shows or hides the top and loincloth of the character-creation screen, as the button in the game does. They
aren't part of a preset: saving doesn't change what your character wears.

### Tattoos

Add and place tattoos at the bottom of the **Appearance** tab. All tattoos of a character share one colour and one glow
(**Tattoo Color**, **Tattoo Emissive**). A black tattoo can't glow.

To use your own, save it as `Tattoo_<name>.png` with a transparent background in the game's preset folder. Only the
transparency counts: the colour comes from the preset.

### Where presets are stored

- Linux: `steamapps/compatdata/1943730/pfx/drive_c/users/steamuser/AppData/Local/WickedIsland/Saved`, in the Steam
  library that holds the game
- Windows: `%LOCALAPPDATA%\WickedIsland\Saved`

Your saves are in the same folder. If Steam Cloud is on, it syncs the presets too. The game puts back its own `WI_…`
presets at startup if you delete them.

## After a game update

The model you exported keeps working. To pick up new content, repeat steps 1 and 2. If the game has moved to a newer
Unreal Engine version, the exporter may need an update first.

## Troubleshooting

| Problem | What to do |
|---|---|
| `missing …/WickedIsland.usmap` | Do step 1, and check the file's name and place. |
| `Wicked Island wasn't found in any Steam library` | Pass the folder with `--game`. |
| The export fails after a game update | The mappings are out of date: repeat step 1. |
| **Add tattoo** is greyed out | The model was exported with an older version. Export it again (step 2). |
| The **Clothes** button is greyed out | The model was exported with an older version. Export it again (step 2) and restart the editor. |
| There's no **Animated** button | The animation wasn't exported. If you built the exporter yourself, run `build-natives.sh`, then export again. |
| `The models folder needs a catalog.json` | Choose the `models` folder itself, after a finished export. |

## Please don't share the exported files

The `models` folder and the `.usmap` file come from the game. Keep them out of issues, pull requests
and releases. The repository's `.gitignore` already excludes them. Preset `.json` files contain only slider values and
colours.

## Building from source

You need git, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), [Rust](https://rustup.rs), a C++
compiler and the WebKitGTK 4.1 development files. On Fedora:

```bash
sudo dnf install git gcc-c++ cargo webkit2gtk4.1-devel openssl-devel librsvg2-devel
```

On other distributions, see [Tauri's list of packages](https://v2.tauri.app/start/prerequisites/#linux). On an immutable
system such as Bazzite or Silverblue, install those packages in a distrobox named `wi-build`: the build scripts use it
automatically. The .NET SDK goes on the host.

The setup is the same as above, except that:

- in step 1, the mod is in `tools/AutoDumpUSMAP`, and the mappings go to `tools/.cache/WickedIsland.usmap`
- in step 2, build and run the exporter like this:

  ```bash
  tools/wi-export/build-natives.sh
  cd tools/wi-export
  dotnet run -- all
  ```

  The first command builds a small library that reads the blinking and breathing animations. Without it the character
  still loads, but stands still.
- in step 3, `app/install.sh` builds the editor and installs it

`tools/package.sh` makes the package for the releases page.

## Built with

- [Tauri](https://tauri.app) (MIT or Apache-2.0)
- [three.js](https://threejs.org) (MIT, included in `app/ui/vendor`)
- [CUE4Parse](https://github.com/FabianFG/CUE4Parse) (Apache-2.0)
- [ACL](https://github.com/nfrechette/acl) (MIT)

## License

[MIT](LICENSE). This covers the code in this repository, not anything exported from the game.
