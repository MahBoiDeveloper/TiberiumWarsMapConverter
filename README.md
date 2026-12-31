# TiberiumWarsMapConverter

TwMapConverter is a command-line tool that converts Command & Conquer 3: Tiberium Wars maps between `.map` and `.json`.

## Windows x64 builds

Open a successful [Build workflow run](https://github.com/MahBoiDeveloper/TiberiumWarsMapConverter/actions/workflows/build.yml) and download `TwMapConverter-win-x64.zip` from **Artifacts**. Extract the archive and run `.\TwMapConverter.exe --help` in PowerShell. The executable includes the .NET runtime.

GitHub Actions builds and tests the solution on pushes to `main`, pull requests, and manual runs. Pushing a version tag such as `v1.2.3` also triggers a build and attaches the tested archive to a draft GitHub release.

## Build and run

Building from source requires .NET SDK 10 or later with support for `net10.0`. The project has no external package dependencies. Run these PowerShell commands from the repository root.

```powershell
dotnet build TwMapConverter.slnx -c Release
$tool = '.\src\TwMapConverter\bin\Release\net10.0\TwMapConverter.exe'

& $tool .\mission.map .\mission.json
& $tool .\mission.json .\output\mission.map
```

The input file extension determines the conversion direction. You can also specify paths with `-in mission.map -out mission.json`. If you omit the output path, the converter uses the same directory and file name with the new extension. Use `--force` to overwrite an existing file.

The converter writes JSON as UTF-8. By default, it decodes single-byte strings in the map using Windows-1252. To select a different encoding on export, use `--code-page 1251` or `--code-page 65001`. When rebuilding a map, the converter reads the encoding from the `codePage` field in the JSON file.

## Map format

The converter supports uncompressed `CkMp` maps and `EAR` maps compressed with RefPack. The decompressed size limit is 256 MiB.

The `chunks` array contains parsed data for `WorldInfo`, `SidesList`, `Teams`, and `PlayerScriptsList`, including nested scripts. The converter reads all other chunks and the name table from the original map, stored as Base64 in `sourceMap`. Keep this field intact and preserve the order and versions of the top-level chunks. The JSON file alone is enough to rebuild the map.

The converter rebuilds the uncompressed data and compares it with the original. For compressed maps, it reuses the original compressed stream when the data matches, producing an exact byte-for-byte copy. It recompresses the map only when the data changes.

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
