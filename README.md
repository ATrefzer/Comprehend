# Comprehend

Generate UML sequence diagrams from .NET runtime profiler traces.

## Prerequisites

- **.NET 10 SDK** (`net10.0-windows`)
- **Visual Studio with C++ Desktop Development / MASM** (for building `MiniProfiler`)
- **Java Runtime (`java.exe` in `PATH`)** – used to invoke the bundled 3rd-party `plantuml.jar` to render SVG sequence diagrams

## Building

> **Important:** Do **not** build with `Any CPU` — the `Any CPU` solution configuration skips the native C++ `MiniProfiler` project.

- **64-bit targets (1 step):** Select **`Release | x64`** (or `Debug | x64`) in Visual Studio and build the solution. Outputs `Launcher.exe` and `MiniProfiler_x64.dll` into `Binaries\`.
- **32-bit + 64-bit targets:** Additionally build `MiniProfiler` for **`Release | Win32`** (or use **Build → Batch Build...** in Visual Studio to build `x64` and `Win32` together) to also produce `Binaries\MiniProfiler_x86.dll`.

Command line (via Visual Studio `MSBuild.exe`):

```powershell
# C# apps + MiniProfiler_x64.dll
msbuild Comprehend.sln /p:Configuration=Release /p:Platform=x64 /m

# Optional: also build MiniProfiler_x86.dll for 32-bit target apps
msbuild MiniProfiler\MiniProfiler.vcxproj /p:Configuration=Release /p:Platform=Win32 /p:SolutionDir="$PWD\" /m
```

## Architecture

Comprehend consists of two main parts:

1. **`MiniProfiler` (C++ / x64 & x86):** A high-throughput CLR profiler (`ICorProfilerCallback8`) supporting **.NET Framework 4.x** and **.NET 6 / 8 / 10+**. Uses lock-free thread-local chunk buffers, an asynchronous background writer thread, compact 9-byte v2 event records, and JIT-time pre-filtering (`FunctionIDMapper2` / `*pbHookFunction = FALSE`).
2. **`Launcher` (.NET 10 WPF):** Launches a target .NET application with the profiler attached, streams `.profile` files with zero-allocation .NET 10 I/O, and provides a virtualized Master-Detail Sequence Trace Explorer to interactively curate and export PlantUML sequence diagrams.

For a detailed deep-dive into the performance techniques (profiler, binary v2 chunk format, .NET 10 reader, and virtualized flat-list tree UI), see [Doc/Performance_Tutorial.md](Doc/Performance_Tutorial.md).

## Usage

### 1. Collect traces

Start `Binaries\Launcher.exe`, select your target `.exe` and an output directory, and click **Launch**.

- **Target bitness:** `Launcher` automatically passes both `CORECLR_PROFILER_PATH_64`/`32` and `COR_PROFILER_PATH_64`/`32` so the CLR loads the matching profiler DLL automatically.
- **Runtime toggle:** You can toggle **Enable Profiling** on and off at runtime (e.g., to skip application startup and only record a specific user action). Attaching to an already running process is not supported.
- **JIT Pre-Filtering (`filters.txt` / `profiler_filters.txt`):**
  - By default, `MiniProfiler` loads `Binaries\filters.txt` and excludes matching methods **at JIT compile time** (`*pbHookFunction = FALSE`), eliminating 90–99% of framework noise (`System.*`, `Microsoft.*`, WPF internals, property getters/setters, etc.) before anything is written to disk.
  - If you want coarser capture-time rules and finer UI-time filtering, create a separate `Binaries\profiler_filters.txt` — the profiler will prefer it automatically while the UI continues using `filters.txt`.

![Capture Profile](Images/image-20200125151207753.png)

### 2. Explore traces and create a sequence diagram

Go to the **Create Call Tree** tab, select a recorded profile, and click **Load**.

- **Edit Filter** opens `filters.txt` to adjust which functions are pre-filtered/banned.
- Clicking **Load** opens the **Sequence Trace Explorer** directly (single-screen Master-Detail view):
  - **Left pane (Entry Functions):**
    - Shows all executed functions with their total invocation count (`N×` across all threads) and a **`ROOT`** badge for functions entered with an empty call stack (e.g., `Main`, thread entry points, or callbacks invoked from filtered framework code such as WPF button clicks).
    - Supports live filtering by module/type/method name, plus **Roots only** and **Show banned** toggles.
    - Clicking any function loads its call trees asynchronously into the right pane.
  - **Right pane (Virtualized Call Tree):**
    - **Trace selector dropdown:** Switch between individual invocations (`Trace #1`, `Trace #2`, …) or `All N traces combined`.
    - **Zoom in / Back:** Right-click any node → **Set as start point (Zoom in)** to focus on a sub-tree; use **← Back** (or `Alt+Left`) to return.
    - **Quick depth selection:** Click **Depth: `1` `2` `3` `All`** to check all non-banned calls up to that depth in one click.
    - **Fast search:** Press `Enter` to filter and highlight matching branches; empty string (`Esc`) resets; **`!`** reveals all nodes while keeping search highlights.
    - **Multi-select & keyboard navigation:** `Ctrl+Click` / `Shift+Click` / `Ctrl+A` for multi-select; `Space` toggles checkmarks on all selected rows; `Left` / `Right` collapses/expands or jumps to parent/child; context menu supports batch branch include/exclude and unfold/collapse.
    - **Live diagram counter:** The footer shows how many calls and classes are currently checked (`Diagram: X calls, Y classes`).
  - **Export:**
    - **Export:** Generates PlantUML using full type names (including namespaces).
    - **Export simplified:** Strips namespaces to show compact class names (falling back to unique names on collisions).

## Notes and limitations

- The generated `.plantuml` file and rendered `.svg` are written to the profile's output directory, and the SVG is opened in the built-in viewer.

![Sequence diagram SVG viewer](Images/image-20200125153650798.png)

- If you uncheck an intermediate call that still leads to a checked child call, the arrow is drawn in **blue** to indicate an indirect call with hidden steps in between.

![Indirect blue call arrow](Images/image-20200125152916959.png)
