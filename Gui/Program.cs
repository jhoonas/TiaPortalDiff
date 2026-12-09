// TiaPortalDiffGui: a window for TiaPortalDiff.exe. Choose two TIA Portal projects and a
// folder, click Compare. The work is done by "TiaPortalDiff.exe compare", which this program
// runs without a console window and whose output it shows.
//
//   TiaPortalDiffGui.exe                        open the window
//   TiaPortalDiffGui.exe <project>              open it with project A chosen
//   TiaPortalDiffGui.exe <project> <project>    open it with both chosen, the older one as A
//                                               (also what happens when projects are dropped on the icon)

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TiaPortalDiff.Gui
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch (EntryPointNotFoundException) { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // An unexpected error shows a plain message instead of the .NET crash dialog.
            Application.ThreadException += (s, e) =>
                MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message,
                                "TIA Portal Diff", MessageBoxButtons.OK, MessageBoxIcon.Error);

            string[] projects = OlderFirst(args.Where(IsProjectFile).Select(Path.GetFullPath).Take(2));
            Application.Run(new CompareWindow(projects.ElementAtOrDefault(0), projects.ElementAtOrDefault(1)));
            return 0;
        }

        public static bool IsProjectFile(string path)
        {
            string ext;
            try { ext = Path.GetExtension(path.Trim().Trim('"')).ToLowerInvariant(); }
            catch (ArgumentException) { return false; }
            return ext == ".ap18" || ext == ".zap18" || ext == ".ap20" || ext == ".zap20";
        }

        // Two projects dropped together come in no particular order: the older file is A.
        public static string[] OlderFirst(System.Collections.Generic.IEnumerable<string> paths)
        {
            return paths.OrderBy(p => { try { return File.GetLastWriteTime(p); } catch (Exception) { return DateTime.MaxValue; } })
                        .ToArray();
        }

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();
    }
}
