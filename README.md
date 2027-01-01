# Football Save Editor

> Formerly **Madden Save Converter**.

Windows tools for Madden/football save workflows, including bidirectional roster conversion between **Madden 26** and **Madden 27**, **Franchise Studio** (franchise save editing) targeting supported Madden/CFB titles, and **EXPORT ERA MANIFEST** (generates an `.era-manifest.json` bundle for the Era Generator FAE plugin).

## Download / Run

- **Users:** Download the latest release from GitHub and run the self-contained `FootballSaveEditor.exe` (no separate .NET runtime install required for release builds).
- **Platform:** Windows x64.

## Usage

### GUI
Launch `FootballSaveEditor.exe` and follow the prompts to select source/destination roster files.

In **Franchise Studio**, pick or open a franchise/roster save and click **EXPORT ERA MANIFEST** to write `<save>.era-manifest.json` next to the save for use with Era Generator in Football Asset Editor.

### CLI
```text
FootballSaveEditor.exe --convert <source> <destination>
```

### Node.js scripts (development)
Some conversion utilities are available as scripts in this repo (dependencies may be required):

```powershell
npm install
node convert_m26_to_m27.js <m26 roster> <output path>
node convert_m27_to_m26.js <m27 roster> <m26 template> <output path>
```

## Troubleshooting

- **Roster crashes in-game:** After loading the converted roster, open the in-game roster editor, go to **Depth Charts**, and **Auto-Reorder** depth charts for all teams.
- **Backups:** Always keep copies of original roster/franchise files before converting or editing.

## Notes

- Game-readable roster files must use the expected naming convention (e.g. `ROSTER-NAME` with a single hyphen).
- Supported roster files use the expected FBCHUNKS format/size.

## Development

See [DEV_NOTES.md](DEV_NOTES.md) for build instructions, project structure, and release guidance.

### Build from source

```powershell
dotnet restore
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publish
```
