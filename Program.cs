// TiaPortalDiff: export and compare TIA Portal V18 projects with TIA Portal Openness.
//
//   TiaPortalDiff.exe                                    choose two projects in dialogs and compare them
//   TiaPortalDiff.exe compare <project A> <project B> [report folder root]
//   TiaPortalDiff.exe export  <project> <output folder>
//   TiaPortalDiff.exe diff    <export folder A> <export folder B> <report folder>
//
// A project is an .ap18 file or a .zap18 archive. Archives are retrieved into a
// temporary folder first. Projects are always closed without saving.
//
// "compare" exports both projects into <root>\<A>_vs_<B>_<time>\A and \B and
// writes report.html (for people) and changes.diff (a plain-text unified diff).
// "diff" compares two existing export folders without starting TIA Portal.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Cax;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace TiaPortalDiff
{
    static class Program
    {
        // Folder that holds Siemens.Engineering.dll for V18.
        const string ApiDir = @"C:\Program Files\Siemens\Automation\Portal V18\PublicAPI\V18";

        // Where "compare" writes its reports unless you give another folder: Documents\TiaPortalDiff.
        static readonly string DefaultReportRoot =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TiaPortalDiff");

        // Where the file dialogs start, if the folder exists: Documents\Automation,
        // the default project folder of TIA Portal.
        static readonly string ProjectsFolder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Automation");

        [STAThread]
        static int Main(string[] args)
        {
            // Load Siemens assemblies from the TIA install folder, not from bin.
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                string path = Path.Combine(ApiDir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };

            if (args.Length == 0)
                return Interactive();

            try
            {
                string mode = args[0].ToLowerInvariant();
                if (mode == "compare" && (args.Length == 3 || args.Length == 4))
                    return CompareProjects(args[1], args[2], args.Length == 4 ? args[3] : DefaultReportRoot);
                if (mode == "export" && args.Length == 3)
                    return ExportProject(args[1], args[2]);
                if (mode == "diff" && args.Length == 4)
                    return DiffExports(args[1], args[2], args[3]);

                PrintUsage();
                return 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex.Message);
                return 2;
            }
        }

        static void PrintUsage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  TiaPortalDiff.exe                                     choose two projects and compare them");
            Console.WriteLine("  TiaPortalDiff.exe compare <project A> <project B> [report folder root]");
            Console.WriteLine("  TiaPortalDiff.exe export  <project> <output folder>");
            Console.WriteLine("  TiaPortalDiff.exe diff    <export folder A> <export folder B> <report folder>");
            Console.WriteLine("A project is an .ap18 file or a .zap18 archive.");
        }

        // Started without arguments, for example by double-clicking the exe.
        static int Interactive()
        {
            int result = 1;
            try
            {
                Console.WriteLine("Choose project A (usually the older version)...");
                string a = PickProject("Choose project A (usually the older version)");
                if (a == null) { Console.WriteLine("Cancelled."); return 1; }
                Console.WriteLine("Choose project B (usually the newer version)...");
                string b = PickProject("Choose project B (usually the newer version)");
                if (b == null) { Console.WriteLine("Cancelled."); return 1; }

                result = CompareProjects(a, b, DefaultReportRoot);
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex.Message);
                result = 2;
            }
            finally
            {
                Console.WriteLine();
                Console.WriteLine("Press Enter to close this window.");
                Console.ReadLine();
            }
            return result;
        }

        static string PickProject(string title)
        {
            using (var dialog = new System.Windows.Forms.OpenFileDialog())
            {
                dialog.Title = title;
                dialog.Filter = "TIA Portal V18 project or archive (*.ap18;*.zap18)|*.ap18;*.zap18";
                if (Directory.Exists(ProjectsFolder)) dialog.InitialDirectory = ProjectsFolder;
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.FileName : null;
            }
        }

        static int CompareProjects(string projectA, string projectB, string reportRoot)
        {
            CheckProject(projectA);
            CheckProject(projectB);

            string name = Util.Safe(Path.GetFileNameWithoutExtension(projectA) + "_vs_" +
                                    Path.GetFileNameWithoutExtension(projectB) + "_" +
                                    DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            string reportDir = Path.Combine(Path.GetFullPath(reportRoot), name);
            string dirA = Path.Combine(reportDir, "A");
            string dirB = Path.Combine(reportDir, "B");
            Directory.CreateDirectory(reportDir);

            Console.WriteLine("A: " + projectA);
            Console.WriteLine("B: " + projectB);
            int failures = Exporter.ExportProjects(new[] { projectA, projectB }, new[] { dirA, dirB });
            if (failures > 0)
                Console.WriteLine(failures + " export(s) failed. Those objects are listed as not compared.");

            string report = WriteReport(projectA, projectB, dirA, dirB, reportDir);
            OpenInBrowser(report);
            return 0;
        }

        static int ExportProject(string project, string outDir)
        {
            CheckProject(project);
            outDir = Path.GetFullPath(outDir);
            if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
            {
                Console.WriteLine("The output folder must be empty or not exist yet: " + outDir);
                return 1;
            }
            int failures = Exporter.ExportProjects(new[] { project }, new[] { outDir });
            Console.WriteLine(failures == 0
                ? "Done, no failures."
                : "Done, with " + failures + " failure(s). See the FAIL lines above.");
            return failures == 0 ? 0 : 3;
        }

        static int DiffExports(string dirA, string dirB, string reportDir)
        {
            dirA = Path.GetFullPath(dirA);
            dirB = Path.GetFullPath(dirB);
            reportDir = Path.GetFullPath(reportDir);
            Directory.CreateDirectory(reportDir);
            string report = WriteReport(dirA, dirB, dirA, dirB, reportDir);
            OpenInBrowser(report);
            return 0;
        }

        static string WriteReport(string labelA, string labelB, string dirA, string dirB, string reportDir)
        {
            Console.WriteLine("Comparing...");
            List<CompareItem> items = Comparer.Compare(dirA, dirB);
            string report = Report.Write(reportDir, labelA, labelB, items);
            Console.WriteLine();
            Console.WriteLine(Report.ConsoleSummary(items));
            Console.WriteLine();
            Console.WriteLine("Report:     " + report);
            Console.WriteLine("Plain text: " + Path.Combine(reportDir, "changes.diff"));
            return report;
        }

        static void CheckProject(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("Project not found: " + path);
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".ap18" && ext != ".zap18")
                throw new ArgumentException("Expected an .ap18 project or a .zap18 archive: " + path);
        }

        static void OpenInBrowser(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { Console.WriteLine("Could not open the report automatically: " + ex.Message); }
        }
    }

    // Collects what one project export produced.
    class ExportRun
    {
        public readonly string Root;
        public readonly List<ExportEntry> Entries = new List<ExportEntry>();
        public int Failures;

        public ExportRun(string root)
        {
            Root = Path.GetFullPath(root);
        }

        public string Relative(string path)
        {
            string full = Path.GetFullPath(path);
            return full.StartsWith(Root, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(Root.Length).TrimStart('\\', '/')
                : full;
        }

        public bool Try(string what, Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                Failures++;
                Console.WriteLine("FAIL " + what + ": " + ex.Message.Trim());
                return false;
            }
        }

        public static string StatusOf(ExportEntry e, bool wantsSource)
        {
            bool xml = e.XmlFile.Length > 0, source = e.SourceFile.Length > 0;
            if (xml && (source || !wantsSource)) return "exported";
            return xml || source ? "partly exported" : "failed";
        }
    }

    // Everything that uses the Siemens API is in this class.
    static class Exporter
    {
        // Exports each project into its folder with one TIA Portal instance.
        // Returns the number of objects that failed to export.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int ExportProjects(string[] projects, string[] outDirs)
        {
            int failures = 0;
            Console.WriteLine("Starting TIA Portal V18 without user interface (this can take a minute)...");
            using (TiaPortal tia = new TiaPortal(TiaPortalMode.WithoutUserInterface))
            {
                for (int i = 0; i < projects.Length; i++)
                    failures += ExportProject(tia, projects[i], outDirs[i]);
            }
            return failures;
        }

        static int ExportProject(TiaPortal tia, string projectPath, string outDir)
        {
            var run = new ExportRun(outDir);
            Directory.CreateDirectory(run.Root);

            string retrieveDir = null;
            Project project = null;
            try
            {
                if (Path.GetExtension(projectPath).Equals(".zap18", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("Retrieving archive " + projectPath + " ...");
                    retrieveDir = NewRetrieveDir();
                    try
                    {
                        project = tia.Projects.Retrieve(new FileInfo(projectPath), new DirectoryInfo(retrieveDir));
                    }
                    catch (Exception ex)
                    {
                        // Seen once with an archive that contains another .zap18: "Access to the path
                        // ... was denied" right after extracting. The same archive retrieved fine
                        // on the next try, so try once more before giving up.
                        Console.WriteLine("Retrieve failed, trying once more in 15 s: " + ex.Message.Trim());
                        Util.TryDeleteDirectory(retrieveDir);
                        System.Threading.Thread.Sleep(15000);
                        retrieveDir = NewRetrieveDir();
                        project = tia.Projects.Retrieve(new FileInfo(projectPath), new DirectoryInfo(retrieveDir));
                    }
                }
                else
                {
                    Console.WriteLine("Opening " + projectPath + " ...");
                    project = tia.Projects.Open(new FileInfo(projectPath));
                }

                Console.WriteLine("Exporting project '" + project.Name + "' to " + run.Root);
                foreach (Device device in AllDevices(project))
                {
                    foreach (PlcSoftware plc in FindPlcs(device.DeviceItems))
                    {
                        Console.WriteLine("PLC '" + plc.Name + "'");
                        string plcDir = Path.Combine(run.Root, Util.Safe(plc.Name));
                        ExportBlocks(run, plc, plc.BlockGroup, Path.Combine(plcDir, "Blocks"), "");
                        ExportTypes(run, plc, plc.TypeGroup, Path.Combine(plcDir, "Types"), "");
                        ExportTags(run, plc, plc.TagTableGroup, Path.Combine(plcDir, "Tags"), "");
                    }
                }
                ExportHardware(run, project);
                ExportIndex.Write(run.Root, run.Entries);
            }
            finally
            {
                if (project != null) project.Close(); // close without saving: exporting changes nothing
                if (retrieveDir != null) Util.TryDeleteDirectory(retrieveDir); // also after a failed retrieve
            }
            return run.Failures;
        }

        static string NewRetrieveDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "TiaPortalDiff", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void ExportBlocks(ExportRun run, PlcSoftware plc, PlcBlockGroup group, string dir, string folder)
        {
            Console.WriteLine("  Blocks: " + Util.ShowFolder(folder));
            Directory.CreateDirectory(dir);
            foreach (PlcBlock block in group.Blocks)
            {
                var entry = new ExportEntry
                {
                    Category = "Block",
                    Plc = plc.Name,
                    Folder = folder,
                    Name = block.Name,
                    Type = block.GetType().Name,
                    Number = Get(() => block.Number.ToString(CultureInfo.InvariantCulture)),
                    Language = Get(() => block.ProgrammingLanguage.ToString())
                };

                if (block.IsKnowHowProtected)
                {
                    entry.Status = "protected";
                }
                else
                {
                    string baseName = Path.Combine(dir, Util.Safe(block.Name));
                    string ext = SourceExtension(block);
                    if (run.Try(block.Name + " (xml)", () =>
                            block.Export(new FileInfo(baseName + ".xml"), ExportOptions.WithDefaults)))
                        entry.XmlFile = run.Relative(baseName + ".xml");
                    if (ext != null && run.Try(block.Name + " (" + ext + ")", () =>
                            plc.ExternalSourceGroup.GenerateSource(new[] { block },
                                new FileInfo(baseName + ext), GenerateOptions.None)))
                        entry.SourceFile = run.Relative(baseName + ext);
                    entry.Status = ExportRun.StatusOf(entry, ext != null);
                }
                run.Entries.Add(entry);
            }

            foreach (PlcBlockUserGroup sub in group.Groups)
                ExportBlocks(run, plc, sub, Path.Combine(dir, Util.Safe(sub.Name)), Util.SubFolder(folder, sub.Name));
        }

        // Text sources TIA V18 can generate. LAD, FBD and GRAPH blocks stay XML only.
        static string SourceExtension(PlcBlock block)
        {
            if (block is GlobalDB) return ".db";
            if (block is DataBlock) return null; // instance DBs: the XML is enough
            if (block.ProgrammingLanguage == ProgrammingLanguage.SCL) return ".scl";
            if (block.ProgrammingLanguage == ProgrammingLanguage.STL) return ".awl";
            return null;
        }

        static void ExportTypes(ExportRun run, PlcSoftware plc, PlcTypeGroup group, string dir, string folder)
        {
            Directory.CreateDirectory(dir);
            foreach (PlcType type in group.Types)
            {
                var entry = new ExportEntry
                {
                    Category = "PLC data type", Plc = plc.Name, Folder = folder, Name = type.Name, Type = "UDT"
                };
                string baseName = Path.Combine(dir, Util.Safe(type.Name));
                if (run.Try(type.Name + " (xml)", () =>
                        type.Export(new FileInfo(baseName + ".xml"), ExportOptions.WithDefaults)))
                    entry.XmlFile = run.Relative(baseName + ".xml");
                if (run.Try(type.Name + " (.udt)", () =>
                        plc.ExternalSourceGroup.GenerateSource(new[] { type },
                            new FileInfo(baseName + ".udt"), GenerateOptions.None)))
                    entry.SourceFile = run.Relative(baseName + ".udt");
                entry.Status = ExportRun.StatusOf(entry, true);
                run.Entries.Add(entry);
            }
            foreach (PlcTypeUserGroup sub in group.Groups)
                ExportTypes(run, plc, sub, Path.Combine(dir, Util.Safe(sub.Name)), Util.SubFolder(folder, sub.Name));
        }

        static void ExportTags(ExportRun run, PlcSoftware plc, PlcTagTableGroup group, string dir, string folder)
        {
            Directory.CreateDirectory(dir);
            foreach (PlcTagTable table in group.TagTables)
            {
                var entry = new ExportEntry
                {
                    Category = "Tag table", Plc = plc.Name, Folder = folder, Name = table.Name, Type = "Tag table"
                };
                string file = Path.Combine(dir, Util.Safe(table.Name) + ".xml");
                if (run.Try(table.Name + " (tags)", () => table.Export(new FileInfo(file), ExportOptions.WithDefaults)))
                    entry.XmlFile = run.Relative(file);
                entry.Status = ExportRun.StatusOf(entry, false);
                run.Entries.Add(entry);
            }
            foreach (PlcTagTableUserGroup sub in group.Groups)
                ExportTags(run, plc, sub, Path.Combine(dir, Util.Safe(sub.Name)), Util.SubFolder(folder, sub.Name));
        }

        // Whole-project hardware configuration as AutomationML.
        static void ExportHardware(ExportRun run, Project project)
        {
            Console.WriteLine("Exporting hardware configuration (AML)...");
            string aml = Path.Combine(run.Root, "Hardware.aml");
            var entry = new ExportEntry { Category = "Hardware", Name = "Hardware configuration", Type = "AML" };
            if (run.Try("hardware (aml)", () =>
                {
                    CaxProvider cax = project.GetService<CaxProvider>();
                    if (cax == null) throw new InvalidOperationException("CAx export is not available.");
                    cax.Export(project, new FileInfo(aml), new FileInfo(Path.Combine(run.Root, "Hardware_export.log")));
                    if (!File.Exists(aml)) throw new IOException("No AML file was written. See Hardware_export.log.");
                }))
                entry.XmlFile = run.Relative(aml);
            entry.Status = ExportRun.StatusOf(entry, false);
            run.Entries.Add(entry);
        }

        // Devices can sit at the top level or inside device folders.
        static IEnumerable<Device> AllDevices(Project project)
        {
            foreach (Device d in project.Devices) yield return d;
            foreach (DeviceUserGroup g in project.DeviceGroups)
                foreach (Device d in DevicesInGroup(g)) yield return d;
        }

        static IEnumerable<Device> DevicesInGroup(DeviceUserGroup group)
        {
            foreach (Device d in group.Devices) yield return d;
            foreach (DeviceUserGroup sub in group.Groups)
                foreach (Device d in DevicesInGroup(sub)) yield return d;
        }

        // The PLC software hangs off the CPU's device item, which can be nested.
        static IEnumerable<PlcSoftware> FindPlcs(DeviceItemComposition items)
        {
            foreach (DeviceItem item in items)
            {
                SoftwareContainer container = item.GetService<SoftwareContainer>();
                PlcSoftware plc = container != null ? container.Software as PlcSoftware : null;
                if (plc != null) yield return plc;
                foreach (PlcSoftware nested in FindPlcs(item.DeviceItems)) yield return nested;
            }
        }

        static string Get(Func<string> read)
        {
            try { return read(); } catch { return "?"; }
        }
    }
}
