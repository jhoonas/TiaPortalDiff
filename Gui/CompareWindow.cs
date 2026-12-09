// The window: choose project A and B and a report folder, then compare. The work runs in
// "TiaPortalDiff.exe compare" (next to this program) without a console window; its output
// lines are shown in the log and drive the status line.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace TiaPortalDiff.Gui
{
    sealed class CompareWindow : Form
    {
        const string ToolExe = "TiaPortalDiff.exe";

        // "Blocks:         2 changed, 0 moved, 0 added, 0 removed, 6 not compared, 407 unchanged"
        static readonly Regex SummaryLine = new Regex(
            @"^(Blocks|PLC data types|Tag tables|Hardware):\s+(\d+) changed, (\d+) moved, (\d+) added, (\d+) removed, (\d+) not compared, (\d+) unchanged");

        readonly TextBox projectABox = new TextBox();
        readonly TextBox projectBBox = new TextBox();
        readonly TextBox folderBox = new TextBox();
        readonly Label targetLabel = new Label();
        readonly Button compareButton = new Button();
        readonly ProgressBar progress = new ProgressBar();
        readonly Label statusLabel = new Label();
        readonly TextBox logBox = new TextBox();
        readonly Button openReportButton = new Button();
        readonly Button openFolderButton = new Button();
        readonly Button browseAButton = new Button();
        readonly Button browseBButton = new Button();
        readonly Button browseFolderButton = new Button();
        readonly Button swapButton = new Button();
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();

        readonly Settings settings = Settings.Load();
        string reportPath;    // report.html of the running or last compare, from the tool's output
        string phase = "";
        string lastError;     // last "ERROR:" line
        string exportFailures;  // "N object(s) failed to export" line
        int projectsOpened;   // 1 while project A is exported, 2 for B
        readonly List<string> differences = new List<string>();
        int differenceCount;
        DateTime started;
        bool running;

        public CompareWindow(string projectA, string projectB)
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            Text = "TIA Portal Diff";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (ArgumentException) { }
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(780, 580);
            MinimumSize = new Size(580, 460);

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            // Projects A and B
            grid.Controls.Add(FieldLabel("Project A (older)"), 0, 0);
            projectABox.Dock = DockStyle.Fill;
            grid.Controls.Add(projectABox, 1, 0);
            SetupButton(browseAButton, "Browse…", () => BrowseProject(projectABox, "Choose project A (usually the older version)"));
            grid.Controls.Add(browseAButton, 2, 0);

            grid.Controls.Add(FieldLabel("Project B (newer)"), 0, 1);
            projectBBox.Dock = DockStyle.Fill;
            grid.Controls.Add(projectBBox, 1, 1);
            SetupButton(browseBButton, "Browse…", () => BrowseProject(projectBBox, "Choose project B (usually the newer version)"));
            grid.Controls.Add(browseBButton, 2, 1);

            SetupButton(swapButton, "Swap A ↔ B", SwapProjects);
            grid.Controls.Add(swapButton, 2, 2);

            // Report folder
            grid.Controls.Add(FieldLabel("Save reports in"), 0, 3);
            folderBox.Dock = DockStyle.Fill;
            grid.Controls.Add(folderBox, 1, 3);
            SetupButton(browseFolderButton, "Browse…", BrowseFolder);
            grid.Controls.Add(browseFolderButton, 2, 3);

            // Where the report goes, and what happens to the projects
            targetLabel.AutoSize = true;
            targetLabel.ForeColor = SystemColors.GrayText;
            targetLabel.Margin = new Padding(3, 2, 3, 2);
            grid.Controls.Add(targetLabel, 1, 4);
            grid.SetColumnSpan(targetLabel, 2);
            var note = new Label
            {
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(3, 2, 3, 10),
                Text = "Both projects are opened in the background and closed without saving, so they are not changed.\n" +
                       "Close them in TIA Portal first. Starting TIA Portal takes 1–2 minutes; a compare takes about 5."
            };
            grid.Controls.Add(note, 1, 5);
            grid.SetColumnSpan(note, 2);

            // Compare button, progress and status
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            SetupButton(compareButton, "Compare", StartCompare);
            compareButton.Font = new Font(Font, FontStyle.Bold);
            compareButton.MinimumSize = new Size(110, 32);
            progress.Style = ProgressBarStyle.Marquee;
            progress.MarqueeAnimationSpeed = 30;
            progress.Size = new Size(140, 18);
            progress.Margin = new Padding(12, 9, 6, 3);
            progress.Visible = false;
            statusLabel.AutoSize = true;
            statusLabel.Margin = new Padding(6, 9, 3, 3);
            actions.Controls.AddRange(new Control[] { compareButton, progress, statusLabel });
            grid.Controls.Add(actions, 0, 6);
            grid.SetColumnSpan(actions, 3);

            // Log
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Both;
            logBox.WordWrap = false;
            logBox.Dock = DockStyle.Fill;
            logBox.BackColor = SystemColors.Window;
            logBox.Font = new Font("Consolas", Font.SizeInPoints);
            logBox.Margin = new Padding(3, 8, 3, 8);
            grid.Controls.Add(logBox, 0, 7);
            grid.SetColumnSpan(logBox, 3);

            // Bottom buttons
            var bottom = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0) };
            var closeButton = new Button();
            SetupButton(closeButton, "Close", Close);
            SetupButton(openFolderButton, "Open report folder", OpenReportFolder);
            SetupButton(openReportButton, "Open report", OpenReport);
            openReportButton.Font = new Font(Font, FontStyle.Bold);
            openReportButton.Enabled = openFolderButton.Enabled = false;
            bottom.Controls.AddRange(new Control[] { closeButton, openFolderButton, openReportButton });
            grid.Controls.Add(bottom, 0, 8);
            grid.SetColumnSpan(bottom, 3);

            for (int i = 0; i < 9; i++)
                grid.RowStyles.Add(i == 7 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            // The buttons on the right all get the width of the widest one.
            foreach (Button b in new[] { browseAButton, browseBButton, swapButton, browseFolderButton })
                b.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(grid);

            projectABox.Text = projectA ?? "";
            projectBBox.Text = projectB ?? "";
            folderBox.Text = settings.ReportFolder.Length > 0 ? settings.ReportFolder : Settings.DefaultReportFolder;
            projectABox.TextChanged += (s, e) => UpdateTarget();
            projectBBox.TextChanged += (s, e) => UpdateTarget();
            folderBox.TextChanged += (s, e) => UpdateTarget();

            // Projects can be dropped on a project field, or anywhere else on the window.
            foreach (Control c in new Control[] { this }.Concat(AllControls(this)))
            {
                Control target = c;
                c.AllowDrop = true;
                c.DragEnter += (s, e) => e.Effect = DroppedProjects(e).Length > 0 && !running ? DragDropEffects.Copy : DragDropEffects.None;
                c.DragDrop += (s, e) => OnDrop(target, DroppedProjects(e));
            }

            clock.Interval = 1000;
            clock.Tick += (s, e) => ShowStatus();
            AcceptButton = compareButton;
            Log("Choose project A (usually the older version) and project B, then click Compare.");
            Log("Projects are .ap18/.ap20 files or .zap18/.zap20 archives (TIA Portal V18 or V20). You can also drop them on this window or on the program icon.");
            UpdateTarget();
            ResumeLayout(true);
        }

        static IEnumerable<Control> AllControls(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                yield return c;
                foreach (Control child in AllControls(c)) yield return child;
            }
        }

        static Label FieldLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 9, 6) };
        }

        static void SetupButton(Button button, string text, Action onClick)
        {
            button.Text = text;
            button.AutoSize = true;
            button.MinimumSize = new Size(90, 28);
            button.Padding = new Padding(8, 0, 8, 0);
            button.Click += (s, e) => onClick();
        }

        // ------------------------------------------------------------- choosing

        void BrowseProject(TextBox box, string title)
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = title;
                dialog.Filter = "TIA Portal V18 or V20 project or archive (*.ap18;*.zap18;*.ap20;*.zap20)|*.ap18;*.zap18;*.ap20;*.zap20";
                string current = File.Exists(box.Text) ? box.Text
                               : File.Exists(projectABox.Text) ? projectABox.Text
                               : File.Exists(projectBBox.Text) ? projectBBox.Text : null;
                string start = current != null ? Path.GetDirectoryName(current)
                             : Directory.Exists(settings.ProjectFolder) ? settings.ProjectFolder
                             : Settings.DefaultProjectFolder;
                if (Directory.Exists(start)) dialog.InitialDirectory = start;
                if (dialog.ShowDialog(this) == DialogResult.OK) box.Text = dialog.FileName;
            }
        }

        void BrowseFolder()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Choose the folder to save reports in. Each compare gets its own subfolder.";
                dialog.ShowNewFolderButton = true;
                if (Directory.Exists(folderBox.Text)) dialog.SelectedPath = folderBox.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK) folderBox.Text = dialog.SelectedPath;
            }
        }

        void SwapProjects()
        {
            if (running) return;
            string a = projectABox.Text;
            projectABox.Text = projectBBox.Text;
            projectBBox.Text = a;
        }

        static string[] DroppedProjects(DragEventArgs e)
        {
            var files = e.Data == null ? null : e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length > 2 || !files.All(Program.IsProjectFile)) return new string[0];
            return files;
        }

        void OnDrop(Control target, string[] files)
        {
            if (running || files.Length == 0) return;
            if (files.Length == 2)
            {
                string[] sorted = Program.OlderFirst(files);
                projectABox.Text = sorted[0];
                projectBBox.Text = sorted[1];
            }
            else if (target == projectABox) projectABox.Text = files[0];
            else if (target == projectBBox) projectBBox.Text = files[0];
            else if (projectABox.Text.Trim().Length == 0) projectABox.Text = files[0];
            else projectBBox.Text = files[0];
        }

        static string CleanPath(TextBox box)
        {
            return box.Text.Trim().Trim('"');
        }

        // The report goes into <folder>\<A>_vs_<B>_<date-time>, named by TiaPortalDiff.exe.
        void UpdateTarget()
        {
            if (running) return;
            string a = CleanPath(projectABox), b = CleanPath(projectBBox), folder = CleanPath(folderBox);
            try
            {
                targetLabel.Text = a.Length == 0 || b.Length == 0 || folder.Length == 0 ? " " :
                    "Report goes to: " + Path.Combine(Path.GetFullPath(folder),
                        SafeName(Path.GetFileNameWithoutExtension(a) + "_vs_" + Path.GetFileNameWithoutExtension(b)) + "_<date-time>");
            }
            catch (ArgumentException) { targetLabel.Text = " "; }
            catch (NotSupportedException) { targetLabel.Text = " "; }
        }

        static string SafeName(string name)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            return new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray());
        }

        // ------------------------------------------------------------- comparing

        void StartCompare()
        {
            if (running) return;
            string a = CleanPath(projectABox), b = CleanPath(projectBBox), folder = CleanPath(folderBox);
            if (!IsExistingProject(a) || !IsExistingProject(b))
            {
                Warn("Choose two TIA Portal projects (.ap18, .ap20) or project archives (.zap18, .zap20) first.");
                return;
            }
            string root;
            try { root = Path.GetFullPath(folder); }
            catch (Exception) { root = null; }
            if (folder.Length == 0 || root == null)
            {
                Warn("Choose a valid folder to save the report in.");
                return;
            }
            string tool = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ToolExe);
            if (!File.Exists(tool))
            {
                Warn(ToolExe + " was not found next to this program:\n" + AppDomain.CurrentDomain.BaseDirectory +
                     "\n\nBuild the TiaPortalDiff project, which builds both programs into the same folder.");
                return;
            }

            a = Path.GetFullPath(a);
            b = Path.GetFullPath(b);
            var info = new ProcessStartInfo(tool, "compare " + Quote(a) + " " + Quote(b) + " " + Quote(root))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = ConsoleEncoding(),
                StandardErrorEncoding = ConsoleEncoding(),
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
            };

            settings.ProjectFolder = Path.GetDirectoryName(b);
            settings.ReportFolder = root;
            settings.Save();

            running = true;
            reportPath = null;
            lastError = null;
            exportFailures = null;
            projectsOpened = 0;
            differences.Clear();
            differenceCount = 0;
            SetInputsEnabled(false);
            openReportButton.Enabled = openFolderButton.Enabled = false;
            logBox.Clear();
            statusLabel.ForeColor = SystemColors.ControlText;
            progress.Visible = true;
            started = DateTime.Now;
            phase = "Starting TIA Portal";
            ShowStatus();
            clock.Start();

            var process = new Process { StartInfo = info };
            DataReceivedEventHandler onLine = (s, e) => { if (e.Data != null) Post(() => OnToolLine(e.Data)); };
            process.OutputDataReceived += onLine;
            process.ErrorDataReceived += onLine;
            try
            {
                process.Start();
            }
            catch (Exception ex)
            {
                Finished(-1, "Could not start " + ToolExe + ": " + ex.Message);
                return;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // Wait in the background; WaitForExit() also waits until all output has been read.
            var waiter = new Thread(() =>
            {
                process.WaitForExit();
                int code = process.ExitCode;
                process.Dispose();
                Post(() => Finished(code, null));
            });
            waiter.IsBackground = true;
            waiter.Start();
        }

        static bool IsExistingProject(string path)
        {
            return path.Length > 0 && Program.IsProjectFile(path) && File.Exists(path);
        }

        // TiaPortalDiff.exe gets its own hidden console and writes in that console's code page,
        // which is the system's OEM code page (e.g. 437 or 850). CultureInfo can't tell:
        // newer regional formats such as English (Finland) have no code page and report 1.
        static Encoding ConsoleEncoding()
        {
            try { return Encoding.GetEncoding((int)GetOEMCP()); }
            catch (ArgumentException) { return Encoding.Default; }
            catch (NotSupportedException) { return Encoding.Default; }
        }

        [DllImport("kernel32.dll")]
        static extern uint GetOEMCP();

        void Post(Action action)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); }
            catch (InvalidOperationException) { /* window is closing */ }
        }

        string Side
        {
            get { return projectsOpened <= 1 ? "A" : "B"; }
        }

        void OnToolLine(string line)
        {
            Log(line);
            string t = line.Trim();
            Match m = SummaryLine.Match(t);
            if (m.Success)
            {
                string[] kinds = { "changed", "moved", "added", "removed" };
                var parts = new List<string>();
                for (int i = 0; i < kinds.Length; i++)
                {
                    int n = int.Parse(m.Groups[2 + i].Value, CultureInfo.InvariantCulture);
                    differenceCount += n;
                    if (n > 0) parts.Add(n + " " + kinds[i]);
                }
                if (parts.Count > 0) differences.Add(m.Groups[1].Value + ": " + string.Join(", ", parts));
            }
            else if (t.StartsWith("Retrieving archive", StringComparison.Ordinal)) { projectsOpened++; phase = "Unpacking project " + Side; }
            else if (t.StartsWith("Opening ", StringComparison.Ordinal)) { projectsOpened++; phase = "Opening project " + Side; }
            else if (t.StartsWith("Exporting project", StringComparison.Ordinal)) phase = "Exporting project " + Side;
            else if (t.StartsWith("Blocks: ", StringComparison.Ordinal)) phase = "Exporting project " + Side + ": blocks";
            else if (t.StartsWith("Exporting hardware", StringComparison.Ordinal)) phase = "Exporting project " + Side + ": hardware";
            else if (t.StartsWith("Comparing", StringComparison.Ordinal)) phase = "Comparing";
            else if (t.StartsWith("Report:", StringComparison.Ordinal)) reportPath = t.Substring("Report:".Length).Trim();
            else if (t.StartsWith("ERROR: ", StringComparison.Ordinal)) lastError = t.Substring(7);
            else if (t.Contains("failed to export")) exportFailures = t;
            ShowStatus();
        }

        // Exit codes of "TiaPortalDiff.exe compare": 0 report written, 1 wrong arguments, 2 error.
        void Finished(int exitCode, string startError)
        {
            running = false;
            clock.Stop();
            progress.Visible = false;
            SetInputsEnabled(true);
            string time = Elapsed();

            if (exitCode == 0 && reportPath != null && File.Exists(reportPath))
            {
                statusLabel.ForeColor = exportFailures != null ? Color.DarkOrange : Color.ForestGreen;
                statusLabel.Text = "Done in " + time + ": " +
                    (differenceCount == 0 ? "no differences." :
                     differenceCount + (differenceCount == 1 ? " difference" : " differences") +
                     " (" + string.Join("; ", differences) + ").") +
                    (exportFailures != null ? " Some objects could not be exported." : "");
                openReportButton.Enabled = openFolderButton.Enabled = true;
                SystemSounds.Asterisk.Play();
            }
            else
            {
                string message = startError ?? lastError ??
                                 (exitCode == 0 ? "The report was not found." : ToolExe + " stopped with exit code " + exitCode + ".");
                if (startError != null) Log("ERROR: " + startError);
                statusLabel.ForeColor = Color.Firebrick;
                statusLabel.Text = "Compare failed after " + time + ".";
                openFolderButton.Enabled = reportPath != null && Directory.Exists(Path.GetDirectoryName(reportPath));
                SystemSounds.Hand.Play();
                MessageBox.Show(this,
                    "The compare failed:\n\n" + message +
                    "\n\nIf a project is open in TIA Portal, close it there and try again.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            UpdateTarget();
        }

        void ShowStatus()
        {
            if (running) statusLabel.Text = phase + "…  " + Elapsed();
        }

        string Elapsed()
        {
            TimeSpan t = DateTime.Now - started;
            return ((int)t.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" +
                   t.Seconds.ToString("00", CultureInfo.InvariantCulture);
        }

        void SetInputsEnabled(bool enabled)
        {
            projectABox.ReadOnly = projectBBox.ReadOnly = folderBox.ReadOnly = !enabled;
            browseAButton.Enabled = browseBButton.Enabled = browseFolderButton.Enabled =
                swapButton.Enabled = compareButton.Enabled = enabled;
        }

        void OpenReport()
        {
            if (reportPath != null && File.Exists(reportPath))
                Process.Start(new ProcessStartInfo(reportPath) { UseShellExecute = true });
        }

        void OpenReportFolder()
        {
            string dir = reportPath == null ? null : Path.GetDirectoryName(reportPath);
            if (dir != null && Directory.Exists(dir))
                Process.Start("explorer.exe", Quote(dir));
        }

        void Log(string line)
        {
            logBox.AppendText(line + Environment.NewLine);
        }

        void Warn(string message)
        {
            MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Paths can't contain quotes, but a trailing backslash would escape the closing one.
        static string Quote(string path)
        {
            return "\"" + path.TrimEnd('\\') + "\"";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (running && e.CloseReason == CloseReason.UserClosing)
            {
                MessageBox.Show(this,
                    "The compare is still running. Please wait until it has finished, so TIA Portal can close the projects properly.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }
    }

    // The window's remembered folders, in %APPDATA%\TiaPortalDiff\settings.ini.
    sealed class Settings
    {
        public string ProjectFolder = "";
        public string ReportFolder = "";

        static readonly string Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        public static readonly string DefaultProjectFolder = Path.Combine(Documents, "Automation"); // TIA Portal's default
        public static readonly string DefaultReportFolder = Path.Combine(Documents, "TiaPortalDiff");

        static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TiaPortalDiff", "settings.ini"); }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (string l in File.ReadAllLines(FilePath))
                {
                    int i = l.IndexOf('=');
                    if (i < 0) continue;
                    string key = l.Substring(0, i).Trim(), value = l.Substring(i + 1).Trim();
                    if (key == "ProjectFolder") s.ProjectFolder = value;
                    else if (key == "ReportFolder") s.ReportFolder = value;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[] { "ProjectFolder=" + ProjectFolder, "ReportFolder=" + ReportFolder });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
