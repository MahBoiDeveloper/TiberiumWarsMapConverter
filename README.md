# TiberiumWarsMapConverter

TwMapConverter exports Command & Conquer 3: Tiberium Wars missions to editable JSON and rebuilds the map and its compiled resources.

## Convert a mission folder

Use an explicit command for each step. Export creates one editable JSON file for the whole mission. Import reads that file and rebuilds the mission in the specified folder.

```text
TwMapConverter.exe export <mission-folder> [file.json]
TwMapConverter.exe import <mission-folder> <file.json>
```

By default, export uses the folder name and writes `<folder-name>.json` in the current working directory. Relative paths in both commands start from that directory. Quote paths containing spaces.

```powershell
.\TwMapConverter.exe export ".\Purple Revolution"
# Edit "Purple Revolution.json", then import the changes.
.\TwMapConverter.exe import ".\Purple Revolution" ".\Purple Revolution.json"
```

**Import replaces matching map and resource files.** To keep the originals, import into a new folder. You can also specify a custom JSON path when exporting.

```powershell
.\TwMapConverter.exe export ".\Purple Revolution" .\exports\mission.json
.\TwMapConverter.exe import .\rebuilt .\exports\mission.json
```

- Export reads only the immediate files in the mission folder. It refuses to overwrite an existing JSON file.
- The JSON contains two objects keyed by the original filenames. `maps` holds each `.map` document and `bins` holds each `.bin` bundle. Either object can be empty. Keep the filenames and the `format` and `version` fields intact.
- Import creates the destination folder if needed. It reads only the named JSON and leaves unrelated files untouched. A new folder will contain only the reconstructed maps and resource bundles.
- Older releases wrote separate `.map.json` and `.bin.json` files. Export the original mission folder again to use the combined format.

## Windows x64 builds

Open a successful [Build workflow run](https://github.com/MahBoiDeveloper/TiberiumWarsMapConverter/actions/workflows/build.yml) and download `TwMapConverter-win-x64.zip` from **Artifacts**. Extract the archive and run `.\TwMapConverter.exe --help` in PowerShell. The executable includes the .NET runtime.

GitHub Actions builds and tests the solution on pushes to `main`, pull requests, and manual runs. Pushing a version tag such as `v1.2.3` also triggers a build and attaches the tested archive to a draft GitHub release.

## Build and run

Install the .NET 10 SDK to build from source. The repository's `global.json` selects the latest installed 10.0 SDK even when newer major versions are present. The project has no external package dependencies. Run these PowerShell commands from the repository root.

```powershell
dotnet build -c Release
$tool = '.\src\TwMapConverter\bin\Release\net10.0\TwMapConverter.exe'

& $tool export .\mission
& $tool import .\rebuilt .\mission.json
```

The converter writes UTF-8 JSON. Export decodes single-byte strings using Windows-1252. Import reads the encoding from the `codePage` field of each map or resource bundle.

## Map format

The converter supports uncompressed `CkMp` maps and `EAR` maps compressed with RefPack. The decompressed size limit is 256 MiB.

The `chunks` array contains parsed data for `WorldInfo`, `SidesList`, `Teams`, and `PlayerScriptsList`, including nested scripts. The converter reads all other chunks and the name table from the original map, stored as Base64 in `sourceMap`. Keep this field intact and preserve the order and versions of the top-level chunks. The JSON file alone is enough to rebuild the map.

The converter rebuilds the uncompressed data and compares it with the original. For compressed maps, it reuses the original compressed stream when the data matches, producing an exact byte-for-byte copy. It recompresses the map only when the data changes.

## BIN format

Each BIN bundle requires a `.bin`, `.manifest`, `.relo` and `.imp` file with the same base name and stream ID. If a folder contains a bundle, the converter skips extra `.bin` files without a matching manifest and prints a warning. Import rebuilds all four files from the JSON.

The converter reads version 5 Tiberium Wars manifests. Each entry in `assets` includes the asset name, source path, byte offset and size. Edit the values under `fields` to change existing text references.

| Asset type | Editable fields when present |
| --- | --- |
| `GameObject` | `displayName`, `description`, `typeDescription` |
| `MissionObjectiveList` | `objectives[0].script`, `objectives[0].description` and subsequent objectives |
| `SpecialPowerTemplate` | `displayName`, `description` |

For example, the build-button title for `GameObject:AlienSporePod` in Purple Revolution comes from `fields.displayName` under `bins["map.bin"].assets`. To localize it, replace `Psychic Sensor` with a dedicated key such as `NAME:RDS:PR:PsychicSensor` and define that key in `map.str`. The scripted caption uses a separate key in the `maps` section.

Keep the asset order, metadata and `source` block intact. The four original streams are embedded as Base64, so JSON files can be large. The converter preserves opaque data and updates offsets, lengths, relocations and import locations when strings change size. It does not edit `map.str`, XML or external `.cdata` files.

## Tests

Run the same self-tests as GitHub Actions without any game files.

```powershell
dotnet run --project src/TwMapConverter.Tests -c Release -- --self-test
```

For byte-for-byte verification with real maps, replace `2.0` with the directory containing your `.map` files.

```powershell
dotnet run --project src/TwMapConverter.Tests -c Release -- 2.0
```

The test scans the specified directory and its subdirectories for `.map` files. It compares each file with the result of a `.map` → `.json` → `.map` round trip. If the files differ, the test reports the file path and the offset of the first differing byte.

On a second pass, the test zeroes out the parsed chunks in a copy of the decompressed map, rebuilds them from JSON, and compares the result with the original decompressed data. The source files remain unchanged.

The test also checks the four files of every `map.bin` bundle in that directory tree after a JSON round trip.
