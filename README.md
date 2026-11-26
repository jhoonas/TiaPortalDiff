# TiaPortalDiff

Compares two Siemens TIA Portal V18 projects and shows what changed: program blocks,
PLC data types, tag tables and the hardware configuration. It writes a report for people
(`report.html`) and a plain-text unified diff (`changes.diff`) that is easy to review or
process further.

The projects are exported with [TiaPortalExport](https://github.com/jhoonas/TiaPortalExport),
which only reads them: it opens each project without the TIA Portal user interface, exports
it and always closes it without saving. Nothing goes online or is downloaded to a PLC.

## Requirements

- For `compare`: `TiaPortalExport.exe` next to `TiaPortalDiff.exe` (or on the `PATH`), and
  everything TiaPortalExport needs: Windows, TIA Portal V18 with Openness, membership of the
  local group "Siemens TIA Openness".
- For `diff` (comparing existing exports): only Windows with .NET Framework 4.8.
- To build: .NET SDK.

## Build

```
dotnet build -c Release
```

Output: `bin\Release\net48\TiaPortalDiff.exe`. Build
[TiaPortalExport](https://github.com/jhoonas/TiaPortalExport) as well and put
`TiaPortalExport.exe` in the same folder.

## Usage

```
TiaPortalDiff.exe                                     choose two projects in file dialogs and compare them
TiaPortalDiff.exe compare <project A> <project B> [report folder root]
TiaPortalDiff.exe diff    <export folder A> <export folder B> <report folder>
```

A project is an `.ap18` file or a `.zap18` archive. `compare` exports both projects in one
TIA Portal session into `<report folder root>\<A>_vs_<B>_<time>\A` and `\B`, then writes
`report.html` and `changes.diff` there and opens the report. A project must not be open in
the TIA Portal user interface at the same time. Starting TIA Portal without a user
interface takes a minute or two.

`diff` compares two existing export folders written by TiaPortalExport, without TIA Portal.

Without arguments, the file dialogs start in `Documents\Automation` (the default TIA Portal
project folder) and the report is written to `Documents\TiaPortalDiff`. With `compare`, you can
give another report folder as the last argument.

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
- Know-how protected blocks are listed as not compared.

## Code

- `Program.cs`: command line, file dialogs, runs TiaPortalExport
- `Compare.cs`: reads `index.csv`, normalizer, line diff, HTML and text report

Tested with TIA Portal V18 and an S7-1500 project.

## License and disclaimer

MIT License, see [LICENSE](LICENSE).

This is an independent project, not affiliated with or endorsed by Siemens. TIA Portal and
SIMATIC are trademarks of Siemens AG. Use at your own risk: compare results are an aid for
review, not a replacement for checking changes in TIA Portal.
