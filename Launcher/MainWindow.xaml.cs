using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using Launcher.Properties;
using SequenceTraceExplorer.Models;
using SequenceTraceExplorer.Profiler;

namespace Launcher
{
    public partial class MainWindow : Window
    {
        private string _lastDirectory;
        private Profile _activeProfile;

        public MainWindow()
        {
            InitializeComponent();
            ExplorerControl.ExportRequested += ExplorerControl_OnExportRequested;
            _lastDirectory = GetInitialDirectory();
        }

        private static string GetExecutableDirectory()
        {
            return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
        }

        private static string GetInitialDirectory()
        {
            var saved = Settings.Default.LastTarget;
            if (!string.IsNullOrWhiteSpace(saved))
            {
                if (Directory.Exists(saved)) return saved;
                var dir = Path.GetDirectoryName(saved);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) return dir;
            }
            return GetExecutableDirectory();
        }

        private string GetFilterFilePath()
        {
            return Path.Combine(GetExecutableDirectory(), "filters.txt");
        }

        public async Task LoadProfileFileAsync(string profileFilePath)
        {
            if (string.IsNullOrWhiteSpace(profileFilePath) || !File.Exists(profileFilePath))
            {
                return;
            }

            var directory = Path.GetDirectoryName(profileFilePath) ?? GetExecutableDirectory();
            var baseName = Path.GetFileNameWithoutExtension(profileFilePath);
            var profile = new Profile(directory, baseName);

            if (!File.Exists(profile.IndexFile))
            {
                MessageBox.Show(
                    $"Matching index file not found:\n{profile.IndexFile}",
                    "Cannot load profile");
                return;
            }

            _lastDirectory = directory;
            Settings.Default.LastTarget = directory;
            Settings.Default.Save();

            _activeProfile = profile;
            ActiveProfileText.Text = profile.EventFile;
            ActiveProfileText.ToolTip = profile.EventFile;
            Title = $"Comprehend - {profile.BaseFile}";

            var filter = Filter.FromFile(GetFilterFilePath());
            await ExplorerControl.LoadProfileAsync(profile.EventFile, profile.IndexFile, filter);
        }

        private async void LoadProfile_OnClick(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Profiler Trace",
                Filter = "Profiler Traces (*.profile)|*.profile|All files (*.*)|*.*",
                InitialDirectory = Directory.Exists(_lastDirectory) ? _lastDirectory : GetExecutableDirectory()
            };

            if (dlg.ShowDialog() == true)
            {
                await LoadProfileFileAsync(dlg.FileName);
            }
        }

        private void Window_OnDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0 &&
                    string.Equals(Path.GetExtension(files[0]), ".profile", StringComparison.OrdinalIgnoreCase))
                {
                    e.Effects = DragDropEffects.Copy;
                    e.Handled = true;
                    return;
                }
            }

            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private async void Window_OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0 &&
                    string.Equals(Path.GetExtension(files[0]), ".profile", StringComparison.OrdinalIgnoreCase))
                {
                    await LoadProfileFileAsync(files[0]);
                }
            }
        }

        private void EditFilter_OnClick(object sender, RoutedEventArgs e)
        {
            var filterPath = GetFilterFilePath();
            if (!File.Exists(filterPath))
            {
                File.WriteAllText(filterPath, "@include_function_patterns\r\n\r\n@exclude_function_patterns\r\n");
            }

            Process.Start(new ProcessStartInfo(filterPath) { UseShellExecute = true });
        }

        private async void CaptureProfile_OnClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var exeDir = GetExecutableDirectory();
                var captureExe = Path.Combine(exeDir, "ProfilerCapture.exe");
                if (!File.Exists(captureExe))
                {
                    MessageBox.Show($"ProfilerCapture.exe not found at:\n{captureExe}", "Capture unavailable");
                    return;
                }

                var outputArg = Directory.Exists(_lastDirectory) ? $"--output \"{_lastDirectory}\"" : string.Empty;
                var psi = new ProcessStartInfo
                {
                    FileName = captureExe,
                    Arguments = outputArg,
                    WorkingDirectory = exeDir,
                    UseShellExecute = false
                };

                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    await Task.Run(() => proc.WaitForExit());
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Failed to launch ProfilerCapture");
            }
        }

        private void ExplorerControl_OnExportRequested(TreeCall root, bool simplify)
        {
            if (root == null)
            {
                return;
            }

            try
            {
                string title = _activeProfile?.GetName() ?? "Sequence";
                var exporter = new SequenceDiagramExport(title, simplify);
                string svgText = exporter.BuildText(root);

                LaunchExternalViewer(svgText, title);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Diagram export failed");
            }
        }

        private static void LaunchExternalViewer(string diagramText, string title)
        {
            var exeDir = GetExecutableDirectory();
            var viewerExe = Path.Combine(exeDir, "Viewer", "DiagramViewer.exe");
            if (!File.Exists(viewerExe))
            {
                viewerExe = Path.Combine(exeDir, "DiagramViewer.exe");
            }

            if (!File.Exists(viewerExe))
            {
                MessageBox.Show(
                    $"DiagramViewer.exe not found.\nChecked:\n- {Path.Combine(exeDir, "Viewer", "DiagramViewer.exe")}\n- {Path.Combine(exeDir, "DiagramViewer.exe")}",
                    "External Viewer missing");
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = viewerExe,
                Arguments = $"--stdin --title \"{title}\"",
                UseShellExecute = false,
                RedirectStandardInput = true,
                StandardInputEncoding = Encoding.UTF8
            };

            var process = Process.Start(psi);
            if (process != null)
            {
                using (var stdin = process.StandardInput)
                {
                    stdin.Write(diagramText);
                }
            }
        }
    }
}
