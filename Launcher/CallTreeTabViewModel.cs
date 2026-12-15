using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Launcher.Execution;
using Launcher.Models;
using Launcher.Profiler;
using Prism.Commands;
using Process = System.Diagnostics.Process;

namespace Launcher
{
    internal class CallTreeTabViewModel : INotifyPropertyChanged
    {
        private readonly BackgroundExecutionService _backgroundService;
        private Profile _selectedProfile;

        public CallTreeTabViewModel(BackgroundExecutionService backgroundService)
        {
            _backgroundService = backgroundService;
            LoadCommand = new DelegateCommand(async () => await ExecuteLoad());
            EditFilterCommand = new DelegateCommand(ExecuteEditFilter);
        }

        public string WorkingDirectory { get; set; }
        public ICommand LoadCommand { get; }
        public ICommand EditFilterCommand { get; }

        public Profile SelectedProfile
        {
            get => _selectedProfile;
            set
            {
                if (_selectedProfile != value)
                {
                    _selectedProfile = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsProfileSelected));
                }
            }
        }

        public ObservableCollection<Profile> AvailableProfiles { get; } = new ObservableCollection<Profile>();

        public bool IsProfileSelected => SelectedProfile != null;

        public event PropertyChangedEventHandler PropertyChanged;

        public void RefreshAvailableProfiles(string workingDirectory, List<Profile> availableProfiles)
        {
            WorkingDirectory = workingDirectory;
            AvailableProfiles.Clear();
            foreach (var profile in availableProfiles)
            {
                AvailableProfiles.Add(profile);
            }

            SelectedProfile = null;
        }

        public async Task ExecuteLoad()
        {
            var profile = SelectedProfile;
            if (profile == null)
            {
                Debug.Assert(false);
                return;
            }

            try
            {
                var preFilter = Filter.FromFile(GetFilterFilePath());

                var view = new CallTreeExplorerView
                {
                    Title = $"Sequence Trace Explorer - {profile.BaseFile}",
                    ExportAction = (root, simplify) => Export(profile, root, simplify)
                };
                view.Show();

                await view.LoadProfileAsync(profile.EventFile, profile.IndexFile, preFilter);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Reading profile file failed!");
            }
        }

        protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private string GetFilterFilePath()
        {
            var assembly = Assembly.GetCallingAssembly().Location;
            var fi = new FileInfo(assembly);
            var launcherDir = fi.DirectoryName ?? ".\\";
            return Path.Combine(launcherDir, "filters.txt");
        }

        private void ExecuteEditFilter()
        {
            var filterDef = GetFilterFilePath();
            if (!File.Exists(filterDef))
            {
                using (File.CreateText(filterDef))
                {
                }
            }

            Process.Start(new ProcessStartInfo(filterDef) { UseShellExecute = true });
        }

        private void Export(Profile profile, TreeCall root, bool simplify)
        {
            if (root == null || profile == null)
            {
                return;
            }

            try
            {
                var fullPath = Assembly.GetExecutingAssembly().Location;
                var pumlFile = GetOutputPlantumlFile(profile);
                var exporter = new SequenceDiagramExport(profile.GetName(), simplify);
                exporter.Export(pumlFile, root);

                var exeDir = Path.GetDirectoryName(fullPath);

                var psi = new ProcessStartInfo
                {
                    FileName = "java.exe",
                    Arguments = "-jar \"" + Path.Combine(exeDir, "Dependencies", "plantuml.jar") + "\" \"" + pumlFile + "\" -tsvg",
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false
                };

                using var process = Process.Start(psi);
                if (process == null)
                {
                    return;
                }

                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    throw new Exception(string.IsNullOrWhiteSpace(error) ? $"PlantUML exited with code {process.ExitCode}" : error);
                }

                var svgFile = GetOutputSvgFile(profile);
                var viewer = new SvgViewer();
                viewer.LoadImage(svgFile);
                viewer.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Sequence diagram export failed!");
            }
        }

        private static string GetOutputPlantumlFile(Profile profile)
        {
            return Path.Combine(profile.Directory, profile.GetName() + ".plantuml");
        }

        private static string GetOutputSvgFile(Profile profile)
        {
            return Path.Combine(profile.Directory, profile.GetName() + ".svg");
        }
    }
}
