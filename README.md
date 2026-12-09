# TiaPortalDiff

Compares two Siemens TIA Portal V18 or V20 projects and shows what changed: program blocks,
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

- Windows, TIA Portal V18 and/or V20 with Openness installed (for building: V18's API, see below)
- The user is a member of the local group "Siemens TIA Openness"
- .NET SDK (the tool targets .NET Framework 4.8, x64, as Openness V18 requires)

## Build

```
dotnet build -c Release
```

This builds two programs into `bin\Release\net48\`: `TiaPortalDiffGui.exe` (the window) and
`TiaPortalDiff.exe` (the command-line tool, which the window uses). Keep them in the same
folder. `Siemens.Engineering.dll` is referenced from
the TIA Portal install folder and loaded from there at run time; it is not included in this
repository. If TIA Portal is not installed in `C:\Program Files\Siemens\Automation\Portal V18`,
change the `HintPath` in `TiaPortalDiff.csproj`.

The program is built against the V18 API. TIA Portal V20 also installs the V18 API, so the
same program compares V20 projects: it takes the TIA Portal version from the file extension
and loads that version's copy of the V18 API (from the registry key
`HKLM\SOFTWARE\Siemens\Automation\Openness\<version>\PublicAPI\18.0.0.0`).

The first time a new program connects to TIA Portal through Openness, TIA Portal may ask
you to allow access.

## Using the window

Start `TiaPortalDiffGui.exe` (pin it to the taskbar or make a desktop shortcut):

1. Choose project A (usually the older version) and project B with **Browse…**. Projects are
   `.ap18`/`.ap20` files or `.zap18`/`.zap20` archives. You can also drop both files on the window or on the
   program icon; the older file becomes A. **Swap A ↔ B** swaps them.
2. Choose where to save reports. Each compare gets its own subfolder
   `<A>_vs_<B>_<date-time>`. The folders are remembered.
3. Click **Compare**. Starting TIA Portal in the background takes a minute or two, and a
   compare of two projects takes about five. The window shows what it is doing, the elapsed
   time and a log.
4. When it's done, the window shows the number of differences and the report opens in the
   browser. **Open report** and **Open report folder** open them again.

## Command line

```
TiaPortalDiff.exe                                     choose two projects in file dialogs and compare them
TiaPortalDiff.exe compare <project A> <project B> [report folder root]
TiaPortalDiff.exe export  <project> <output folder>
TiaPortalDiff.exe diff    <export folder A> <export folder B> <report folder>
```

A project is an `.ap18`/`.ap20` file or a `.zap18`/`.zap20` archive (TIA Portal V18 or V20).
Archives are retrieved into `%TEMP%\TiaPortalExport` and removed afterwards. `compare` exports
both projects in one TIA Portal session into `<report folder root>\<A>_vs_<B>_<time>\A` and
`\B`, then writes `report.html` and `changes.diff` there and opens the report. A V18 and a V20
project (for example the last V18 version and the upgraded one) are exported one after the
other, each in a TIA Portal session of its own: TIA Portal starts twice and may ask twice
whether the program may connect. A project must not be open in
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
- So is what differs between a V18 and a V20 export of the same block: the TIA Portal version,
  the version numbers of the XML namespaces, the order of the languages in comments, and the
  default "show parameter in call" setting, which V20 doesn't export.
- SCL, STL, global DBs and PLC data types are compared as source text.
- LAD/FBD blocks are compared network by network, and changes are labelled by network:
  - SCL networks are shown as their source text, as in TIA Portal.
  - FBD networks are shown as SCL-like statements, for example
    `"Motor".Run := ("Start" OR "Motor".Run) AND NOT "Stop";`. Logic boxes become AND/OR/XOR,
    negated pins NOT, set and reset coils `IF … THEN x := TRUE/FALSE; END_IF;`, edges
    `P_EDGE(signal, memory bit)`, and boxes with EN run inside `IF … THEN`. Timers, block calls
    and other boxes become calls with one parameter per line. `[B1]` and `ENO(B1)` mark a box
    whose ENO enables another box.
  - The internal element numbers of the XML are not part of this text, so inserting one
    element doesn't make the rest of the network look changed.
  - LAD networks, and anything the conversion doesn't recognise, stay XML.
  - If the readable view of a block is the same but its XML differs in a detail the view
    doesn't show (such as the data type of a constant), the XML difference is shown, with a note.
- Block interfaces in XML are shown as SCL-like declarations, one line per variable.
  `{...}` lists only settings that differ from the usual (non-retain, not a setpoint,
  accessible, visible and writable from HMI).
- Tag tables are compared one line per tag, sorted by name.

## Code

- `Program.cs`: command line, file dialogs
- `Compare.cs`: reads `index.csv`, normalizer, line diff, HTML and text report
- `NetworkText.cs`: SCL and FBD networks as readable text
- `Export\`: the exporter (all Siemens Openness calls), copied unchanged from TiaPortalExport;
  see `Export\README.md`
- `Gui\`: the window (`TiaPortalDiffGui.exe`), which runs `TiaPortalDiff.exe compare` without
  a console and shows its output. It doesn't use the Siemens API itself.
- `TiaPortalDiff.ico`: the program icon

Tested with TIA Portal V18 and an S7-1500 project; V18 against V20 exports of the same project with `diff`.

## License and disclaimer

MIT License, see [LICENSE](LICENSE).

This is an independent project, not affiliated with or endorsed by Siemens. TIA Portal and
SIMATIC are trademarks of Siemens AG. Use at your own risk: compare results are an aid for
review, not a replacement for checking changes in TIA Portal.
