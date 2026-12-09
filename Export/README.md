# Export (bundled copy of TiaPortalExport)

`Exporter.cs` and `ExportIndex.cs` are unchanged copies from
[TiaPortalExport](https://github.com/jhoonas/TiaPortalExport), commit `42cdae4`.
They are included so that building TiaPortalDiff is enough to export and compare.
Changed here for TIA Portal V20: `Exporter.TiaVersion` (for the start message) and `.zap20`
archives are retrieved like `.zap18` (both as in TiaPortalExport).
They keep their namespace `TiaPortalExport`, so updating them is a plain copy:

```
git -C <TiaPortalExport clone> show <commit>:Exporter.cs    > Export\Exporter.cs
git -C <TiaPortalExport clone> show <commit>:ExportIndex.cs > Export\ExportIndex.cs
```

Then update the commit above. The export folder layout and `index.csv` must stay readable
by `Compare.cs`.
