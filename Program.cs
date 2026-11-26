// TiaPortalDiff: export and compare two TIA Portal V18 projects with TIA Portal Openness.
//
//   TiaPortalDiff.exe                                     choose two projects in dialogs and compare them
//   TiaPortalDiff.exe compare <project A> <project B> [report folder root]
//   TiaPortalDiff.exe export  <project> <output folder>
//   TiaPortalDiff.exe diff    <export folder A> <export folder B> <report folder>
//
// A project is an .ap18 file or a .zap18 archive. "compare" exports both projects in one
// TIA Portal session into <root>\<A>_vs_<B>_<time>\A and \B, then compares the exports and
// writes report.html (for people) and changes.diff (a plain-text unified diff). "diff"
// compares two existing export folders and doesn't need TIA Portal.
//
// The exporter is in Export\, a copy of TiaPortalExport (https://github.com/jhoonas/TiaPortalExport).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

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
            projectA = Path.GetFullPath(projectA);
            projectB = Path.GetFullPath(projectB);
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

            // Both projects in one TIA Portal session.
            int failures = TiaPortalExport.Exporter.ExportProjects(new[] { projectA, projectB }, new[] { dirA, dirB });
            if (failures > 0)
                Console.WriteLine(failures + " object(s) failed to export. They are listed as not compared.");

            string report = WriteReport(projectA, projectB, dirA, dirB, reportDir);
            OpenInBrowser(report);
            return 0;
        }

        static int ExportProject(string project, string outDir)
        {
            project = Path.GetFullPath(project);
            CheckProject(project);
            outDir = Path.GetFullPath(outDir);
            if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
            {
                Console.WriteLine("The output folder must be empty or not exist yet: " + outDir);
                return 1;
            }
            int failures = TiaPortalExport.Exporter.ExportProjects(new[] { project }, new[] { outDir });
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
}
