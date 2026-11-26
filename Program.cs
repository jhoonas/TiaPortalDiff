// TiaPortalDiff: compare two TIA Portal V18 projects.
//
//   TiaPortalDiff.exe                                     choose two projects in dialogs and compare them
//   TiaPortalDiff.exe compare <project A> <project B> [report folder root]
//   TiaPortalDiff.exe diff    <export folder A> <export folder B> <report folder>
//
// A project is an .ap18 file or a .zap18 archive. "compare" runs TiaPortalExport.exe
// (https://github.com/jhoonas/TiaPortalExport) to export both projects into
// <root>\<A>_vs_<B>_<time>\A and \B, then compares the exports and writes report.html
// (for people) and changes.diff (a plain-text unified diff). "diff" compares two
// existing export folders and doesn't need TIA Portal.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TiaPortalDiff
{
    static class Program
    {
        // The exporter, looked for next to TiaPortalDiff.exe and then on the PATH.
        const string ExporterExe = "TiaPortalExport.exe";
        const string ExporterUrl = "https://github.com/jhoonas/TiaPortalExport";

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
            if (args.Length == 0)
                return Interactive();

            try
            {
                string mode = args[0].ToLowerInvariant();
                if (mode == "compare" && (args.Length == 3 || args.Length == 4))
                    return CompareProjects(args[1], args[2], args.Length == 4 ? args[3] : DefaultReportRoot);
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
            Console.WriteLine("  TiaPortalDiff.exe diff    <export folder A> <export folder B> <report folder>");
            Console.WriteLine("A project is an .ap18 file or a .zap18 archive. \"compare\" needs " + ExporterExe + ".");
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
            string exporter = FindExporter();

            string name = Util.Safe(Path.GetFileNameWithoutExtension(projectA) + "_vs_" +
                                    Path.GetFileNameWithoutExtension(projectB) + "_" +
                                    DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            string reportDir = Path.Combine(Path.GetFullPath(reportRoot), name);
            string dirA = Path.Combine(reportDir, "A");
            string dirB = Path.Combine(reportDir, "B");
            Directory.CreateDirectory(reportDir);

            Console.WriteLine("A: " + projectA);
            Console.WriteLine("B: " + projectB);

            // Both projects in one exporter run, so TIA Portal starts only once.
            int exit = Run(exporter, projectA, dirA, projectB, dirB);
            if (exit == 3)
            {
                Console.WriteLine("Some objects failed to export. They are listed as not compared.");
            }
            else if (exit != 0)
            {
                Console.WriteLine(ExporterExe + " stopped with exit code " + exit + ", so there is nothing to compare.");
                return 2;
            }

            string report = WriteReport(projectA, projectB, dirA, dirB, reportDir);
            OpenInBrowser(report);
            return 0;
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

        static string FindExporter()
        {
            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ExporterExe);
            if (File.Exists(local)) return local;
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    string path = Path.Combine(dir.Trim().Trim('"'), ExporterExe);
                    if (dir.Trim().Length > 0 && File.Exists(path)) return path;
                }
                catch (ArgumentException) { /* invalid PATH entry */ }
            }
            throw new FileNotFoundException(ExporterExe + " was not found next to TiaPortalDiff.exe or on the PATH. " +
                                            "Get it from " + ExporterUrl + ".");
        }

        // Runs a program in this console window and waits for it.
        static int Run(string exe, params string[] args)
        {
            var info = new ProcessStartInfo(exe, string.Join(" ", args.Select(QuoteArgument)))
            {
                UseShellExecute = false
            };
            using (Process process = Process.Start(info))
            {
                process.WaitForExit();
                return process.ExitCode;
            }
        }

        // Quotes one command-line argument the way the C runtime parses it back.
        static string QuoteArgument(string arg)
        {
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                sb.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
                sb.Append(c);
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            return sb.Append('"').ToString();
        }

        static void OpenInBrowser(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { Console.WriteLine("Could not open the report automatically: " + ex.Message); }
        }
    }
}
