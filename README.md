![Comprehend — .NET Runtime Profiler to UML Sequence Diagrams](Images/banner.png)

# Comprehend

Generate UML sequence diagrams from .NET runtime profiler traces — fast, 100% offline, and with minimal dependencies.

## Prerequisites

- **.NET 10 SDK** (`net10.0-windows`)
- **Visual Studio (C++ Desktop Development + MASM)** — required to compile the native C++ `MiniProfiler` DLLs
- **Microsoft Edge WebView2 Runtime** — preinstalled on Windows 10/11 (used by `DiagramViewer.exe` to render SVGs)

> No Java, no PlantUML, no Node.js, and no internet connection are required.

## Building

> **Important:** Do **not** build with `Any CPU` — the `Any CPU` solution configuration skips the native C++ `MiniProfiler` project.

All binaries are collected in `Binaries\`. Building everything takes two steps (plus an optional 32-bit profiler build):

### Option A: Visual Studio + Publish Viewer

1. Select **`Release | x64`** in Visual Studio and build `Comprehend.sln`.
   - Automatically writes `Launcher.exe`, `ProfilerCapture.exe`, `SequenceTraceExplorer.dll`, and `MiniProfiler_x64.dll` directly into `Binaries\`.
2. *(Optional, for profiling 32-bit apps)* Build `MiniProfiler` for **`Release | Win32`** (or use **Build → Batch Build...** for `x64` + `Win32` together).
   - Automatically writes `Binaries\MiniProfiler_x86.dll`.
3. Publish the standalone SVG viewer into `Binaries\Viewer\`:
   ```powershell
   dotnet publish DiagramViewer\DiagramViewer.csproj -c Release -r win-x64 -o Binaries\Viewer
   ```

### Option B: Command Line (Developer PowerShell / `MSBuild.exe`)

```powershell
# 1. Build native MiniProfiler_x64.dll + all C# projects into Binaries\
msbuild Comprehend.sln /p:Configuration=Release /p:Platform=x64 /m

# 2. Optional: also build MiniProfiler_x86.dll for 32-bit target applications
msbuild MiniProfiler\MiniProfiler.vcxproj /p:Configuration=Release /p:Platform=Win32 /p:SolutionDir="$PWD\" /m

# 3. Publish DiagramViewer as a single-file offline executable into Binaries\Viewer\
dotnet publish DiagramViewer\DiagramViewer.csproj -c Release -r win-x64 -o Binaries\Viewer

# 4. Optional: run unit tests
dotnet test UnitTests\UnitTests.csproj -c Release
```

## Runtime Folder Layout & Deployment (No Manual DLL Copy Needed Locally)

When built as shown above, MSBuild automatically places all components into `Binaries\`. You do **not** need to copy `MiniProfiler_*.dll` manually when running from this repo — only `DiagramViewer.exe` must be published to `Binaries\Viewer\`.

Expected layout in `Binaries\`:

```text
Binaries\
├── Launcher.exe                  # Entry UI (load profiles, explore call trees, view diagrams)
├── ProfilerCapture.exe           # Standalone capture UI (can also be launched directly)
├── SequenceTraceExplorer.dll     # Reusable WPF control + trace parser + native SVG renderer
├── MiniProfiler_x64.dll          # Statically linked (/MT) 64-bit CLR profiler (no VC++ redist needed)
├── MiniProfiler_x86.dll          # Statically linked (/MT) 32-bit CLR profiler (optional, for x86 targets)
├── filters.txt                   # Include/exclude patterns (used by profiler + UI)
├── profiler_filters.txt          # Optional: separate coarser filter list preferred by MiniProfiler
└── Viewer\
    └── DiagramViewer.exe         # 1.3 MB single-file offline SVG viewer
```

### Integrating into Another Application (e.g. `CSharpCodeAnalyst`)

The components are intentionally decoupled so they can be reused cleanly in another WPF app without dependency conflicts:

- **Native profiler + capture:** Copy `MiniProfiler_x64.dll` (and optionally `MiniProfiler_x86.dll`), `ProfilerCapture.exe`, `SequenceTraceExplorer.dll`, and `filters.txt` into a folder (for example, `Profiler\`). `ProfilerCapture.exe` looks for `MiniProfiler_*.dll` and `filters.txt` in **its own directory** — no COM registration or admin privileges are required (`COR_PROFILER_PATH` / `CORECLR_PROFILER_PATH` are passed via environment variables).
  - CLI support: `ProfilerCapture.exe --target "C:\path\App.exe" --output "C:\traces"`
- **Trace explorer UI:** Copy or reference `SequenceTraceExplorer` (**0 NuGet packages, 0 project references**) and embed `<ste:SequenceTraceExplorerControl />`. Supports loading from disk (`LoadProfileAsync`) or binding a pre-indexed profile (`LoadPreloadedProfile`).
- **Diagram viewer:** Copy the single file `Binaries\Viewer\DiagramViewer.exe` into a `Viewer\` subfolder (or next to your host `.exe`). It uses its own isolated WebView2 user-data directory (`%TEMP%\Comprehend.DiagramViewer.WebView2`) so it never conflicts with a host application's own WebView2 instance.
  - CLI support: `DiagramViewer.exe path\to\diagram.svg` or pipe SVG directly via `DiagramViewer.exe --stdin --title "My Diagram"`.

## Architecture

| Project | Role | External Dependencies |
|---|---|---|
| **`MiniProfiler`** (C++ / x64 & x86) | High-throughput CLR profiler (`ICorProfilerCallback8`) for **.NET Framework 4.x** and **.NET 6 / 8 / 10+**. Lock-free thread-local chunk buffers, async writer thread, compact 9-byte v2 events, JIT-time pre-filtering (`FunctionIDMapper2` / `*pbHookFunction = FALSE`). | None — statically linked (`/MT`), depends only on `KERNEL32.dll` & `USER32.dll` |
| **`SequenceTraceExplorer`** (.NET 10 WPF) | Zero-allocation `.profile`/`.index` streaming reader, `ProfileSummary`, `CallTree`, virtualized flat-list Master-Detail explorer control, and native PlantUML-style monochrome SVG sequence diagram renderer (`SvgSequenceBuilder`). | **0 NuGets, 0 ProjectRefs** |
| **`ProfilerCapture`** (.NET 10 WPF) | Lightweight standalone capture UI for launching target `.exe` processes with live profiling on/off toggle. | Only `SequenceTraceExplorer` (0 NuGets) |
| **`DiagramViewer`** (.NET 10 WPF) | Single-file offline SVG viewer (~1.3 MB) with smooth wheel-zoom, drag/keyboard pan, sticky participant headers on tall diagrams, copy/save SVG, and Open in Browser. | `Microsoft.Web.WebView2` (self-contained inside the single-file EXE) |
| **`Launcher`** (.NET 10 WPF) | Main application tying `Load Profile...` (plus Drag & Drop / CLI arg), `Edit Filter`, `Capture Profile...`, `SequenceTraceExplorerControl`, and `DiagramViewer.exe` together. | Only `SequenceTraceExplorer` (0 NuGets) |

For a deep dive into the performance engineering (profiler hooks, lock-free thread-local chunks, binary v2 format, .NET 10 reader, and virtualized flat-list tree UI), see [Doc/Performance_Tutorial.md](Doc/Performance_Tutorial.md).

## Usage

### 1. Capture a Profile

Click **Capture Profile...** in `Binaries\Launcher.exe` (or run `Binaries\ProfilerCapture.exe` directly), select your target `.exe` and an output folder, and click **Launch**.

- **Automatic bitness selection:** Both `CORECLR_PROFILER_PATH_64`/`32` and `COR_PROFILER_PATH_64`/`32` are set automatically so the CLR loads the matching `MiniProfiler` DLL.
- **Runtime toggle:** Toggle **Enable Profiling** on/off while the target runs (e.g., to skip startup and record only a specific user action). Attaching to an already running process is not supported.
- **JIT Pre-Filtering (`filters.txt` / `profiler_filters.txt`):**
  - By default, `MiniProfiler` reads `filters.txt` from the profiler folder and excludes matching methods **at JIT compile time** (`*pbHookFunction = FALSE`), eliminating 90–99% of framework noise (`System.*`, `Microsoft.*`, WPF internals, getters/setters, C++/CLI CRT helpers) before events are recorded.
  - To use coarser capture-time rules and finer UI-time filtering, place a separate `profiler_filters.txt` next to `MiniProfiler_*.dll` — the profiler will prefer it automatically while the UI continues using `filters.txt`.

### 2. Explore Traces & Generate Sequence Diagrams

In `Binaries\Launcher.exe`, click **Load Profile...** (or drag & drop a `.profile` file onto the window, or pass the `.profile` path as a command-line argument).

- **Left pane (Entry Functions):**
  - Lists all executed functions (`CallCount > 0`) with their total call count (`N×` across all threads) and a **`ROOT`** badge for functions entered with an empty call stack (e.g., `Main`, thread entries, or callbacks invoked from filtered framework code like WPF click handlers).
  - Live text filter by module/type/method name, plus **Roots only** and **Show banned** toggles.
  - Rapidly clicking through functions uses debouncing and cooperative cancellation so the UI always stays responsive.
- **Right pane (Virtualized Call Tree):**
  - **Trace selector dropdown:** Switch between individual invocations (`Trace #1`, `Trace #2`, … up to 200 variations) or the combined view.
  - **Zoom in / Back:** Right-click any node → **Set as start point (Zoom in)** to focus on a sub-tree; use **← Back** (or `Alt+Left`) to return.
  - **Quick depth selection:** Click **Depth: `1` `2` `3` `All`** to include all non-banned calls up to that depth in one click.
  - **Fast search:** Press `Enter` to filter and highlight matching branches; empty string (`Esc`) resets; **`!`** reveals all nodes while keeping search highlights.
  - **Multi-select & keyboard navigation:** `Ctrl+Click` / `Shift+Click` / `Ctrl+A`; `Space` toggles checkmarks on all selected rows; `Left` / `Right` collapses/expands or jumps to parent/child; context menu supports batch branch include/exclude and unfold/collapse.
  - **Live diagram counter:** Footer displays how many calls and classes are currently included (`Diagram: X calls, Y classes`).
- **View Diagram / View Simplified:**
  - **View Diagram:** Generates a monochrome UML SVG using full type names (with namespaces).
  - **View Simplified:** Strips namespaces to compact class names (keeping unique names on collisions; hovering any truncated box or arrow shows the full name as a tooltip).
  - The SVG is streamed directly via `stdin` to `DiagramViewer.exe` — nothing is written to disk unless you click **Save SVG...** in the viewer.
  - **Visual conventions:**
    - **Solid arrows:** Direct calls.
    - **Dashed arrows:** Indirect calls (when intermediate callers between source and target were unchecked).
    -  <
    - **Sticky headers:** When panning/scrolling down very tall diagrams in `DiagramViewer.exe`, the top participant boxes stay pinned to the top edge of the viewport.
