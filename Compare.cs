// Comparison part of TiaPortalDiff. Uses only .NET, no Siemens assemblies: it reads two
// export folders (written by the exporter in the Export folder or by TiaPortalExport),
// compares them and writes report.html (for people) and changes.diff (a plain-text unified diff).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaPortalDiff
{
    // ------------------------------------------------------------------ export index

    // One exported object, as listed in an export folder's index.csv.
    class ExportEntry
    {
        public string Category = "";   // Block, PLC data type, Tag table, Hardware
        public string Plc = "";
        public string Folder = "";     // folder inside TIA, "/"-separated, "" = top level
        public string Name = "";
        public string Type = "";       // FB, FC, OB, GlobalDB, InstanceDB, UDT, ...
        public string Number = "";
        public string Language = "";   // SCL, LAD, FBD, STL, DB, ...
        public string Status = "";     // exported, partly exported, failed, protected
        public string XmlFile = "";    // relative to the export folder
        public string SourceFile = ""; // relative to the export folder
    }

    // Reads index.csv as written by the exporter (Export folder, or TiaPortalExport).
    static class ExportIndex
    {
        public const string FileName = "index.csv";

        static readonly string[] Columns =
            { "Category", "PLC", "Folder", "Name", "Type", "Number", "Language", "Status", "XmlFile", "SourceFile" };

        public static List<ExportEntry> Read(string exportDir)
        {
            string path = Path.Combine(exportDir, FileName);
            if (!File.Exists(path))
                throw new FileNotFoundException("No " + FileName + " in " + exportDir + ". Is it a folder exported by TiaPortalDiff or TiaPortalExport?");

            List<List<string>> rows = ParseCsv(File.ReadAllText(path));
            if (rows.Count == 0 || rows[0].Count < Columns.Length || rows[0][0] != "Category")
                throw new InvalidDataException(path + " was written by an older exporter. Export the project again.");

            var result = new List<ExportEntry>();
            for (int i = 1; i < rows.Count; i++)
            {
                List<string> r = rows[i];
                if (r.Count < Columns.Length) continue;
                result.Add(new ExportEntry
                {
                    Category = r[0], Plc = r[1], Folder = r[2], Name = r[3], Type = r[4],
                    Number = r[5], Language = r[6], Status = r[7], XmlFile = r[8], SourceFile = r[9]
                });
            }
            return result;
        }

        static List<List<string>> ParseCsv(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c != '"') field.Append(c);
                    else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else if (c == '"') inQuotes = true;
                else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
                else if (c == '\n') { row.Add(field.ToString()); field.Clear(); rows.Add(row); row = new List<string>(); }
                else if (c != '\r') field.Append(c);
            }
            if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
            return rows;
        }
    }

    static class Util
    {
        public static string Safe(string name)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            return new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray());
        }

        public static string ShowFolder(string folder)
        {
            return folder.Length == 0 ? "(top level)" : folder;
        }
    }

    // ------------------------------------------------------------------ comparison

    enum ItemStatus { Changed, MovedAndChanged, Moved, Added, Removed, NotCompared, Unchanged }

    class CompareItem
    {
        public string Category = "";
        public ExportEntry A;                // null if the object is only in B
        public ExportEntry B;                // null if the object is only in A
        public ItemStatus Status;
        public readonly List<string> Notes = new List<string>();
        public string FileA = "", FileB = "";
        public List<DiffLine> Diff;          // null when there is nothing to show
        public List<Hunk> Hunks = new List<Hunk>();
        public int LinesAdded, LinesRemoved;
        public List<string> Sections = new List<string>(); // networks etc. with changes

        public ExportEntry Any { get { return B ?? A; } }

        public bool IsDifference
        {
            get { return Status != ItemStatus.Unchanged && Status != ItemStatus.NotCompared; }
        }
    }

    static class Comparer
    {
        public static readonly string[] CategoryOrder = { "Block", "PLC data type", "Tag table", "Hardware" };

        public static List<CompareItem> Compare(string dirA, string dirB)
        {
            List<ExportEntry> a = ExportIndex.Read(dirA);
            List<ExportEntry> b = ExportIndex.Read(dirB);

            // With one PLC on each side, pair them even if the PLC was renamed.
            bool singlePlc = PlcCount(a) <= 1 && PlcCount(b) <= 1;
            Func<ExportEntry, string> key = e =>
                e.Category + "|" + (singlePlc ? "" : e.Plc) + "|" + e.Name;

            var mapA = ToMap(a, key);
            var mapB = ToMap(b, key);
            var keys = new List<string>(mapA.Keys);
            keys.AddRange(mapB.Keys.Where(k => !mapA.ContainsKey(k)));

            var items = new List<CompareItem>();
            foreach (string k in keys)
            {
                ExportEntry ea, eb;
                mapA.TryGetValue(k, out ea);
                mapB.TryGetValue(k, out eb);
                var item = new CompareItem { Category = (ea ?? eb).Category, A = ea, B = eb };
                if (ea == null) item.Status = ItemStatus.Added;
                else if (eb == null) item.Status = ItemStatus.Removed;
                else CompareBoth(item, dirA, dirB);
                items.Add(item);
            }
            return items;
        }

        static int PlcCount(List<ExportEntry> entries)
        {
            return entries.Where(e => e.Plc.Length > 0)
                          .Select(e => e.Plc).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        }

        static Dictionary<string, ExportEntry> ToMap(List<ExportEntry> entries, Func<ExportEntry, string> key)
        {
            var map = new Dictionary<string, ExportEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (ExportEntry e in entries)
            {
                string k = key(e);
                if (!map.ContainsKey(k)) map.Add(k, e);
            }
            return map;
        }

        static void CompareBoth(CompareItem item, string dirA, string dirB)
        {
            ExportEntry a = item.A, b = item.B;

            bool moved = !string.Equals(a.Folder, b.Folder, StringComparison.OrdinalIgnoreCase);
            if (moved)
                item.Notes.Add("Moved from " + Util.ShowFolder(a.Folder) + " to " + Util.ShowFolder(b.Folder));
            if (a.Type != b.Type) item.Notes.Add("Type " + a.Type + " → " + b.Type);
            if (a.Number != b.Number) item.Notes.Add("Number " + a.Number + " → " + b.Number);
            if (a.Language != b.Language) item.Notes.Add("Language " + a.Language + " → " + b.Language);
            if (a.Plc != b.Plc) item.Notes.Add("PLC " + a.Plc + " → " + b.Plc);

            if (a.Status == "protected" || b.Status == "protected")
            {
                item.Status = ItemStatus.NotCompared;
                item.Notes.Add("Know-how protected, so its content can't be compared");
                return;
            }

            bool bothSource = a.SourceFile.Length > 0 && b.SourceFile.Length > 0;
            bool bothXml = a.XmlFile.Length > 0 && b.XmlFile.Length > 0;
            if (!bothSource && !bothXml)
            {
                item.Status = ItemStatus.NotCompared;
                item.Notes.Add("Export failed in " + (a.XmlFile.Length == 0 ? "A" : "B"));
                return;
            }

            string[] srcA = null, srcB = null, xmlA = null, xmlB = null;
            bool sourceDiffers = false, xmlDiffers = false;
            try
            {
                if (bothSource)
                {
                    srcA = Normalizer.Text(Path.Combine(dirA, a.SourceFile));
                    srcB = Normalizer.Text(Path.Combine(dirB, b.SourceFile));
                    sourceDiffers = !srcA.SequenceEqual(srcB);
                }
                if (bothXml)
                {
                    xmlA = Normalizer.Xml(item.Category, Path.Combine(dirA, a.XmlFile));
                    xmlB = Normalizer.Xml(item.Category, Path.Combine(dirB, b.XmlFile));
                    xmlDiffers = !xmlA.SequenceEqual(xmlB);

                    // The readable view leaves out details such as data types of constants.
                    // If it shows no change, check the XML itself (without its internal numbers).
                    bool simaticMl = item.Category == "Block" || item.Category == "PLC data type";
                    if (simaticMl && !xmlDiffers && !sourceDiffers)
                    {
                        string[] strictA = Normalizer.XmlStrict(Path.Combine(dirA, a.XmlFile));
                        string[] strictB = Normalizer.XmlStrict(Path.Combine(dirB, b.XmlFile));
                        if (!strictA.SequenceEqual(strictB))
                        {
                            xmlA = strictA;
                            xmlB = strictB;
                            xmlDiffers = true;
                            item.Notes.Add("The readable view is the same in A and B, but the XML differs in details " +
                                           "that the readable view doesn't show. The XML is compared below.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                item.Status = ItemStatus.NotCompared;
                item.Notes.Add("Could not read the exported files: " + ex.Message);
                return;
            }

            if (sourceDiffers)
            {
                SetDiff(item, srcA, srcB, a.SourceFile, b.SourceFile);
            }
            else if (xmlDiffers)
            {
                SetDiff(item, xmlA, xmlB, a.XmlFile, b.XmlFile);
                if (bothSource)
                    item.Notes.Add("The source text is identical. Only data that is stored in the XML " +
                                   "changed, such as comments in other languages or block properties.");
            }

            bool changed = sourceDiffers || xmlDiffers;
            item.Status = changed
                ? (moved ? ItemStatus.MovedAndChanged : ItemStatus.Changed)
                : (moved ? ItemStatus.Moved : ItemStatus.Unchanged);
        }

        static void SetDiff(CompareItem item, string[] a, string[] b, string fileA, string fileB)
        {
            item.FileA = fileA;
            item.FileB = fileB;
            item.Diff = LineDiff.Compute(a, b);
            item.Hunks = LineDiff.Hunks(item.Diff, 3);
            item.LinesAdded = item.Diff.Count(d => d.Op == DiffOp.Insert);
            item.LinesRemoved = item.Diff.Count(d => d.Op == DiffOp.Delete);
            item.Sections = LineDiff.ChangedSections(item.Diff);
        }
    }

    // ------------------------------------------------------------------ normalizing

    // Turns exported files into lines for comparing, without the parts that
    // change on every export (export time, compile dates, internal IDs).
    static class Normalizer
    {
        static readonly HashSet<string> VolatileAttributes = new HashSet<string>
        {
            "CodeModifiedDate", "CompileDate", "CreationDate", "InterfaceModifiedDate",
            "ModifiedDate", "ParameterModified", "StructureModified"
        };

        static readonly Regex GuidPattern = new Regex(
            @"\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?",
            RegexOptions.Compiled);

        public static string[] Text(string path)
        {
            return File.ReadAllLines(path).Select(l => l.TrimEnd()).ToArray();
        }

        public static string[] Xml(string category, string path)
        {
            try
            {
                if (category == "Tag table") return TagTable(path);
                if (category == "Hardware") return Aml(path);
                return SimaticXml(path);
            }
            catch (System.Xml.XmlException)
            {
                return Text(path); // not valid XML: compare it as plain text
            }
        }

        // Blocks and PLC data types (SimaticML). The block interface becomes SCL-like
        // declarations (InterfaceText) and each network becomes readable code
        // (NetworkText); the rest stays XML.
        static string[] SimaticXml(string path)
        {
            XDocument doc = XDocument.Load(path);
            Clean(doc);

            // Interfaces and networks are swapped for a placeholder comment here, and
            // their readable lines are put in its place after formatting.
            var inserts = new List<List<string>>();
            Func<XElement, List<string>, XElement> placeholder = (e, lines) =>
            {
                inserts.Add(lines);
                return new XElement(e.Name, new XComment(" " + ReadableMarker + (inserts.Count - 1) + " "));
            };

            foreach (XElement itf in doc.Descendants().Where(e => e.Name.LocalName == "Interface").ToList())
            {
                itf.AddBeforeSelf(new XComment(" Block interface "));
                itf.ReplaceWith(placeholder(itf, InterfaceText.Lines(itf)));
            }

            foreach (XElement unit in doc.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit").ToList())
            {
                unit.AddBeforeSelf(new XComment(" " + CommentSafe("Network" + NetworkTitle(unit)) + " "));
                XElement source = unit.Descendants().FirstOrDefault(e => e.Name.LocalName == "NetworkSource");
                XElement content = source == null ? null : source.Elements().FirstOrDefault();
                List<string> lines = content == null ? null : NetworkText.Lines(content);
                if (lines != null) content.ReplaceWith(placeholder(content, lines));
            }

            var result = new List<string>();
            foreach (string line in Lines(doc.ToString()))
            {
                string t = line.Trim();
                int n;
                if (t.StartsWith("<!-- " + ReadableMarker, StringComparison.Ordinal) && t.EndsWith(" -->", StringComparison.Ordinal) &&
                    int.TryParse(t.Substring(5 + ReadableMarker.Length, t.Length - 9 - ReadableMarker.Length),
                                 NumberStyles.None, CultureInfo.InvariantCulture, out n) && n < inserts.Count)
                {
                    string indent = line.Substring(0, line.Length - line.TrimStart().Length);
                    result.AddRange(inserts[n].Select(l => (indent + l).TrimEnd()));
                }
                else
                {
                    result.Add(line);
                }
            }
            return result.ToArray();
        }

        const string ReadableMarker = "TiaPortalDiff readable ";

        // The XML of a block or PLC data type with only the internal element numbers (UId)
        // removed. Used to make sure that the readable view doesn't hide a change.
        public static string[] XmlStrict(string path)
        {
            XDocument doc = XDocument.Load(path);
            Clean(doc);
            foreach (XAttribute a in doc.Descendants().Attributes().Where(a => a.Name.LocalName == "UId").ToList())
                a.Remove();
            return Lines(doc.ToString());
        }

        static void Clean(XDocument doc)
        {
            foreach (XElement e in doc.Descendants().Where(e => e.Name.LocalName == "DocumentInfo").ToList())
                e.Remove();
            foreach (XElement e in doc.Descendants().Where(e =>
                         VolatileAttributes.Contains(e.Name.LocalName) &&
                         e.Parent != null && e.Parent.Name.LocalName == "AttributeList").ToList())
                e.Remove();
            foreach (XAttribute a in doc.Descendants().Attributes().Where(a => a.Name.LocalName == "ID").ToList())
                a.Remove();

            // What differs between a TIA Portal V18 and a V20 export of the same object: the
            // version line, the version numbers in the namespaces (FlgNet v4 and v5, ...), the
            // order of the languages in comments, and "show parameter in call" (the default),
            // which V20 leaves out.
            if (doc.Root != null)
                foreach (XElement e in doc.Root.Elements().Where(e => e.Name.LocalName == "Engineering").ToList())
                    e.Remove();
            foreach (XElement e in doc.Descendants().ToList())
            {
                string ns = UnversionedNamespace(e.Name.NamespaceName);
                if (ns != null) e.Name = XNamespace.Get(ns) + e.Name.LocalName;
                foreach (XAttribute a in e.Attributes().Where(a => a.IsNamespaceDeclaration).ToList())
                {
                    string declared = UnversionedNamespace(a.Value);
                    if (declared != null) a.Value = declared;
                }
            }
            foreach (XElement e in doc.Descendants().Where(e =>
                         e.Name.LocalName == "StringAttribute" && (string)e.Attribute("Name") == "S7_HiddenAssignment" &&
                         e.Value.Trim() == "Show" && e.Parent != null && e.Parent.Name.LocalName == "AttributeList").ToList())
                e.Remove();
            foreach (XElement comment in doc.Descendants().Where(e => e.Name.LocalName == "Comment").ToList())
            {
                List<XElement> texts = comment.Elements().ToList();
                if (texts.Count > 1 && texts.All(t => t.Name.LocalName == "MultiLanguageText") &&
                    comment.Nodes().All(n => n is XElement))
                    comment.ReplaceNodes(texts.OrderBy(t => (string)t.Attribute("Lang") ?? "", StringComparer.Ordinal).ToList());
            }
        }

        // An Openness namespace without its version ("/v4"), so that exports of different TIA
        // Portal versions compare equal; null for other namespaces.
        static readonly Regex VersionedNamespace = new Regex(
            @"^(http://www\.siemens\.com/automation/Openness/.+)/v[0-9]+$", RegexOptions.Compiled);

        static string UnversionedNamespace(string ns)
        {
            Match m = VersionedNamespace.Match(ns);
            return m.Success ? m.Groups[1].Value : null;
        }

        static string NetworkTitle(XElement unit)
        {
            XElement title = unit.Descendants().FirstOrDefault(e =>
                e.Name.LocalName == "MultilingualText" && (string)e.Attribute("CompositionName") == "Title");
            if (title == null) return "";
            string text = title.Descendants().Where(e => e.Name.LocalName == "Text")
                               .Select(e => e.Value.Trim()).FirstOrDefault(t => t.Length > 0);
            return text == null ? "" : ": " + text;
        }

        // Tag tables: one line per tag or constant, sorted by name.
        static string[] TagTable(string path)
        {
            XDocument doc = XDocument.Load(path);
            var lines = new List<string>();
            foreach (XElement e in doc.Descendants().Where(x =>
                         x.Name.LocalName.StartsWith("SW.Tags.Plc", StringComparison.Ordinal) &&
                         x.Name.LocalName != "SW.Tags.PlcTagTable"))
            {
                Dictionary<string, string> attrs = AttributeValues(e);
                var parts = new List<string>
                {
                    Value(attrs, "Name") + " (" + e.Name.LocalName.Substring("SW.Tags.Plc".Length) + ")",
                    Value(attrs, "DataTypeName")
                };
                if (attrs.ContainsKey("LogicalAddress")) parts.Add(attrs["LogicalAddress"]);
                if (attrs.ContainsKey("Value")) parts.Add("= " + attrs["Value"]);
                foreach (KeyValuePair<string, string> kv in attrs.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    if (kv.Key != "Name" && kv.Key != "DataTypeName" && kv.Key != "LogicalAddress" && kv.Key != "Value")
                        parts.Add(kv.Key + "=" + kv.Value);
                }
                string comment = Comment(e);
                if (comment.Length > 0) parts.Add("// " + comment);
                lines.Add(string.Join("  |  ", parts));
            }
            if (lines.Count == 0) return SimaticXml(path);
            lines.Sort(StringComparer.OrdinalIgnoreCase);
            return lines.ToArray();
        }

        static Dictionary<string, string> AttributeValues(XElement e)
        {
            var result = new Dictionary<string, string>();
            XElement list = e.Elements().FirstOrDefault(x => x.Name.LocalName == "AttributeList");
            if (list != null)
                foreach (XElement a in list.Elements())
                    if (!a.HasElements) result[a.Name.LocalName] = a.Value.Trim();
            return result;
        }

        static string Value(Dictionary<string, string> attrs, string name)
        {
            string v;
            return attrs.TryGetValue(name, out v) ? v : "";
        }

        static string Comment(XElement e)
        {
            var texts = new List<string>();
            IEnumerable<XElement> comments = e.Elements().Where(x => x.Name.LocalName == "ObjectList").Elements()
                .Where(x => x.Name.LocalName == "MultilingualText" && (string)x.Attribute("CompositionName") == "Comment");
            foreach (XElement mt in comments)
                foreach (XElement item in mt.Descendants().Where(x => x.Name.LocalName == "MultilingualTextItem"))
                {
                    Dictionary<string, string> a = AttributeValues(item);
                    string text = Value(a, "Text").Replace("\r", " ").Replace("\n", " ");
                    if (text.Length > 0) texts.Add(Value(a, "Culture") + ": " + text);
                }
            return string.Join("   ", texts);
        }

        // Hardware (AutomationML): drop dates, file name and GUIDs.
        static string[] Aml(string path)
        {
            XDocument doc = XDocument.Load(path);
            foreach (XElement e in doc.Descendants().Where(x => x.Name.LocalName.EndsWith("DateTime", StringComparison.Ordinal)).ToList())
                e.Remove();
            foreach (XAttribute a in doc.Descendants().Attributes().Where(x =>
                         x.Name.LocalName.EndsWith("DateTime", StringComparison.Ordinal) ||
                         x.Name.LocalName == "FileName" || x.Name.LocalName == "ID").ToList())
                a.Remove();
            foreach (XAttribute a in doc.Descendants().Attributes().ToList())
                a.Value = GuidPattern.Replace(a.Value, "{guid}");
            foreach (XText t in doc.DescendantNodes().OfType<XText>().ToList())
                t.Value = GuidPattern.Replace(t.Value, "{guid}");
            return Lines(doc.ToString());
        }

        static string[] Lines(string text)
        {
            return text.Split('\n').Select(l => l.TrimEnd('\r').TrimEnd()).ToArray();
        }

        // XML comments must not contain "--" or line breaks.
        static string CommentSafe(string s)
        {
            s = s.Replace("\r", " ").Replace("\n", " ");
            while (s.Contains("--")) s = s.Replace("--", "- -");
            return s;
        }
    }

    // ------------------------------------------------------------------ block interface

    // A block interface (the variable declarations of a block, DB or PLC data type)
    // as SCL-like text with one line per variable, instead of the exported XML:
    //
    //   VAR
    //      Speed {retain, HMI read-only} : Real := 1.5;   // comment
    //      Data : Struct
    //         Value : Int;
    //      END_STRUCT;
    //      Timer : TON_TIME V1.0;
    //         PT : Time;
    //   END_VAR
    //
    // Settings are listed in {} only where they differ from the usual value
    // (non-retain, not a setpoint, accessible/visible/writable from HMI), so
    // nothing in the XML is lost. Variables of a UDT, multi-instance or
    // instruction type are listed indented under it, with their start values.
    static class InterfaceText
    {
        public static List<string> Lines(XElement itf)
        {
            var lines = new List<string>();
            foreach (XElement e in itf.Elements())
            {
                if (e.Name.LocalName == "Sections") AddSections(lines, e, 0);
                else AddUnknown(lines, e, 0);
            }
            return lines;
        }

        // <Sections> holds <Section Name="Input|Output|InOut|Static|Temp|Constant|Return|None|Base">.
        // A <Sections> with a Datatype is the base type of a system type, e.g. ALARM_BASE in Program_Alarm.
        static void AddSections(List<string> lines, XElement sections, int depth)
        {
            var typeAttrs = sections.Attributes().Where(a => !a.IsNamespaceDeclaration).ToList();
            if (typeAttrs.Count > 0)
            {
                lines.Add(Indent(depth) + "TYPE " + string.Join(" ", typeAttrs.Select(a =>
                    a.Name.LocalName == "Datatype" ? a.Value :
                    a.Name.LocalName == "Version" ? "V" + a.Value : a.Name.LocalName + "=" + a.Value)));
                depth++;
            }

            foreach (XElement section in sections.Elements())
            {
                if (section.Name.LocalName != "Section") { AddUnknown(lines, section, depth); continue; }
                if (!section.HasElements) continue; // empty sections are left out

                string name = (string)section.Attribute("Name") ?? "";
                bool header = name != "None";
                int inner = header ? depth + 1 : depth;
                if (header) lines.Add(Indent(depth) + Header(name));
                foreach (XElement e in section.Elements())
                {
                    if (e.Name.LocalName == "Member") AddMember(lines, e, inner);
                    else if (e.Name.LocalName == "Sections") AddSections(lines, e, inner);
                    else AddUnknown(lines, e, inner);
                }
                if (header) lines.Add(Indent(depth) + "END_VAR");
            }
        }

        static string Header(string section)
        {
            switch (section)
            {
                case "Input": return "VAR_INPUT";
                case "Output": return "VAR_OUTPUT";
                case "InOut": return "VAR_IN_OUT";
                case "Static": return "VAR";
                case "Temp": return "VAR_TEMP";
                case "Constant": return "VAR CONSTANT";
                default: return "VAR_" + section.ToUpperInvariant(); // Return, Base
            }
        }

        static void AddMember(List<string> lines, XElement m, int depth)
        {
            string name = SclName((string)m.Attribute("Name") ?? "?");
            string type = (string)m.Attribute("Datatype") ?? "?";
            string at = null, start = null, comment = null;
            var flags = new List<string>();

            foreach (XAttribute a in m.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                switch (a.Name.LocalName)
                {
                    case "Name": case "Datatype": break;
                    case "Version": type += " V" + a.Value; break;
                    case "Remanence":
                        if (a.Value == "Retain") flags.Add("retain");
                        else if (a.Value == "SetInIDB") flags.Add("retain set in IDB");
                        else if (a.Value != "NonRetain") flags.Add("Remanence=" + a.Value);
                        break;
                    case "Accessibility": if (a.Value != "Public") flags.Add("Accessibility=" + a.Value); break;
                    case "Informative": if (a.Value == "true") flags.Add("informative"); else flags.Add("Informative=" + a.Value); break;
                    default: flags.Add(a.Name.LocalName + "=" + a.Value); break;
                }
            }

            // First the parts that belong on the variable's own line.
            foreach (XElement c in m.Elements())
            {
                switch (c.Name.LocalName)
                {
                    case "AttributeList": AttributeFlags(c, flags, ref at); break;
                    case "Comment": comment = CommentText(c); break;
                    case "StartValue": start = StartValue(c, flags); break;
                }
            }

            bool isStruct = m.Elements().Any(c => c.Name.LocalName == "Member");
            lines.Add(Indent(depth) + name + (at != null ? " AT " + SclName(at) : "") +
                      (flags.Count > 0 ? " {" + string.Join(", ", flags) + "}" : "") +
                      " : " + type + (start != null ? " := " + start : "") + (isStruct ? "" : ";") +
                      (comment != null ? "   // " + comment : ""));

            // Then what goes below it, in the exported order.
            foreach (XElement c in m.Elements())
            {
                switch (c.Name.LocalName)
                {
                    case "AttributeList": case "Comment": case "StartValue": break;
                    case "Member": AddMember(lines, c, depth + 1); break;           // struct member
                    case "Sections": AddSections(lines, c, depth + 1); break;       // UDT, multi-instance, instruction
                    case "Subelement": AddSubelement(lines, c, depth + 1); break;   // array element start value
                    default: AddUnknown(lines, c, depth + 1); break;
                }
            }
            if (isStruct) lines.Add(Indent(depth) + "END_STRUCT;");
        }

        // Settings in <AttributeList>. The HMI flags are shown only when they are
        // not the usual "accessible, visible and writable".
        static void AttributeFlags(XElement list, List<string> flags, ref string at)
        {
            var values = new Dictionary<string, string>();
            foreach (XElement a in list.Elements())
                values[(string)a.Attribute("Name") ?? a.Name.LocalName] = Flat(a.Value).Trim();

            Func<string, bool> isFalse = key => values.ContainsKey(key) && values[key] == "false";
            bool accessible = !isFalse("ExternalAccessible"), visible = !isFalse("ExternalVisible"), writable = !isFalse("ExternalWritable");
            if (!accessible)
            {
                flags.Add("no HMI");
                if (visible) flags.Add("HMI visible");
                if (writable) flags.Add("HMI writable");
            }
            else
            {
                if (!writable) flags.Add("HMI read-only");
                if (!visible) flags.Add("hidden in HMI");
            }

            foreach (KeyValuePair<string, string> kv in values)
            {
                switch (kv.Key)
                {
                    case "ExternalAccessible": case "ExternalVisible": case "ExternalWritable": break;
                    case "SetPoint": if (kv.Value != "false") flags.Add(kv.Value == "true" ? "setpoint" : "SetPoint=" + kv.Value); break;
                    case "At": at = kv.Value; break;
                    case "S7_HiddenAssignment": // "Hide parameter" setting for block calls in LAD/FBD
                        flags.Add(kv.Value == "Show" ? "shown in call" :
                                  kv.Value == "Hide" ? "hidden in call" :
                                  kv.Value == "HideIfNoParamAssigned" ? "hidden in call if not assigned" :
                                  kv.Key + "=" + kv.Value);
                        break;
                    default: flags.Add(kv.Key + "=" + kv.Value); break;
                }
            }
        }

        static string StartValue(XElement sv, List<string> flags)
        {
            string constant = null;
            foreach (XAttribute a in sv.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                if (a.Name.LocalName == "ConstantName") constant = a.Value;
                else flags.Add("start value " + a.Name.LocalName + "=" + a.Value);
            }
            string value = Flat(sv.Value);
            if (constant != null) return value.Length > 0 ? constant + " (" + value + ")" : constant;
            return value.Length > 0 ? value : "(empty)";
        }

        // <Subelement Path="1,2"> holds the start value or comment of one array element.
        static void AddSubelement(List<string> lines, XElement sub, int depth)
        {
            string start = null, comment = null;
            var flags = new List<string>();
            var unknown = new List<XElement>();
            foreach (XAttribute a in sub.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName != "Path"))
                flags.Add(a.Name.LocalName + "=" + a.Value);
            foreach (XElement c in sub.Elements())
            {
                if (c.Name.LocalName == "StartValue") start = StartValue(c, flags);
                else if (c.Name.LocalName == "Comment") comment = CommentText(c);
                else unknown.Add(c);
            }
            lines.Add(Indent(depth) + "[" + ((string)sub.Attribute("Path") ?? "?") + "]" +
                      (flags.Count > 0 ? " {" + string.Join(", ", flags) + "}" : "") +
                      (start != null ? " := " + start : "") + ";" +
                      (comment != null ? "   // " + comment : ""));
            foreach (XElement c in unknown) AddUnknown(lines, c, depth + 1);
        }

        // One language: just the text. Several: "en-US: ... | de-DE: ...".
        static string CommentText(XElement comment)
        {
            var texts = comment.Elements().Where(e => e.Name.LocalName == "MultiLanguageText")
                               .Select(e => new { Lang = (string)e.Attribute("Lang") ?? "", Text = Flat(e.Value).Trim() })
                               .ToList();
            string extra = string.Join(" ", comment.Attributes().Where(a => !a.IsNamespaceDeclaration)
                                                   .Select(a => "{" + a.Name.LocalName + "=" + a.Value + "}"));
            string text = texts.Count == 1 ? texts[0].Text : string.Join(" | ", texts.Select(t => t.Lang + ": " + t.Text));
            return extra.Length > 0 ? (extra + " " + text).Trim() : text;
        }

        // Anything this format doesn't know is kept as one line of XML.
        static void AddUnknown(List<string> lines, XElement e, int depth)
        {
            string xml = Regex.Replace(e.ToString(SaveOptions.DisableFormatting), " xmlns=\"[^\"]*\"", "");
            lines.Add(Indent(depth) + Flat(xml));
        }

        // Names that aren't plain identifiers are quoted, as in SCL: "Diagnose active".
        static string SclName(string name)
        {
            return Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$") ? name : "\"" + name + "\"";
        }

        static string Indent(int depth)
        {
            return new string(' ', 3 * depth);
        }

        static string Flat(string s)
        {
            return s.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        }
    }

    // ------------------------------------------------------------------ line diff

    enum DiffOp { Equal, Delete, Insert }

    class DiffLine
    {
        public DiffOp Op;
        public int OldNo;   // 1-based line in A, 0 for inserted lines
        public int NewNo;   // 1-based line in B, 0 for deleted lines
        public string Text;
    }

    class Hunk
    {
        public int Start, End;   // range in the diff list, End exclusive
        public int OldStart, OldCount, NewStart, NewCount;
        public string Section = "";

        public string Header()
        {
            return "@@ -" + OldStart + "," + OldCount + " +" + NewStart + "," + NewCount + " @@" +
                   (Section.Length > 0 ? " " + Section : "");
        }
    }

    static class LineDiff
    {
        // Largest table for the exact comparison. Bigger gaps are first split
        // at lines that occur exactly once on both sides.
        const long MaxCells = 4000000;

        // Compares two files line by line. Exported blocks are first matched
        // network by network, so lines are only compared inside the stretches
        // of networks that differ.
        public static List<DiffLine> Compute(string[] a, string[] b)
        {
            List<int> startsA = SectionStarts(a), startsB = SectionStarts(b);
            int na = startsA.Count, nb = startsB.Count;
            if (na == 1 || nb == 1 || (long)(na + 1) * (nb + 1) > MaxCells)
                return ComputeLines(a, b);

            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            int[] ka = SectionIds(a, startsA, ids), kb = SectionIds(b, startsB, ids);

            int w = nb + 1;
            var table = new int[(na + 1) * w];
            for (int i = na - 1; i >= 0; i--)
                for (int j = nb - 1; j >= 0; j--)
                    table[i * w + j] = ka[i] == kb[j]
                        ? table[(i + 1) * w + j + 1] + 1
                        : Math.Max(table[(i + 1) * w + j], table[i * w + j + 1]);

            var result = new List<DiffLine>(a.Length + b.Length);
            int x = 0, y = 0, gapA = 0, gapB = 0;
            while (x < na && y < nb)
            {
                if (ka[x] == kb[y])
                {
                    AddGap(result, a, b, Start(startsA, gapA, a), Start(startsA, x, a), Start(startsB, gapB, b), Start(startsB, y, b));
                    int la = Start(startsA, x, a), lb = Start(startsB, y, b), len = Start(startsB, y + 1, b) - lb;
                    for (int i = 0; i < len; i++)
                        result.Add(new DiffLine { Op = DiffOp.Equal, OldNo = la + i + 1, NewNo = lb + i + 1, Text = b[lb + i] });
                    x++; y++; gapA = x; gapB = y;
                }
                else if (table[(x + 1) * w + y] >= table[x * w + y + 1]) x++;
                else y++;
            }
            AddGap(result, a, b, Start(startsA, gapA, a), a.Length, Start(startsB, gapB, b), b.Length);
            return result;
        }

        static void AddGap(List<DiffLine> result, string[] a, string[] b, int aFrom, int aTo, int bFrom, int bTo)
        {
            if (aFrom == aTo && bFrom == bTo) return;
            string[] subA = new string[aTo - aFrom], subB = new string[bTo - bFrom];
            Array.Copy(a, aFrom, subA, 0, subA.Length);
            Array.Copy(b, bFrom, subB, 0, subB.Length);
            foreach (DiffLine d in ComputeLines(subA, subB))
            {
                if (d.OldNo > 0) d.OldNo += aFrom;
                if (d.NewNo > 0) d.NewNo += bFrom;
                result.Add(d);
            }
        }

        // Line index where each section starts: 0, then every section marker.
        static List<int> SectionStarts(string[] lines)
        {
            var starts = new List<int> { 0 };
            for (int i = 1; i < lines.Length; i++)
                if (SectionLabel(lines[i]) != null) starts.Add(i);
            return starts;
        }

        static int Start(List<int> starts, int section, string[] lines)
        {
            return section < starts.Count ? starts[section] : lines.Length;
        }

        static int[] SectionIds(string[] lines, List<int> starts, Dictionary<string, int> ids)
        {
            var result = new int[starts.Count];
            for (int s = 0; s < starts.Count; s++)
            {
                int from = starts[s], to = Start(starts, s + 1, lines);
                string key = string.Join("\n", lines, from, to - from);
                int id;
                if (!ids.TryGetValue(key, out id)) { id = ids.Count; ids.Add(key, id); }
                result[s] = id;
            }
            return result;
        }

        static List<DiffLine> ComputeLines(string[] a, string[] b)
        {
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            var result = new List<DiffLine>(a.Length + b.Length);
            new Differ(a, b, ToIds(a, ids), ToIds(b, ids), result).Run(0, a.Length, 0, b.Length);
            return result;
        }

        static int[] ToIds(string[] lines, Dictionary<string, int> ids)
        {
            var result = new int[lines.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                int id;
                if (!ids.TryGetValue(lines[i], out id)) { id = ids.Count; ids.Add(lines[i], id); }
                result[i] = id;
            }
            return result;
        }

        class Differ
        {
            readonly string[] a, b;
            readonly int[] ia, ib;
            readonly List<DiffLine> result;

            public Differ(string[] a, string[] b, int[] ia, int[] ib, List<DiffLine> result)
            {
                this.a = a; this.b = b; this.ia = ia; this.ib = ib; this.result = result;
            }

            public void Run(int aLo, int aHi, int bLo, int bHi)
            {
                while (aLo < aHi && bLo < bHi && ia[aLo] == ib[bLo]) { Equal(aLo, bLo); aLo++; bLo++; }
                int suffix = 0;
                while (aHi - suffix > aLo && bHi - suffix > bLo && ia[aHi - 1 - suffix] == ib[bHi - 1 - suffix]) suffix++;
                int aEnd = aHi - suffix, bEnd = bHi - suffix;

                Middle(aLo, aEnd, bLo, bEnd);
                for (int s = 0; s < suffix; s++) Equal(aEnd + s, bEnd + s);
            }

            void Middle(int aLo, int aHi, int bLo, int bHi)
            {
                if (aLo == aHi || bLo == bHi) { Replace(aLo, aHi, bLo, bHi); return; }
                if ((long)(aHi - aLo + 1) * (bHi - bLo + 1) <= MaxCells) { Lcs(aLo, aHi, bLo, bHi); return; }

                List<int[]> anchors = Anchors(aLo, aHi, bLo, bHi);
                if (anchors.Count == 0) { Replace(aLo, aHi, bLo, bHi); return; }

                int pa = aLo, pb = bLo;
                foreach (int[] anchor in anchors)
                {
                    Run(pa, anchor[0], pb, anchor[1]);
                    Equal(anchor[0], anchor[1]);
                    pa = anchor[0] + 1;
                    pb = anchor[1] + 1;
                }
                Run(pa, aHi, pb, bHi);
            }

            // Exact longest common subsequence for a small enough block.
            void Lcs(int aLo, int aHi, int bLo, int bHi)
            {
                int n = aHi - aLo, m = bHi - bLo, w = m + 1;
                var table = new int[(n + 1) * w];
                for (int i = n - 1; i >= 0; i--)
                    for (int j = m - 1; j >= 0; j--)
                        table[i * w + j] = ia[aLo + i] == ib[bLo + j]
                            ? table[(i + 1) * w + j + 1] + 1
                            : Math.Max(table[(i + 1) * w + j], table[i * w + j + 1]);

                int x = 0, y = 0;
                while (x < n && y < m)
                {
                    if (ia[aLo + x] == ib[bLo + y]) { Equal(aLo + x, bLo + y); x++; y++; }
                    else if (table[(x + 1) * w + y] >= table[x * w + y + 1]) { Delete(aLo + x); x++; }
                    else { Insert(bLo + y); y++; }
                }
                for (; x < n; x++) Delete(aLo + x);
                for (; y < m; y++) Insert(bLo + y);
            }

            // Lines that occur exactly once in both ranges, in an order that
            // increases on both sides (patience diff).
            List<int[]> Anchors(int aLo, int aHi, int bLo, int bHi)
            {
                var countA = new Dictionary<int, int>();
                var countB = new Dictionary<int, int>();
                var posB = new Dictionary<int, int>();
                for (int i = aLo; i < aHi; i++) { int c; countA.TryGetValue(ia[i], out c); countA[ia[i]] = c + 1; }
                for (int j = bLo; j < bHi; j++) { int c; countB.TryGetValue(ib[j], out c); countB[ib[j]] = c + 1; posB[ib[j]] = j; }

                var pairs = new List<int[]>();
                for (int i = aLo; i < aHi; i++)
                {
                    int cb;
                    if (countA[ia[i]] == 1 && countB.TryGetValue(ia[i], out cb) && cb == 1)
                        pairs.Add(new[] { i, posB[ia[i]] });
                }

                // Longest increasing subsequence of the B positions.
                var prev = new int[pairs.Count];
                var tails = new List<int>();
                for (int i = 0; i < pairs.Count; i++)
                {
                    int lo = 0, hi = tails.Count;
                    while (lo < hi)
                    {
                        int mid = (lo + hi) / 2;
                        if (pairs[tails[mid]][1] < pairs[i][1]) lo = mid + 1; else hi = mid;
                    }
                    prev[i] = lo > 0 ? tails[lo - 1] : -1;
                    if (lo == tails.Count) tails.Add(i); else tails[lo] = i;
                }

                var anchors = new List<int[]>();
                for (int k = tails.Count > 0 ? tails[tails.Count - 1] : -1; k >= 0; k = prev[k])
                    anchors.Add(pairs[k]);
                anchors.Reverse();
                return anchors;
            }

            void Replace(int aLo, int aHi, int bLo, int bHi)
            {
                for (int i = aLo; i < aHi; i++) Delete(i);
                for (int j = bLo; j < bHi; j++) Insert(j);
            }

            void Equal(int i, int j) { result.Add(new DiffLine { Op = DiffOp.Equal, OldNo = i + 1, NewNo = j + 1, Text = b[j] }); }
            void Delete(int i) { result.Add(new DiffLine { Op = DiffOp.Delete, OldNo = i + 1, Text = a[i] }); }
            void Insert(int j) { result.Add(new DiffLine { Op = DiffOp.Insert, NewNo = j + 1, Text = b[j] }); }
        }

        // Groups changes with a few unchanged lines around them.
        public static List<Hunk> Hunks(List<DiffLine> diff, int context)
        {
            // Section at each line, from the "Network 3: ..." markers the normalizer adds.
            // A and B are tracked separately so deleted lines get A's label.
            var sections = Sections(diff);

            var hunks = new List<Hunk>();
            int k = 0, lastEnd = 0;
            while (k < diff.Count)
            {
                if (diff[k].Op == DiffOp.Equal) { k++; continue; }

                int start = Math.Max(lastEnd, k - context);
                int end = k;
                while (end < diff.Count)
                {
                    if (diff[end].Op != DiffOp.Equal) { end++; continue; }
                    int run = 0;
                    while (end + run < diff.Count && diff[end + run].Op == DiffOp.Equal) run++;
                    if (end + run < diff.Count && run <= 2 * context) { end += run; continue; }
                    end = Math.Min(diff.Count, end + context);
                    break;
                }

                // Label the hunk with B's section if it has added lines, otherwise A's.
                string section = sections[k];
                for (int i = k; i < end; i++)
                    if (diff[i].Op == DiffOp.Insert) { section = sections[i]; break; }
                var hunk = new Hunk { Start = start, End = end, Section = section };
                for (int i = start; i < end; i++)
                {
                    DiffLine d = diff[i];
                    if (d.Op != DiffOp.Insert) { if (hunk.OldCount == 0) hunk.OldStart = d.OldNo; hunk.OldCount++; }
                    if (d.Op != DiffOp.Delete) { if (hunk.NewCount == 0) hunk.NewStart = d.NewNo; hunk.NewCount++; }
                }
                if (hunk.OldCount == 0) hunk.OldStart = LastNumber(diff, start, true);
                if (hunk.NewCount == 0) hunk.NewStart = LastNumber(diff, start, false);
                hunks.Add(hunk);
                k = lastEnd = end;
            }
            return hunks;
        }

        public static string[] Sections(List<DiffLine> diff)
        {
            var sections = new string[diff.Count];
            string inA = "", inB = "";
            int networkA = 0, networkB = 0;
            for (int i = 0; i < diff.Count; i++)
            {
                string label = SectionLabel(diff[i].Text);
                if (label != null)
                {
                    bool network = label.StartsWith("Network", StringComparison.Ordinal);
                    string rest = network ? label.Substring("Network".Length) : "";
                    if (diff[i].Op != DiffOp.Insert)
                        inA = network ? "Network " + (++networkA) + rest : label;
                    if (diff[i].Op != DiffOp.Delete)
                        inB = network ? "Network " + (++networkB) + rest : label;
                }
                sections[i] = diff[i].Op == DiffOp.Delete ? inA : inB;
            }
            return sections;
        }

        // Sections with changes, e.g. "Network 2: Interlock". When a network's
        // title changed, only its new title is listed.
        public static List<string> ChangedSections(List<DiffLine> diff)
        {
            string[] sections = Sections(diff);
            var inB = new List<string>();
            var onlyInA = new List<string>();
            for (int i = 0; i < diff.Count; i++)
            {
                if (diff[i].Op == DiffOp.Equal || sections[i].Length == 0) continue;
                List<string> target = diff[i].Op == DiffOp.Delete ? onlyInA : inB;
                if (!target.Contains(sections[i])) target.Add(sections[i]);
            }
            var keysInB = new HashSet<string>(inB.Select(SectionKey));
            inB.AddRange(onlyInA.Where(s => !keysInB.Contains(SectionKey(s)) && !inB.Contains(s)));
            return inB;
        }

        static string SectionKey(string section)
        {
            int colon = section.IndexOf(':');
            return colon < 0 ? section : section.Substring(0, colon);
        }

        static int LastNumber(List<DiffLine> diff, int before, bool old)
        {
            for (int i = before - 1; i >= 0; i--)
            {
                int n = old ? diff[i].OldNo : diff[i].NewNo;
                if (n > 0) return n;
            }
            return 0;
        }

        static string SectionLabel(string line)
        {
            string t = line.Trim();
            if (!t.StartsWith("<!-- ", StringComparison.Ordinal) || !t.EndsWith(" -->", StringComparison.Ordinal))
                return null;
            string inner = t.Substring(5, t.Length - 9).Trim();
            bool network = inner == "Network" || inner.StartsWith("Network:", StringComparison.Ordinal);
            return network || inner == "Block interface" ? inner : null;
        }
    }

    // ------------------------------------------------------------------ report

    static class Report
    {
        const int MaxDiffRowsInHtml = 2500;

        class Counts
        {
            public int Changed, Moved, Added, Removed, NotCompared, Unchanged;
            public int Total { get { return Changed + Moved + Added + Removed + NotCompared + Unchanged; } }
        }

        public static string Write(string reportDir, string labelA, string labelB, List<CompareItem> items)
        {
            string html = Path.Combine(reportDir, "report.html");
            File.WriteAllText(html, Html(labelA, labelB, items), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(reportDir, "changes.diff"), DiffText(labelA, labelB, items), new UTF8Encoding(false));
            return html;
        }

        public static string ConsoleSummary(List<CompareItem> items)
        {
            var sb = new StringBuilder();
            foreach (string category in Comparer.CategoryOrder)
            {
                Counts c = Count(items, category);
                if (c.Total == 0) continue;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-16}{1} changed, {2} moved, {3} added, {4} removed, {5} not compared, {6} unchanged",
                    Plural(category) + ":", c.Changed, c.Moved, c.Added, c.Removed, c.NotCompared, c.Unchanged));
            }
            return sb.ToString().TrimEnd();
        }

        static Counts Count(List<CompareItem> items, string category)
        {
            var c = new Counts();
            foreach (CompareItem i in items.Where(i => i.Category == category))
            {
                switch (i.Status)
                {
                    case ItemStatus.Changed:
                    case ItemStatus.MovedAndChanged: c.Changed++; break;
                    case ItemStatus.Moved: c.Moved++; break;
                    case ItemStatus.Added: c.Added++; break;
                    case ItemStatus.Removed: c.Removed++; break;
                    case ItemStatus.NotCompared: c.NotCompared++; break;
                    default: c.Unchanged++; break;
                }
            }
            return c;
        }

        static List<CompareItem> Ordered(IEnumerable<CompareItem> items)
        {
            return items.OrderBy(i => (int)i.Status)
                        .ThenBy(i => i.Any.Folder, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(i => i.Any.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ---------------------------------------------------------- HTML

        static string Html(string labelA, string labelB, List<CompareItem> items)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n")
              .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
              .Append("<title>TIA comparison</title>\n<style>").Append(Css).Append("</style>\n</head>\n<body>\n<main>\n");

            sb.Append("<h1>TIA project comparison</h1>\n<p class=\"meta\"><b>A</b>&nbsp; ").Append(E(labelA))
              .Append("<br><b>B</b>&nbsp; ").Append(E(labelB))
              .Append("<br>Generated ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
              .Append("</p>\n");

            SummaryTable(sb, items);

            if (!items.Any(i => i.IsDifference))
                sb.Append("<p class=\"same\">No differences found.</p>\n");
            else
                sb.Append("<p class=\"tools\"><button type=\"button\" onclick=\"toggleAll(true)\">Expand all</button> ")
                  .Append("<button type=\"button\" onclick=\"toggleAll(false)\">Collapse all</button></p>\n");

            foreach (string category in Comparer.CategoryOrder)
                Section(sb, category, items);

            sb.Append("<p class=\"foot\">Export times, compile dates and internal IDs are ignored. ")
              .Append("SCL, STL, global DBs and PLC data types are compared as source text. ")
              .Append("LAD and FBD blocks are compared as exported XML, with changes labelled by network. ")
              .Append(E(InterfaceNote)).Append(' ')
              .Append("Tag tables are compared one line per tag. The same changes are in changes.diff as plain text.</p>\n")
              .Append("</main>\n<script>function toggleAll(o){document.querySelectorAll('details').forEach(function(d){d.open=o;});}</script>\n")
              .Append("</body>\n</html>\n");
            return sb.ToString();
        }

        static void SummaryTable(StringBuilder sb, List<CompareItem> items)
        {
            sb.Append("<table class=\"summary\">\n<tr><th></th><th>Changed</th><th>Moved</th><th>Added</th>")
              .Append("<th>Removed</th><th>Not compared</th><th>Unchanged</th></tr>\n");
            foreach (string category in Comparer.CategoryOrder)
            {
                Counts c = Count(items, category);
                if (c.Total == 0) continue;
                sb.Append("<tr><th>").Append(E(Plural(category))).Append("</th>");
                foreach (int n in new[] { c.Changed, c.Moved, c.Added, c.Removed, c.NotCompared })
                    sb.Append(n > 0 ? "<td class=\"hit\">" : "<td class=\"zero\">").Append(n).Append("</td>");
                sb.Append("<td class=\"zero\">").Append(c.Unchanged).Append("</td></tr>\n");
            }
            sb.Append("</table>\n");
        }

        static void Section(StringBuilder sb, string category, List<CompareItem> items)
        {
            List<CompareItem> list = Ordered(items.Where(i => i.Category == category && i.Status != ItemStatus.Unchanged));
            if (list.Count == 0) return;

            sb.Append("<h2>").Append(E(Plural(category))).Append("</h2>\n");
            foreach (CompareItem item in list.Where(i =>
                         i.Status == ItemStatus.Changed || i.Status == ItemStatus.MovedAndChanged || i.Status == ItemStatus.Moved))
                Item(sb, item);

            ListTable(sb, "Added in B", list.Where(i => i.Status == ItemStatus.Added));
            ListTable(sb, "Removed in B (only in A)", list.Where(i => i.Status == ItemStatus.Removed));
            ListTable(sb, "Not compared", list.Where(i => i.Status == ItemStatus.NotCompared));
        }

        static void Item(StringBuilder sb, CompareItem item)
        {
            ExportEntry e = item.B;
            sb.Append("<details>\n<summary>").Append(Badge(item.Status)).Append(" <b>").Append(E(e.Name)).Append("</b>");
            string info = Describe(e);
            if (info.Length > 0) sb.Append(" <span class=\"muted\">").Append(E(info)).Append("</span>");
            if (item.Diff != null)
                sb.Append(" <span class=\"stats\"><span class=\"add\">+").Append(item.LinesAdded)
                  .Append("</span> <span class=\"del\">−").Append(item.LinesRemoved).Append("</span></span>");
            if (item.Sections.Count > 0)
                sb.Append(" <span class=\"muted\">· ").Append(E(SectionsText(item.Sections))).Append("</span>");
            sb.Append("</summary>\n");

            if (item.Notes.Count > 0)
            {
                sb.Append("<ul class=\"notes\">");
                foreach (string note in item.Notes) sb.Append("<li>").Append(E(note)).Append("</li>");
                sb.Append("</ul>\n");
            }
            if (item.Diff != null) DiffTable(sb, item);
            sb.Append("</details>\n");
        }

        static void DiffTable(StringBuilder sb, CompareItem item)
        {
            sb.Append("<div class=\"files\">A/").Append(E(Slash(item.FileA))).Append(" → B/").Append(E(Slash(item.FileB))).Append("</div>\n");
            sb.Append("<div class=\"diffwrap\"><table class=\"diff\">\n");
            int rows = 0;
            foreach (Hunk h in item.Hunks)
            {
                if (rows >= MaxDiffRowsInHtml)
                {
                    sb.Append("<tr class=\"hunk\"><td colspan=\"3\">… the rest of this diff is in changes.diff</td></tr>\n");
                    break;
                }
                sb.Append("<tr class=\"hunk\"><td colspan=\"3\">").Append(E(h.Header())).Append("</td></tr>\n");
                for (int i = h.Start; i < h.End; i++, rows++)
                {
                    DiffLine d = item.Diff[i];
                    string cls = d.Op == DiffOp.Insert ? "ins" : d.Op == DiffOp.Delete ? "del" : "ctx";
                    string sign = d.Op == DiffOp.Insert ? "+" : d.Op == DiffOp.Delete ? "−" : " ";
                    sb.Append("<tr class=\"").Append(cls).Append("\"><td class=\"ln\">").Append(d.OldNo > 0 ? d.OldNo.ToString(CultureInfo.InvariantCulture) : "")
                      .Append("</td><td class=\"ln\">").Append(d.NewNo > 0 ? d.NewNo.ToString(CultureInfo.InvariantCulture) : "")
                      .Append("</td><td class=\"code\"><span class=\"sign\">").Append(sign).Append("</span>").Append(E(d.Text)).Append("</td></tr>\n");
                }
            }
            sb.Append("</table></div>\n");
        }

        static void ListTable(StringBuilder sb, string title, IEnumerable<CompareItem> items)
        {
            List<CompareItem> list = items.ToList();
            if (list.Count == 0) return;
            bool hasNotes = list.Any(i => i.Notes.Count > 0);
            sb.Append("<h3>").Append(E(title)).Append(" (").Append(list.Count).Append(")</h3>\n<div class=\"diffwrap\"><table class=\"list\">\n")
              .Append("<tr><th>Name</th><th>Details</th><th>Folder</th>").Append(hasNotes ? "<th>Note</th>" : "").Append("</tr>\n");
            foreach (CompareItem item in list)
            {
                ExportEntry e = item.Any;
                sb.Append("<tr><td>").Append(E(e.Name)).Append("</td><td>").Append(E(TypeInfo(e)))
                  .Append("</td><td>").Append(E(Util.ShowFolder(e.Folder))).Append("</td>");
                if (hasNotes) sb.Append("<td>").Append(E(string.Join("; ", item.Notes))).Append("</td>");
                sb.Append("</tr>\n");
            }
            sb.Append("</table></div>\n");
        }

        static string Badge(ItemStatus status)
        {
            switch (status)
            {
                case ItemStatus.Changed: return "<span class=\"badge changed\">Changed</span>";
                case ItemStatus.MovedAndChanged: return "<span class=\"badge changed\">Moved + changed</span>";
                case ItemStatus.Moved: return "<span class=\"badge moved\">Moved</span>";
                case ItemStatus.Added: return "<span class=\"badge added\">Added</span>";
                case ItemStatus.Removed: return "<span class=\"badge removed\">Removed</span>";
                default: return "<span class=\"badge skipped\">Not compared</span>";
            }
        }

        // ---------------------------------------------------------- plain text

        const string InterfaceNote =
            "In XML files the block interface is shown as SCL-like declarations, one line per variable; " +
            "{...} lists only settings that differ from the usual (non-retain, not a setpoint, " +
            "accessible, visible and writable from HMI). SCL networks are shown as their source text, and " +
            "FBD networks as SCL-like statements: AND/OR/XOR for the logic boxes, NOT for negated pins, " +
            "\"IF ... THEN x := TRUE\" for set and \"... := FALSE\" for reset, P_EDGE/N_EDGE(signal, memory bit) " +
            "for edges, and [B1] ... ENO(B1) where a box's ENO enables another box.";

        static string DiffText(string labelA, string labelB, List<CompareItem> items)
        {
            var sb = new StringBuilder();
            sb.AppendLine("TIA project comparison");
            sb.AppendLine("A: " + labelA);
            sb.AppendLine("B: " + labelB);
            sb.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine(ConsoleSummary(items));
            if (!items.Any(i => i.IsDifference)) { sb.AppendLine(); sb.AppendLine("No differences found."); }
            else { sb.AppendLine(); sb.AppendLine("# " + InterfaceNote); }

            foreach (string category in Comparer.CategoryOrder)
            {
                foreach (CompareItem item in Ordered(items.Where(i => i.Category == category && i.Status != ItemStatus.Unchanged)))
                {
                    ExportEntry e = item.Any;
                    sb.AppendLine();
                    sb.AppendLine("=== " + category + " \"" + e.Name + "\" (" + Describe(e) + "): " + StatusText(item.Status));
                    foreach (string note in item.Notes) sb.AppendLine("# " + note);
                    if (item.Diff == null) continue;
                    sb.AppendLine("--- A/" + Slash(item.FileA));
                    sb.AppendLine("+++ B/" + Slash(item.FileB));
                    foreach (Hunk h in item.Hunks)
                    {
                        sb.AppendLine(h.Header());
                        for (int i = h.Start; i < h.End; i++)
                        {
                            DiffLine d = item.Diff[i];
                            sb.Append(d.Op == DiffOp.Insert ? '+' : d.Op == DiffOp.Delete ? '-' : ' ').AppendLine(d.Text);
                        }
                    }
                }
            }
            return sb.ToString();
        }

        static string StatusText(ItemStatus status)
        {
            switch (status)
            {
                case ItemStatus.Changed: return "changed";
                case ItemStatus.MovedAndChanged: return "moved and changed";
                case ItemStatus.Moved: return "moved";
                case ItemStatus.Added: return "added in B";
                case ItemStatus.Removed: return "removed in B";
                default: return "not compared";
            }
        }

        // ---------------------------------------------------------- helpers

        static string Describe(ExportEntry e)
        {
            string info = TypeInfo(e);
            string folder = e.Category == "Hardware" ? "" : e.Folder;
            return info.Length > 0 && folder.Length > 0 ? info + " · " + folder : info + folder;
        }

        static string TypeInfo(ExportEntry e)
        {
            if (e.Category != "Block") return e.Type;
            string type = e.Type == "GlobalDB" ? "DB" : e.Type == "InstanceDB" ? "Instance DB" : e.Type == "ArrayDB" ? "Array DB" : e.Type;
            string text = (type + " " + e.Number).Trim();
            if (e.Language.Length > 0 && e.Language != "DB") text += " · " + e.Language;
            return text;
        }

        static string SectionsText(List<string> sections)
        {
            const int max = 6;
            string text = string.Join(", ", sections.Take(max));
            return sections.Count > max ? text + " and " + (sections.Count - max) + " more" : text;
        }

        static string Plural(string category)
        {
            return category == "Hardware" ? "Hardware" : category + "s";
        }

        static string Slash(string path)
        {
            return path.Replace('\\', '/');
        }

        static string E(string s)
        {
            return WebUtility.HtmlEncode(s ?? "");
        }

        const string Css = @"
:root { color-scheme: light dark; --bg:#ffffff; --fg:#1f2328; --muted:#59636e; --line:#d1d9e0; --panel:#f6f8fa;
  --add:#e6ffec; --add-fg:#1a7f37; --del:#ffebe9; --del-fg:#cf222e; --hunk:#ddf4ff;
  --changed:#9a6700; --moved:#0969da; --skipped:#59636e; }
@media (prefers-color-scheme: dark) { :root { --bg:#0d1117; --fg:#e6edf3; --muted:#9198a1; --line:#3d444d; --panel:#151b23;
  --add:#12261e; --add-fg:#3fb950; --del:#25171c; --del-fg:#f85149; --hunk:#121d2f;
  --changed:#d29922; --moved:#4493f8; --skipped:#9198a1; } }
* { box-sizing: border-box; }
body { margin: 0; padding: 24px; background: var(--bg); color: var(--fg);
  font: 14px/1.5 'Segoe UI', system-ui, -apple-system, sans-serif; }
main { max-width: 1280px; margin: 0 auto; }
h1 { font-size: 22px; margin: 0 0 8px; }
h2 { font-size: 18px; margin: 32px 0 10px; padding-bottom: 4px; border-bottom: 1px solid var(--line); }
h3 { font-size: 14px; margin: 18px 0 6px; }
.meta, .muted, .foot { color: var(--muted); }
.foot { margin-top: 40px; font-size: 12px; }
.same { font-size: 16px; color: var(--add-fg); }
table.summary, table.list { border-collapse: collapse; margin: 8px 0 12px; }
table.summary th, table.summary td, table.list th, table.list td { border: 1px solid var(--line); padding: 4px 12px; text-align: left; }
table.summary td { text-align: right; min-width: 70px; }
td.zero { color: var(--muted); }
td.hit { font-weight: 600; }
button { font: inherit; padding: 3px 10px; border: 1px solid var(--line); border-radius: 6px; background: var(--panel); color: var(--fg); cursor: pointer; }
details { border: 1px solid var(--line); border-radius: 6px; margin: 6px 0; }
summary { padding: 6px 10px; background: var(--panel); border-radius: 6px; cursor: pointer; }
details[open] summary { border-bottom: 1px solid var(--line); border-radius: 6px 6px 0 0; }
.badge { display: inline-block; min-width: 64px; padding: 0 8px; border: 1px solid currentColor; border-radius: 10px;
  font-size: 12px; text-align: center; }
.badge.changed { color: var(--changed); } .badge.moved { color: var(--moved); }
.badge.added { color: var(--add-fg); } .badge.removed { color: var(--del-fg); } .badge.skipped { color: var(--skipped); }
.stats { margin-left: 6px; font-family: Consolas, 'Cascadia Mono', monospace; font-size: 12px; }
.stats .add { color: var(--add-fg); } .stats .del { color: var(--del-fg); }
.notes { margin: 8px 0; padding: 0 12px 0 32px; color: var(--muted); }
.files { padding: 6px 10px; color: var(--muted); font: 12px Consolas, 'Cascadia Mono', monospace; }
.diffwrap { overflow-x: auto; }
table.diff { border-collapse: collapse; width: 100%; font: 12px/1.45 Consolas, 'Cascadia Mono', monospace; }
table.diff td { padding: 0 8px; white-space: pre; vertical-align: top; }
table.diff td.ln { width: 1%; text-align: right; color: var(--muted); user-select: none; }
table.diff .sign { display: inline-block; width: 14px; user-select: none; }
tr.ins td { background: var(--add); } tr.del td { background: var(--del); }
tr.hunk td { background: var(--hunk); color: var(--muted); padding: 2px 8px; }
";
    }
}
