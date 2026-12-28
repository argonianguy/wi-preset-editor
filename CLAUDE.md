# WI Preset Editor

Desktop editor for **Wicked Island** character presets, plus the exporter that gets the 3D model out of the user's own
copy of the game. The game is Steam app 1943730, Unreal Engine 5.8.4, run through Proton on Linux. Setup and usage are
in `README.md`; this file is for working on the code.

## Rules

- **Never commit or share game assets**: `models/`, `*.usmap`, textures, the LUT. The app binary contains none either.
- This repository is public: no personal paths, names or machine-specific settings.
- The editor is a desktop app: no browser version, no local server, no CDN.
- Saving goes straight into the game's own folder. Don't overwrite existing presets in tests.

## Layout

- `app/`: the editor (Tauri 2)
  - `ui/index.html`: the whole page. three.js r160 is bundled in `ui/vendor/`.
  - `src/main.rs`: native side (config, dialogs, file access, the `wifs` protocol)
  - `install.sh`: builds and installs `~/.local/bin/wi-preset-editor` with an icon and menu entry; `--no-build` only reinstalls
- `tools/wi-export/`: the exporter (.NET 10, CUE4Parse from NuGet). `build-natives.sh` builds the ACL library that reads compressed animation clips.
- `tools/AutoDumpUSMAP/`: UE4SS mod that writes the mappings
- `tools/build-data.py`: refreshes the morph-name catalog and the "New" template embedded in `index.html` from preset JSONs; rebuild the app afterwards
- `tools/.cache/` (ignored): `WickedIsland.usmap`, Oodle, `CUE4Parse-Natives.so`
- `tools/package.sh`: the download for users, `dist/wi-preset-editor-<version>-linux-x64.tar.gz` (ignored). `tools/licenses.py` collects the licenses for it. In the package, the mappings, Oodle and `models/` are next to the editor (`CacheDir`, `ModelsDir` in `Game.cs`).
- `.github/workflows/linux.yml`: runs `package.sh` for version tags, or by hand on any branch (Actions > Linux build > Run workflow), e.g. after changing dependencies or the packaging. It builds in an Ubuntu 22.04 container, so that the programs also run on older systems (glibc).
- `models/` (ignored): export output. `all` deletes and rewrites `tex/`, `hair/` and `clothes/`.

## Commands

```bash
app/install.sh                                # ~40 s
tools/wi-export/build-natives.sh
cd tools/wi-export && dotnet build
dotnet bin/Debug/net10.0/wi-export.dll all    # body, textures, 41 hairstyles, clothes, animation, catalog.json (~10 s)
```

If `dotnet` isn't on PATH, try `~/.dotnet/dotnet`. The build scripts use a distrobox named `wi-build` if there is one,
otherwise the host.

Other exporter commands:

- `body [--all-morphs] [--list]`, `pose`: export only that part
- `dump <asset>`: exports as JSON. Also reads levels (`.umap`); `WI_SCRIPT=1` adds blueprint bytecode.
- `meshinfo <mesh>`, `animinfo <asset>`, `refs <text> [folder]`, `namescan <text> [folder]`, `names <asset>`, `ls <folder>`, `tex <texture> [out dir]`: inspection
- `--game <folder>`: when the game isn't found through Steam's library list (`Game.cs`)

Release: raise the version in `app/Cargo.toml` and `app/tauri.conf.json` (and `Cargo.lock`), merge, then push a tag such as
`v0.2.0`. The workflow makes a draft release, to be published on GitHub.

Not tested: Windows, and a build without `wi-build`.

## Editor

- **File access:** `main.rs` checks every access against the two configured folders and files picked in a dialog. It writes only `.json`, atomically (tmp + rename). `wifs://localhost/<percent-encoded path>` serves model files and presets.
- **Config:** `~/.config/wi-preset-editor/config.json` (models folder, presets folder). The presets dialog suggests the game's `Saved` folder.
- **Presets:** the open file is tracked by full path (`S.path`). The list is polled every 1.5 s; an open preset that changes on disk reloads unless it has unsaved edits.
- **Undo** (`H`, `noteEdit`, `stepHistory`): whole documents as JSON. Every edit must call `setDirty()`; that's what records the step. While "saved version" is held, `S.doc` is the saved document, so nothing may edit or save then (`comparing`).
- **Outdated export:** `catalog.gameBuild` is the Steam build it was exported from; `game_build` in `main.rs` reads the installed one. If they differ, a notice shows (once per build, if dismissed).
- **Morphs:** only `longTermMorphs` (the saved design) is edited and previewed. `currentMorphs` is a live snapshot: kept as it is, visible only in Raw JSON.
- **Older presets** have `eyeColorLeftIndex` / `eyeColorRightIndex` and lack `eyeColorIndex` and the eye glow. `lookFields` hides the former (and `tattooOpacity`, which the game doesn't use either) and always lists the latter; they're written only once changed.
- **WebKitGTK:** native selects ignore page colours, so `select` uses `appearance: none`. Confirmations use the dialog plugin's `ask`, not `confirm()`.
- **Blending:** sparse morph targets are blended on the CPU (`takeSparseMorphs`, `blendGroup`). GLTFLoader would expand them into about 300 MB of dense arrays.
- **Skinning:** on the GPU by shader injection (`injectSkinning`, `setupSkinning`), chained with the materials' own `onBeforeCompile`; the shadow pass uses the same injection. The GLB itself is unskinned. Hair follows the `head` bone (`applyHairPose`).

### Pose and animation

Buttons Animated (default), Still (frame 0) and A-pose (bind pose). It reproduces the character-creation screen
(`BP_MenuCharacter` → `ABP_MenuChar`): random idles with 0.2 s blends, then additive blinks, then additive breathing.
Eye look-at and physics are left out.

- `Pose.cs` writes `<body>_skin.bin` and `catalog.skin`; `Anim.cs` writes `<body>_anim.bin` and `skin.anim`, with clips and chances read from the blueprint. It checks frame 0 against the static pose.
- CUE4Parse returns additive clips already applied to the reference pose; `Anim.cs` takes the deltas back out. The editor applies them in mesh space, breathing included (its type is LocalSpaceBase, but the blueprint uses the mesh-space node).
- Without `CUE4Parse-Natives.so` the export skips the animation.
- Curve morphs (blinks, `Ribcage Size`) are added on top of the preset's values. Whether the game overrides instead isn't checked.

### Clothes

Button Clothes (on by default, like the game's): shows or hides `Cloth_Bra` and `Cloth_Loin`, the meshes on `Torso` and `Legs` of
`BP_MenuCharacter`. The game's `OnToggleClothes` does the same and sets no skin masks.

- `catalog.clothes`: per piece a GLB with the morphs that are also exported for the body, and `_skin.bin` with the body's bone numbers.
  In the editor its morphs join `modelMorphIndex` under the body's names, so presets and curve morphs reach it (`loadClothes`).
- The cut-out is in the alpha of the `AORM` texture (AO, roughness, metal). three.js overwrites a shadow material's `map` and
  `alphaTest`, so `clothShadowMaterial` has its own uniform.
- Without `catalog.clothes` (older exports) the button is greyed out.

### Light

Buttons Game light (default) and Studio. Game light uses the values of `/Game/Levels/MainMenu2`: `BP_3PointLight`, sky
light, and the post-process film curve, grading and LUT (`wiFilm`, `catalog.menuLut`). Sources are in the code comments.

- `GAME_EXPOSURE` is a guess, not yet calibrated: the game uses auto exposure.
- Left out: sun, bloom (except around glowing eyes and tattoos), depth of field, subsurface scattering.
- Hair has its own depth material so that shadows respect the cut-out.

### Tattoos and glow

- **Tattoos** (`updateTattoos`, `drawTattoos`): each `tattooData` entry is drawn into a 1024² mask per body part, as `TattooComponent` does. Texture UV = `0.5 + R(rotation * 2π) * (uv + texturePanning - 0.5) / scale`; only the texture's alpha is used, times `opacity`.
- **Skin:** `mix(base, tattooColor, mask)` below lipstick and makeup, plus emission `tattooColor * tattooEmissive * mask`. The entries' own `color` / `emissiveness` and `tattooOpacity` aren't used by the game's shader.
- **Scale and rotation** work around the texture's centre. About two thirds of the built-in tattoos are drawn elsewhere in their texture, so scaling also moves them, in the game too.
- **Names:** `tattoName`, or the last part of `texture` in old presets. Built-in ones: `Static Project Tattoos` in `BP_GameInstance` (`catalog.tattoos`). Custom ones: `Tattoo_<name>.png` in the presets folder.
- **Eyes:** emission `eyeEmissiveColor * eyeEmissiveStrength * EmissiveMask` (`glowMask` in the catalog). The game's slider goes up to 500.
- **Halo** (`renderGlow`): only when something glows, the model is drawn again with only its emission, blurred like Unreal's bloom and laid over the picture. The blur sizes are Unreal's defaults from memory, not checked against the game.
- The formulas come from the game's compiled shaders (`ShaderArchive-*.ushaderbytecode`, DXIL, disassembled with `llvm-dis`); cooked materials contain no graph.

## Game facts

- **Presets:** in `compatdata/1943730/pfx/drive_c/users/steamuser/AppData/Local/WickedIsland/Saved` (Windows: `%LOCALAPPDATA%\WickedIsland\Saved`), next to the save games. At startup the game copies every `*.json` from its install folder's `WickedIsland/` there if missing.
- **Assets:** IoStore, Oodle-compressed, not encrypted, unversioned properties: reading them needs a matching `.usmap`. An outdated one can fail quietly (blueprints still dump, but the body mesh comes out empty). Re-dump after game updates and check `GAME_UE5_8` in `Game.cs`.
- **Body mesh:** `/Game/_Game/Models/Character/BaseFemale/UE5/SM_BaseFemale_UE5_Optimized`, 347 morphs (names from Daz Genesis 8), 152 of them exported.
- **Hair transform:** `hairTransform` (newest presets) applies before `HairPosition`, in the hair mesh's space: X sideways, Y forward, Z up, cm. The game's menu sets position and X/Y scale, with rotation 0 and Z scale 1. `catalog.hair[].place` is the placement baked into the vertices, which `hairAdjustment` needs.
- **Preset index tables:** in the CDO of `/Game/Blueprints/Components/CustomizationComponent`:
  - `HairStyles[41]` ← `hairTypeIndex`
  - `Face/Torso/Arm/Leg Textures` and `Normals[6]` ← `skinTextureIndex`
  - `EyeTexture[8]` ← `eyeColorIndex` (`catalog.eyeTextures`): one texture for both eyes, replaces the eye material's `ScleraBaseColor`
  - `EyeColor[10]`: iris materials for separate eye slots (`Eye_L`) that this mesh doesn't have. The editor doesn't use them (`eyeColors` / `eyeIris` in the catalog), and the game doesn't read a preset's `eyeColorLeftIndex` / `eyeColorRightIndex`.
  - `MakeupMasks[32]` ← `makeupMaskIndex` (0 = none). Colour: `makeupCOlor` (the game's spelling), alpha = strength.
  - `PubicHairMasks[14]` ← `pubicHairIndex` (0 = none), in torso UV space
- **Morph labels:** `Morph Names` (`catalog.morphLabels`) maps morphs to slider labels. Presets sometimes use the label as the key, so both are resolved. Apply in preset order; a later key overwrites an earlier one. A few keys in the game's presets resolve to nothing in the game either.
- **Hair colour:** `Root` texture is 0 at the scalp, 1 at the tip: `diffuse * mix(root, tip, Root ^ TipPower)`.
- **Skin tint:** the preset's `skinTint` is the material's `Base Color`; the default leaves the textures unchanged.
- **Lipstick:** `lipStickColor` and `lipStickIntensity` apply over the face material's fixed lips mask, below the makeup. The strength isn't limited in the shader (the game's slider goes up to 2), only the resulting colour.

## Gotchas

- Unreal → glTF: position `(x, z, y) / 100` **without** a winding flip; quaternion `(−x, −z, −y, w)`.
- Exported textures keep their game folder path: different packs reuse file names for different images.
- Hair meshes contain cloth-physics proxy sections flagged `bDisabled`; the exporter skips them. Don't go by material name: some proxies use the normal hair material.
- Hair is attached rigidly to the `head` socket: `vertex * HairPosition * bodyHeadCS`. Styles without a location in `HairPosition` use the component's default `(-166, 3, 0)`.
- Some hair textures carry their cut-out in the diffuse alpha (`diffuseAlpha`); these are exported as PNG.
- Unreal normal maps are DirectX-style: `normalScale (1, -1)`. Textures use `flipY = false`.
