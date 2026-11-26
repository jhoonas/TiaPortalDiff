# TiaPortalDiff

Compares two Siemens TIA Portal V18 projects and shows what changed: program blocks,
PLC data types, tag tables and the hardware configuration. It writes a report for people
(`report.html`) and a plain-text unified diff (`changes.diff`) that is easy to review or
process further.

TiaPortalDiff only reads projects: it opens them with TIA Portal Openness without the TIA
Portal user interface, exports them and always closes them without saving. It never goes
online and never downloads to a PLC.

Everything needed is in this repository. The exporter in `Export\` is a copy of
[TiaPortalExport](https://github.com/jhoonas/TiaPortalExport), which is also available on its
own, with a window for exporting a single project.

## Requirements

- Windows, TIA Portal V18 with Openness installed
- The user is a member of the local group "Siemens TIA Openness"
- .NET SDK (the tool targets .NET Framework 4.8, x64, as Openness V18 requires)

## Build

```
dotnet build -c Release
```

Output: `bin\Release\net48\TiaPortalDiff.exe`. `Siemens.Engineering.dll` is referenced from
the TIA Portal install folder and loaded from there at run time; it is not included in this
repository. If TIA Portal is not installed in `C:\Program Files\Siemens\Automation\Portal V18`,
change the `HintPath` in `TiaPortalDiff.csproj` and `ApiDir` in `Program.cs`.

The first time a new program connects to TIA Portal through Openness, TIA Portal may ask
you to allow access.

## Usage

```
TiaPortalDiff.exe                                     choose two projects in file dialogs and compare them
TiaPortalDiff.exe compare <project A> <project B> [report folder root]
TiaPortalDiff.exe export  <project> <output folder>
TiaPortalDiff.exe diff    <export folder A> <export folder B> <report folder>
```

A project is an `.ap18` file or a `.zap18` archive. Archives are retrieved into
`%TEMP%\TiaPortalExport` and removed afterwards. `compare` exports both projects in one TIA
Portal session into `<report folder root>\<A>_vs_<B>_<time>\A` and `\B`, then writes
`report.html` and `changes.diff` there and opens the report. A project must not be open in
the TIA Portal user interface at the same time. Starting TIA Portal without a user interface
takes a minute or two.

`export` only exports one project, for example as a baseline to compare against later.
`diff` compares two existing export folders, made by `export`, `compare` or TiaPortalExport,
without TIA Portal.

Without arguments, the file dialogs start in `Documents\Automation` (the default TIA Portal
project folder) and the report is written to `Documents\TiaPortalDiff`. With `compare`, you can
give another report folder as the last argument.

## Export layout

```
<out>\<PLC>\Blocks\<TIA folders>\Name.xml   + .scl / .awl / .db for SCL, STL and global DBs
<out>\<PLC>\Types\                          PLC data types (.xml + .udt)
<out>\<PLC>\Tags\                           tag tables (.xml)
<out>\Hardware.aml                          hardware configuration (AutomationML)
<out>\index.csv                             one line per exported object
```

Know-how protected blocks are listed but not exported or compared.

## How the comparison works

- Objects are matched by category and name, so an object in a moved or renamed folder is
  reported as moved. A renamed object shows up as removed and added.
- Data that changes on every export is ignored: document info, internal IDs, compile and
  modification dates, and in the AML file date/times, file names and GUIDs.
- SCL, STL, global DBs and PLC data types are compared as source text.
- LAD/FBD blocks are compared as XML, with changes labelled by network.
- Block interfaces in XML are shown as SCL-like declarations, one line per variable.
  `{...}` lists only settings that differ from the usual (non-retain, not a setpoint,
  accessible, visible and writable from HMI).
- Tag tables are compared one line per tag, sorted by name.

## Code

- `Program.cs`: command line, file dialogs
- `Compare.cs`: reads `index.csv`, normalizer, line diff, HTML and text report
- `Export\`: the exporter (all Siemens Openness calls), copied unchanged from TiaPortalExport;
  see `Export\README.md`

Tested with TIA Portal V18 and an S7-1500 project.

## License and disclaimer

MIT License, see [LICENSE](LICENSE).

This is an independent project, not affiliated with or endorsed by Siemens. TIA Portal and
SIMATIC are trademarks of Siemens AG. Use at your own risk: compare results are an aid for
review, not a replacement for checking changes in TIA Portal.
