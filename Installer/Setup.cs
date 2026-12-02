// The Safehouse installer and uninstaller, one source for both (UNINSTALLER is defined for the second).
// Built by build.ps1 with the C# compiler every Windows has, so it is C# 5 and needs nothing but .NET Framework 4.
//
// Installs for the current user only, without administrator rights. It removes only files it put there itself
// (they are listed in install.log), and never touches saves, which live elsewhere.
//
// Setup.exe [/quiet] [/dir "folder"] [/noshortcuts]      Uninstall.exe [/quiet]
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Safehouse.Setup
{
    internal static class Program
    {
        public const string Name = "Safehouse";

        public static string Version
        {
            get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            var quiet = args.Contains("/quiet");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
#if UNINSTALLER
                var folder = Path.GetDirectoryName(Application.ExecutablePath);
                if (!quiet && MessageBox.Show("Remove Safehouse from this computer?\n\nYour saves are kept.", "Safehouse",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    return 1;
                }

                Work.Uninstall(folder);
                if (!quiet)
                {
                    MessageBox.Show("Safehouse has been removed. Your saves are kept.", "Safehouse");
                }

                Work.RemoveAfterExit(Application.ExecutablePath, folder);
                return 0;
#else
                if (!quiet)
                {
                    Application.Run(new Window());
                    return 0;
                }

                var at = Array.IndexOf(args, "/dir");
                Work.Install(at >= 0 && at + 1 < args.Length ? args[at + 1] : Work.DefaultFolder,
                    !args.Contains("/noshortcuts"), !args.Contains("/noshortcuts"), delegate { });
                return 0;
#endif
            }
            catch (Exception error)
            {
                if (quiet)
                {
                    Console.Error.WriteLine(error.Message);
                }
                else
                {
                    MessageBox.Show(error.Message, "Safehouse", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }

                return 2;
            }
        }
    }

    internal static class Work
    {
        private const string LogName = "install.log";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Safehouse";

        public static string DefaultFolder
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                {
                    var earlier = key == null ? null : key.GetValue("InstallLocation") as string;
                    return !string.IsNullOrEmpty(earlier) && File.Exists(Path.Combine(earlier, LogName))
                        ? earlier
                        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Safehouse");
                }
            }
        }

        private static string DesktopLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Safehouse.lnk"); }
        }

        private static string MenuLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Safehouse.lnk"); }
        }

        /// <summary>The full path of a listed file, or null if it would be outside the folder.</summary>
        private static string Inside(string folder, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || relative.IndexOf(':') >= 0)
            {
                return null;
            }

            var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            var full = Path.GetFullPath(Path.Combine(root, relative));
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && full.Length > root.Length ? full : null;
        }

        private static List<string> ReadLog(string folder)
        {
            var path = Path.Combine(folder, LogName);
            return File.Exists(path) ? File.ReadAllLines(path, Encoding.UTF8).Where(line => line.Length > 0).ToList() : new List<string>();
        }

        private static void CheckNotRunning(string folder)
        {
            foreach (var process in Process.GetProcessesByName("Safehouse"))
            {
                string path = null;
                try
                {
                    path = process.MainModule.FileName;
                }
                catch (Win32Exception)
                {
                }
                catch (InvalidOperationException)
                {
                }

                if (path != null && path.Equals(Path.Combine(folder, "Safehouse.exe"), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Safehouse is running. Close it and try again.");
                }
            }
        }

        /// <summary>Deletes listed files, then the folders that held them if nothing else is in them.</summary>
        private static void Delete(string folder, IEnumerable<string> files)
        {
            var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var relative in files)
            {
                var path = Inside(folder, relative);
                if (path == null)
                {
                    continue;
                }

                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }

                for (var parent = Path.GetDirectoryName(path); Inside(folder, Relative(folder, parent)) != null; parent = Path.GetDirectoryName(parent))
                {
                    parents.Add(parent);
                }
            }

            foreach (var parent in parents.OrderByDescending(path => path.Length))
            {
                if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                {
                    Directory.Delete(parent);
                }
            }
        }

        private static string Relative(string folder, string path)
        {
            var root = Path.GetFullPath(folder).TrimEnd('\\');
            return path != null && path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length + 1) : "";
        }

        public static void Uninstall(string folder)
        {
            CheckNotRunning(folder);
            if (!File.Exists(Path.Combine(folder, LogName)))
            {
                throw new InvalidOperationException("install.log is missing, so what to remove is not known. Nothing was removed.");
            }

            Delete(folder, ReadLog(folder).Where(file => !file.Equals("Uninstall.exe", StringComparison.OrdinalIgnoreCase)));
            File.Delete(Path.Combine(folder, LogName));
            foreach (var link in new[] { DesktopLink, MenuLink })
            {
                if (File.Exists(link) && Shortcut.PointsInto(link, folder))
                {
                    File.Delete(link);
                }
            }

            using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                var where = key == null ? null : key.GetValue("InstallLocation") as string;
                if (where == null || !where.Equals(folder, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        }

        /// <summary>A running program cannot delete itself: a hidden command does, a moment after it ends.</summary>
        public static void RemoveAfterExit(string exe, string folder)
        {
            var start = new ProcessStartInfo("cmd.exe", "/d /c ping -n 3 127.0.0.1 >nul & del /q \"%SAFEHOUSE_EXE%\" & rmdir \"%SAFEHOUSE_DIR%\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetTempPath(),
            };
            start.EnvironmentVariables["SAFEHOUSE_EXE"] = exe;
            start.EnvironmentVariables["SAFEHOUSE_DIR"] = folder;
            Process.Start(start);
        }

#if !UNINSTALLER
        private static Stream Resource(string name)
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream == null)
            {
                throw new InvalidOperationException("This installer is incomplete. Download it again.");
            }

            return stream;
        }

        /// <summary>Where it will really go: a folder that already holds something else gets a Safehouse folder in it.</summary>
        public static string Target(string chosen)
        {
            string folder;
            try
            {
                if (!Path.IsPathRooted(chosen))
                {
                    throw new ArgumentException();
                }

                folder = Path.GetFullPath(chosen.Trim()).TrimEnd('\\');
            }
            catch (Exception error)
            {
                if (error is ArgumentException || error is NotSupportedException || error is PathTooLongException)
                {
                    throw new InvalidOperationException("That is not a folder Safehouse can be installed in.");
                }

                throw;
            }

            if (folder.Length <= 2 || HasOtherThings(folder))
            {
                folder = Path.Combine(folder + "\\", "Safehouse");
                if (HasOtherThings(folder))
                {
                    throw new InvalidOperationException(folder + " already holds other files. Choose another folder.");
                }
            }

            return folder;
        }

        private static bool HasOtherThings(string folder)
        {
            return Directory.Exists(folder) && !File.Exists(Path.Combine(folder, LogName))
                && Directory.EnumerateFileSystemEntries(folder).Any();
        }

        public static string Install(string chosen, bool desktop, bool menu, Action<int> progress)
        {
            var folder = Target(chosen);
            CheckNotRunning(folder);
            var before = ReadLog(folder);
            var made = new List<string>();
            using (var zip = new ZipArchive(Resource("game.zip"), ZipArchiveMode.Read))
            {
                var entries = zip.Entries.Where(entry => entry.Name.Length > 0).ToList();
                long total = entries.Sum(entry => entry.Length);
                CheckRoom(folder, total);
                // the archive holds one folder; its name is not part of where things go
                var names = entries.Select(entry => entry.FullName.Substring(entry.FullName.IndexOf('/') + 1).Replace('/', '\\')).ToList();
                if (names.Any(name => Inside(folder, name) == null) || names.All(name => name != "Safehouse.exe"))
                {
                    throw new InvalidOperationException("This installer is damaged. Download it again.");
                }

                try
                {
                    Directory.CreateDirectory(folder);
                    // listed before it is written: whatever happens, the uninstaller knows what to remove
                    WriteLog(folder, names.Concat(new[] { "Uninstall.exe" }).Concat(before));
                    long done = 0;
                    for (var index = 0; index < entries.Count; index++)
                    {
                        var path = Inside(folder, names[index]);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        made.Add(names[index]);
                        entries[index].ExtractToFile(path, true);
                        done += entries[index].Length;
                        progress((int)(done * 100 / Math.Max(1, total)));
                    }

                    made.Add("Uninstall.exe");
                    using (var from = Resource("uninstall.exe"))
                    using (var to = File.Create(Path.Combine(folder, "Uninstall.exe")))
                    {
                        from.CopyTo(to);
                    }
                }
                catch (Exception)
                {
                    if (before.Count == 0)
                    {
                        Delete(folder, made);
                        File.Delete(Path.Combine(folder, LogName));
                        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                        {
                            Directory.Delete(folder);
                        }
                    }

                    throw;
                }

                // an update: what the earlier version had and this one does not
                var now = new HashSet<string>(made, StringComparer.OrdinalIgnoreCase);
                Delete(folder, before.Where(file => !now.Contains(file)));
                WriteLog(folder, made);
            }

            var exe = Path.Combine(folder, "Safehouse.exe");
            if (desktop)
            {
                Shortcut.Create(DesktopLink, exe);
            }

            if (menu)
            {
                Shortcut.Create(MenuLink, exe);
            }

            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", "Safehouse");
                key.SetValue("DisplayVersion", Program.Version);
                key.SetValue("Publisher", "Safehouse");
                key.SetValue("DisplayIcon", exe);
                key.SetValue("InstallLocation", folder);
                key.SetValue("UninstallString", "\"" + Path.Combine(folder, "Uninstall.exe") + "\"");
                key.SetValue("QuietUninstallString", "\"" + Path.Combine(folder, "Uninstall.exe") + "\" /quiet");
                key.SetValue("EstimatedSize", (int)(made.Sum(file => new FileInfo(Path.Combine(folder, file)).Length) / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            return folder;
        }

        private static void CheckRoom(string folder, long needed)
        {
            var root = Path.GetPathRoot(folder);
            if (root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                throw new InvalidOperationException("Drive " + root + " is not ready.");
            }

            if (drive.AvailableFreeSpace < needed + 50L * 1024 * 1024)
            {
                throw new InvalidOperationException("Safehouse needs " + (needed / 1048576 + 50) + " MB on drive " + root + ".");
            }
        }

        private static void WriteLog(string folder, IEnumerable<string> files)
        {
            File.WriteAllLines(Path.Combine(folder, LogName), files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), new UTF8Encoding(false));
        }
#endif
    }

    /// <summary>Shortcuts through the shell's own interface, which takes any character in a path.</summary>
    internal static class Shortcut
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink
        {
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr data, uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int icon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        public static void Create(string link, string exe)
        {
            var shell = (IShellLinkW)new ShellLink();
            shell.SetPath(exe);
            shell.SetWorkingDirectory(Path.GetDirectoryName(exe));
            shell.SetIconLocation(exe, 0);
            shell.SetDescription("Safehouse");
            ((IPersistFile)shell).Save(link, true);
        }

        public static bool PointsInto(string link, string folder)
        {
            try
            {
                var shell = (IShellLinkW)new ShellLink();
                ((IPersistFile)shell).Load(link, 0);
                var path = new StringBuilder(1024);
                shell.GetPath(path, path.Capacity, IntPtr.Zero, 4);
                return path.ToString().StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
            }
            catch (COMException)
            {
                return false;
            }
        }
    }

#if !UNINSTALLER
    internal sealed class Window : Form
    {
        private readonly TextBox _folder = new TextBox { Left = 24, Top = 112, Width = 372 };
        private readonly Button _browse = new Button { Left = 404, Top = 110, Width = 92, Height = 26, Text = "Browse..." };
        private readonly CheckBox _desktop = new CheckBox { Left = 24, Top = 150, Width = 400, Text = "Create a desktop shortcut", Checked = true };
        private readonly CheckBox _menu = new CheckBox { Left = 24, Top = 176, Width = 400, Text = "Add to the Start menu", Checked = true };
        private readonly ProgressBar _bar = new ProgressBar { Left = 24, Top = 216, Width = 472, Height = 18 };
        private readonly Label _state = new Label { Left = 24, Top = 240, Width = 472, Height = 20 };
        private readonly Button _install = new Button { Left = 300, Top = 276, Width = 96, Height = 30, Text = "Install" };
        private readonly Button _close = new Button { Left = 404, Top = 276, Width = 92, Height = 30, Text = "Cancel" };
        private bool _working;
        private string _installed;

        public Window()
        {
            Text = "Safehouse " + Program.Version + " Setup";
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(520, 324);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Controls.Add(new Label { Left = 22, Top = 18, Width = 480, Height = 36, Text = "SAFEHOUSE", Font = new Font("Segoe UI Semibold", 18f) });
            Controls.Add(new Label { Left = 24, Top = 58, Width = 472, Height = 20, Text = "Installs for you only; no administrator rights are needed. Saves are kept." });
            Controls.Add(new Label { Left = 24, Top = 90, Width = 472, Height = 18, Text = "Install in:" });
            Controls.AddRange(new Control[] { _folder, _browse, _desktop, _menu, _bar, _state, _install, _close });
            _folder.Text = Work.DefaultFolder;
            AcceptButton = _install;
            _browse.Click += delegate
            {
                using (var dialog = new FolderBrowserDialog { SelectedPath = _folder.Text })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        _folder.Text = dialog.SelectedPath;
                    }
                }
            };
            _close.Click += delegate { Close(); };
            _install.Click += delegate { Go(); };
            FormClosing += delegate(object sender, FormClosingEventArgs closing) { closing.Cancel = _working; };
        }

        private void Go()
        {
            if (_installed != null)
            {
                Process.Start(new ProcessStartInfo(Path.Combine(_installed, "Safehouse.exe")) { WorkingDirectory = _installed });
                Close();
                return;
            }

            string target;
            try
            {
                target = Work.Target(_folder.Text);
            }
            catch (Exception error)
            {
                _state.Text = error.Message;
                return;
            }

            _folder.Text = target;
            foreach (var control in new Control[] { _folder, _browse, _desktop, _menu, _install, _close })
            {
                control.Enabled = false;
            }

            _working = true;
            _state.Text = "Installing...";
            bool desktop = _desktop.Checked, menu = _menu.Checked;
            var worker = new BackgroundWorker { WorkerReportsProgress = true };
            var last = -1;
            worker.DoWork += delegate(object sender, DoWorkEventArgs work)
            {
                work.Result = Work.Install(target, desktop, menu, delegate(int percent)
                {
                    if (percent != last)
                    {
                        last = percent;
                        worker.ReportProgress(percent);
                    }
                });
            };
            worker.ProgressChanged += delegate(object sender, ProgressChangedEventArgs change) { _bar.Value = Math.Min(100, change.ProgressPercentage); };
            worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs result)
            {
                _working = false;
                _install.Enabled = _close.Enabled = true;
                if (result.Error != null)
                {
                    _state.Text = "Not installed.";
                    _bar.Value = 0;
                    _folder.Enabled = _browse.Enabled = _desktop.Enabled = _menu.Enabled = true;
                    MessageBox.Show(this, result.Error.Message, "Safehouse", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                _installed = (string)result.Result;
                _state.Text = "Safehouse is installed.";
                _install.Text = "Play";
                _close.Text = "Close";
            };
            worker.RunWorkerAsync();
        }
    }
#endif
}
