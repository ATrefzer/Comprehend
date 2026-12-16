using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using SequenceTraceExplorer.Common;
using SequenceTraceExplorer.Profiler;

namespace ProfilerCapture
{
    public sealed class CaptureViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly ProfilerSession _session;
        private string _target;
        private string _outputDirectory;
        private bool _isX64 = true;
        private bool _isRunning;
        private string _statusText = "Ready";

        public CaptureViewModel(string initialTarget = null, string initialOutputDirectory = null)
        {
            _session = new ProfilerSession(initialRecordingEnabled: true);
            _target = initialTarget ?? string.Empty;
            _outputDirectory = initialOutputDirectory ?? string.Empty;

            SelectTargetCommand = new RelayCommand(ExecuteSelectTarget);
            SelectOutputDirectoryCommand = new RelayCommand(ExecuteSelectOutputDirectory);
            EditFilterCommand = new RelayCommand(ExecuteEditFilter);
            RunTargetCommand = new RelayCommand(ExecuteRunTarget, () => !IsRunning);
        }

        public ICommand SelectTargetCommand { get; }
        public ICommand SelectOutputDirectoryCommand { get; }
        public ICommand EditFilterCommand { get; }
        public ICommand RunTargetCommand { get; }

        public string Target
        {
            get => _target;
            set { if (_target != value) { _target = value; OnPropertyChanged(); } }
        }

        public string OutputDirectory
        {
            get => _outputDirectory;
            set { if (_outputDirectory != value) { _outputDirectory = value; OnPropertyChanged(); } }
        }

        public bool IsX64
        {
            get => _isX64;
            set { if (_isX64 != value) { _isX64 = value; OnPropertyChanged(); } }
        }

        public bool IsProfilingEnabled
        {
            get => _session.IsRecordingEnabled;
            set
            {
                if (_session.IsRecordingEnabled != value)
                {
                    _session.IsRecordingEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (_isRunning != value)
                {
                    _isRunning = value;
                    OnPropertyChanged();
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public string StatusText
        {
            get => _statusText;
            private set { if (_statusText != value) { _statusText = value; OnPropertyChanged(); } }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private string GetProfilerDirectory()
        {
            return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
        }

        private async void ExecuteRunTarget()
        {
            if (string.IsNullOrWhiteSpace(Target) || !File.Exists(Target))
            {
                MessageBox.Show("Please select an existing target executable.", "Launch failed");
                return;
            }

            if (string.IsNullOrWhiteSpace(OutputDirectory) || !Directory.Exists(OutputDirectory))
            {
                MessageBox.Show("Please select an existing output directory.", "Launch failed");
                return;
            }

            IsRunning = true;
            StatusText = $"Profiling {Path.GetFileName(Target)}...";
            try
            {
                var result = await _session.RunTargetAsync(Target, GetProfilerDirectory(), OutputDirectory, IsX64);
                if (result.ExitCode != 0)
                {
                    var details = string.IsNullOrWhiteSpace(result.StandardError)
                        ? string.Empty
                        : $"\n\nStderr:\n{result.StandardError.Trim()}";
                    StatusText = $"Exited with code 0x{result.ExitCode:X8}";
                    MessageBox.Show(
                        $"Target exited with code 0x{result.ExitCode:X8} ({result.ExitCode}).{details}",
                        "Target exited with error");
                }
                else
                {
                    StatusText = $"Captured: {Path.GetFileName(result.ProfilePath)}";
                }
            }
            catch (Exception ex)
            {
                StatusText = "Launch failed";
                MessageBox.Show(ex.Message, "Launch failed");
            }
            finally
            {
                IsRunning = false;
            }
        }

        private void ExecuteSelectTarget()
        {
            var dialog = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe" };
            if (dialog.ShowDialog() == true)
            {
                Target = dialog.FileName;
            }
        }

        private void ExecuteSelectOutputDirectory()
        {
            var dialog = new OpenFolderDialog();
            if (dialog.ShowDialog() == true)
            {
                OutputDirectory = dialog.FolderName;
            }
        }

        private void ExecuteEditFilter()
        {
            var dir = GetProfilerDirectory();
            var filterFile = Path.Combine(dir, "profiler_filters.txt");
            if (!File.Exists(filterFile))
            {
                filterFile = Path.Combine(dir, "filters.txt");
            }
            if (!File.Exists(filterFile))
            {
                File.WriteAllText(filterFile, "@include_function_patterns\r\n\r\n@exclude_function_patterns\r\nSystem\\..*\r\nMicrosoft\\..*\r\n");
            }

            Process.Start(new ProcessStartInfo(filterFile) { UseShellExecute = true });
        }

        public void Dispose() => _session.Dispose();

        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
