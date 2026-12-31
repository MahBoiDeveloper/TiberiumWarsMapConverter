# TiberiumWarsMapConverter

TwMapConverter exports Command & Conquer 3: Tiberium Wars missions to editable JSON and rebuilds the map and its compiled resources.

## Convert a mission folder

Both conversion directions require an input directory. The optional second path is the output directory. If omitted, the converter writes next to the inputs. It processes only the immediate files in the input directory and protects existing outputs unless you pass `--force`.

```powershell
.\TwMapConverter.exe ".\Purple Revolution"
.\TwMapConverter.exe ".\Purple Revolution" .\export
.\TwMapConverter.exe .\export .\rebuilt --from-json
.\TwMapConverter.exe .\rebuilt --validate
```

When a folder contains `.map` or `.bin` files, the default is export to JSON. In a folder with only converter JSON files, the default is import. Use `--from-json` to rebuild from a mixed folder, or `--to-json` to explicitly request export. Both directions accept the same filters.

| Selection | Mission files | JSON files |
| --- | --- | --- |
| Default or `--map --bin` | Both types present in the folder | Both sets of JSON files |
| `--map` | `mission.map` | `mission.map.json` |
| `--bin` | `map.bin`, `map.manifest`, `map.relo`, `map.imp` | `map.bin.json` |

With no filter, a directory containing only one type also works. An explicit filter requires that type to be present. The converter uses the suffixes `.map.json` and `.bin.json` to select files for import. Other JSON files are ignored. Rename older exports such as `mission.json` to `mission.map.json` before importing them.

A MAP file is self-contained. For BIN export, the manifest describes the assets and their sizes, the relocation table identifies local pointers, and the import table identifies external references. All four files must have the same base name and stream ID. If the directory contains a BIN bundle, any extra `.bin` without its own manifest is skipped with a warning.

```powershell
.\TwMapConverter.exe ".\Purple Revolution" .\export --to-json --map
.\TwMapConverter.exe ".\Purple Revolution" .\export --to-json --bin
.\TwMapConverter.exe .\export .\rebuilt --from-json --bin
```

Rebuilding a BIN writes all four files from the JSON alone. Keep the four files from the same build. The `--validate` command checks MAP round trips in memory and parses BIN bundles to verify their structure.

## Windows x64 builds

Open a successful [Build workflow run](https://github.com/MahBoiDeveloper/TiberiumWarsMapConverter/actions/workflows/build.yml) and download `TwMapConverter-win-x64.zip` from **Artifacts**. Extract the archive and run `.\TwMapConverter.exe --help` in PowerShell. The executable includes the .NET runtime.

GitHub Actions builds and tests the solution on pushes to `main`, pull requests, and manual runs. Pushing a version tag such as `v1.2.3` also triggers a build and attaches the tested archive to a draft GitHub release.

## Build and run

Building from source requires .NET SDK 10 or later with support for `net10.0`. The project has no external package dependencies. Run these PowerShell commands from the repository root.

```powershell
dotnet build TwMapConverter.slnx -c Release
$tool = '.\src\TwMapConverter\bin\Release\net10.0\TwMapConverter.exe'

& $tool -in .\mission -out .\export
& $tool -in .\export -out .\rebuilt --from-json
```

The converter writes JSON as UTF-8. By default, it decodes single-byte strings in the map using Windows-1252. To select a different encoding on export, use `--code-page 1251` or `--code-page 65001`. When rebuilding a map, the converter reads the encoding from the `codePage` field in the JSON file.

## Map format

The converter supports uncompressed `CkMp` maps and `EAR` maps compressed with RefPack. The decompressed size limit is 256 MiB.

The `chunks` array contains parsed data for `WorldInfo`, `SidesList`, `Teams`, and `PlayerScriptsList`, including nested scripts. The converter reads all other chunks and the name table from the original map, stored as Base64 in `sourceMap`. Keep this field intact and preserve the order and versions of the top-level chunks. The JSON file alone is enough to rebuild the map.

The converter rebuilds the uncompressed data and compares it with the original. For compressed maps, it reuses the original compressed stream when the data matches, producing an exact byte-for-byte copy. It recompresses the map only when the data changes.

## BIN format

The converter reads version 5 Tiberium Wars manifests. Each entry in `assets` includes the asset name, source path, byte offset and size. Edit the values under `fields` to change existing text references.

| Asset type | Editable fields when present |
| --- | --- |
| `GameObject` | `displayName`, `description`, `typeDescription` |
| `MissionObjectiveList` | `objectives[0].script`, `objectives[0].description` and subsequent objectives |
| `SpecialPowerTemplate` | `displayName`, `description` |

For example, the build-button title for `GameObject:AlienSporePod` in Purple Revolution comes from `fields.displayName` in `map.bin.json`. To localize it, replace `Psychic Sensor` with a dedicated key such as `NAME:RDS:PR:PsychicSensor` and define that key in `map.str`. The scripted caption uses a separate key in the MAP JSON.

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
