using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Launcher.Profiler
{
    internal sealed class ProcessRunResult
    {
        public int ExitCode { get; init; }
        public string StandardError { get; init; }
    }

    internal class Process
    {
        private const string ProfilerClsid = "{7E981B79-6303-483F-A372-8169B1073A0F}";

        public static Task<ProcessRunResult> StartAsync(string target, string profilerDirectory, string outputDirectory, bool isX64)
        {
            var profilerX64 = Path.Combine(profilerDirectory, "MiniProfiler_x64.dll");
            var profilerX86 = Path.Combine(profilerDirectory, "MiniProfiler_x86.dll");
            var selectedDll = isX64 ? profilerX64 : profilerX86;

            if (!File.Exists(selectedDll))
            {
                throw new FileNotFoundException($"Profiler DLL not found: {selectedDll}", selectedDll);
            }

            var profilerFilterFile = Path.Combine(profilerDirectory, "profiler_filters.txt");
            if (!File.Exists(profilerFilterFile))
            {
                profilerFilterFile = Path.Combine(profilerDirectory, "filters.txt");
            }

            var psi = new ProcessStartInfo
            {
                FileName = target,
                WorkingDirectory = Path.GetDirectoryName(target) ?? profilerDirectory,
                UseShellExecute = false,
                RedirectStandardError = true
            };

            // Profiler configuration passed cleanly to the child process only
            psi.Environment["MINI_PROFILER_OUT_DIR"] = outputDirectory;
            if (File.Exists(profilerFilterFile))
            {
                psi.Environment["MINI_PROFILER_FILTER_FILE"] = profilerFilterFile;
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

            return Task.Run(() =>
            {
                using var process = System.Diagnostics.Process.Start(psi);
                if (process == null)
                {
                    throw new InvalidOperationException($"Failed to start process: {target}");
                }

                string stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();
                return new ProcessRunResult
                {
                    ExitCode = process.ExitCode,
                    StandardError = stderr
                };
            });
        }
    }
}
