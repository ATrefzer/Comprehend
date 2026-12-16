using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SequenceTraceExplorer.Profiler
{
    public sealed class ProfilerRunResult
    {
        public int ExitCode { get; init; }
        public string StandardError { get; init; }
        public string ProfilePath { get; init; }
        public string IndexPath { get; init; }
    }

    /// <summary>
    ///     Manages launching a .NET target process with MiniProfiler attached and live start/stop recording control.
    /// </summary>
    public sealed class ProfilerSession : IDisposable
    {
        public const string ProfilerClsid = "{7E981B79-6303-483F-A372-8169B1073A0F}";

        private readonly EventWaitHandle _recordingStateChanged;
        private readonly EventWaitHandle _recordingState;
        private bool _isRecordingEnabled;

        public ProfilerSession(bool initialRecordingEnabled = true)
        {
            _recordingStateChanged = new EventWaitHandle(false, EventResetMode.AutoReset, "MiniProfiler_RecordingStateChanged_Event");
            _recordingState = new EventWaitHandle(false, EventResetMode.ManualReset, "MiniProfiler_RecordingState_Event");
            SetRecordingEnabled(initialRecordingEnabled, notify: false);
        }

        public bool IsRecordingEnabled
        {
            get => _isRecordingEnabled;
            set => SetRecordingEnabled(value, notify: true);
        }

        private void SetRecordingEnabled(bool value, bool notify)
        {
            _isRecordingEnabled = value;
            if (value)
            {
                _recordingState.Set();
            }
            else
            {
                _recordingState.Reset();
            }

            if (notify)
            {
                _recordingStateChanged.Set();
            }
        }

        public Task<ProfilerRunResult> RunTargetAsync(
            string targetExe,
            string profilerDirectory,
            string outputDirectory,
            bool preferX64 = true,
            string filterFilePath = null,
            bool suppressShutdownPopup = true)
        {
            var profilerX64 = Path.Combine(profilerDirectory, "MiniProfiler_x64.dll");
            var profilerX86 = Path.Combine(profilerDirectory, "MiniProfiler_x86.dll");
            var selectedDll = preferX64 ? profilerX64 : profilerX86;

            if (!File.Exists(selectedDll))
            {
                throw new FileNotFoundException($"Profiler DLL not found: {selectedDll}", selectedDll);
            }

            if (string.IsNullOrWhiteSpace(filterFilePath))
            {
                var candidate = Path.Combine(profilerDirectory, "profiler_filters.txt");
                if (!File.Exists(candidate))
                {
                    candidate = Path.Combine(profilerDirectory, "filters.txt");
                }
                if (File.Exists(candidate))
                {
                    filterFilePath = candidate;
                }
            }

            var psi = new ProcessStartInfo
            {
                FileName = targetExe,
                WorkingDirectory = Path.GetDirectoryName(targetExe) ?? profilerDirectory,
                UseShellExecute = false,
                RedirectStandardError = true
            };

            psi.Environment["MINI_PROFILER_OUT_DIR"] = outputDirectory;
            if (suppressShutdownPopup)
            {
                psi.Environment["MINI_PROFILER_NO_POPUP"] = "1";
            }

            if (!string.IsNullOrWhiteSpace(filterFilePath) && File.Exists(filterFilePath))
            {
                psi.Environment["MINI_PROFILER_FILTER_FILE"] = filterFilePath;
            }
            else
            {
                psi.Environment.Remove("MINI_PROFILER_FILTER_FILE");
            }

            // .NET Framework 4.x
            psi.Environment["COR_PROFILER"] = ProfilerClsid;
            psi.Environment["COR_ENABLE_PROFILING"] = "1";
            psi.Environment["COR_PROFILER_PATH"] = selectedDll;
            if (File.Exists(profilerX64)) psi.Environment["COR_PROFILER_PATH_64"] = profilerX64;
            if (File.Exists(profilerX86)) psi.Environment["COR_PROFILER_PATH_32"] = profilerX86;

            // .NET 6 / 8 / 10+
            psi.Environment["CORECLR_PROFILER"] = ProfilerClsid;
            psi.Environment["CORECLR_ENABLE_PROFILING"] = "1";
            psi.Environment["CORECLR_PROFILER_PATH"] = selectedDll;
            if (File.Exists(profilerX64)) psi.Environment["CORECLR_PROFILER_PATH_64"] = profilerX64;
            if (File.Exists(profilerX86)) psi.Environment["CORECLR_PROFILER_PATH_32"] = profilerX86;

            var baseName = Path.GetFileNameWithoutExtension(targetExe);

            return Task.Run(() =>
            {
                using var process = Process.Start(psi);
                if (process == null)
                {
                    throw new InvalidOperationException($"Failed to start process: {targetExe}");
                }

                string stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();

                return new ProfilerRunResult
                {
                    ExitCode = process.ExitCode,
                    StandardError = stderr,
                    ProfilePath = Path.Combine(outputDirectory, baseName + ".profile"),
                    IndexPath = Path.Combine(outputDirectory, baseName + ".index")
                };
            });
        }

        public void Dispose()
        {
            _recordingStateChanged?.Dispose();
            _recordingState?.Dispose();
        }
    }
}
