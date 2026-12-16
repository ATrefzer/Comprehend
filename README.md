![Comprehend — .NET Runtime Profiler to UML Sequence Diagrams](Images/banner.png)

# Comprehend

Generate UML sequence diagrams from .NET runtime profiler traces — fast, 100% offline.

## Prerequisites

- **.NET 10 SDK** (`net10.0-windows`)
- **Visual Studio (C++ Desktop Development + MASM)** — required to compile the native C++ `MiniProfiler` DLLs
- **Microsoft Edge WebView2 Runtime** — preinstalled on Windows 10/11 (used by `DiagramViewer.exe` to render SVGs)

## Building

> **Important:** Do **not** build with `Any CPU` — the `Any CPU` solution configuration skips the native C++ `MiniProfiler` project.

All binaries are collected in `Binaries\`. Building everything takes two steps (plus an optional 32-bit profiler build):

### Option A: Visual Studio + Publish Viewer

1. Select **`Release | x64`** in Visual Studio and build `Comprehend.sln`.
   - Automatically writes `Launcher.exe`, `ProfilerCapture.exe`, `SequenceTraceExplorer.dll`, and `MiniProfiler_x64.dll` directly into `Binaries\`.
2. *(Optional, for profiling 32-bit apps)* Build `MiniProfiler` for **`Release | Win32`** (or use **Build → Batch Build...** for `x64` + `Win32` together).
   - Automatically writes `Binaries\MiniProfiler_x86.dll`.
3. Publish the standalone SVG viewer into `Binaries\`:
   ```powershell
   dotnet publish DiagramViewer\DiagramViewer.csproj -c Release -r win-x64 -o Binaries
   ```

### Option B: Command Line (Developer PowerShell / `MSBuild.exe`)

```powershell
# 1. Build native MiniProfiler_x64.dll + all C# projects into Binaries\
msbuild Comprehend.sln /p:Configuration=Release /p:Platform=x64 /m

# 2. Optional: also build MiniProfiler_x86.dll for 32-bit target applications
msbuild MiniProfiler\MiniProfiler.vcxproj /p:Configuration=Release /p:Platform=Win32 /p:SolutionDir="$PWD\" /m

# 3. Publish DiagramViewer as a single-file offline executable into Binaries\
dotnet publish DiagramViewer\DiagramViewer.csproj -c Release -r win-x64 -o Binaries

# 4. Optional: run unit tests
dotnet test UnitTests\UnitTests.csproj -c Release
```

## Runtime Folder Layout & Deployment (No Manual DLL Copy Needed Locally)

When built as shown above, MSBuild automatically places all components into `Binaries\`. You do **not** need to copy `MiniProfiler_*.dll` manually when running from this repo — only `DiagramViewer.exe` must be published into `Binaries\`.

Expected layout in `Binaries\`:

```text
Binaries\
├── Launcher.exe                  # Entry UI (load profiles, explore call trees, view diagrams)
├── ProfilerCapture.exe           # Standalone capture UI (can also be launched directly)
├── DiagramViewer.exe             # 1.3 MB single-file offline SVG viewer
├── SequenceTraceExplorer.dll     # Reusable WPF control + trace parser + native SVG renderer
├── MiniProfiler_x64.dll          # Statically linked (/MT) 64-bit CLR profiler (no VC++ redist needed)
├── MiniProfiler_x86.dll          # Statically linked (/MT) 32-bit CLR profiler (optional, for x86 targets)
├── filters.txt                   # Include/exclude patterns (used by profiler + UI)
└── profiler_filters.txt          # Optional: separate coarser filter list preferred by MiniProfiler
```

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

![Capture traces](Images/capture.png)

Click **Capture Profile...** in `Binaries\Launcher.exe` (or run `Binaries\ProfilerCapture.exe` directly), pick your target `.exe` and an output folder, and click **Launch**.

- Toggle **Enable Profiling** while the target runs to record only the action you care about (e.g. skip application startup). Attaching to an already running process is not supported.
- `MiniProfiler` automatically picks x64 or x86 to match the target and filters out noise at JIT compile time using `filters.txt` (see [Filtering](#filtering-filterstxt) below).

### 2. Pick Entry Method, Trace & Calls

![Analyze traces](Images/main.png)

1. Click **Load Profile...** in `Binaries\Launcher.exe` (or drag & drop a `.profile` file onto the window).
2. **Choose an entry function** on the left — **`ROOT`** marks top-level entries (e.g. `Main`, thread roots, or UI callbacks entering from filtered framework code).
3. **Select a trace** from the dropdown on the right (if the method was invoked multiple times) and **check the calls** you want included in your diagram.

*Handy shortcuts:* Multi-select + `Space` toggles checkmarks in bulk; right-click any node → **Set as start point (Zoom in)** focuses on a sub-tree; typing **`!`** in the tree search shows all nodes again while keeping search highlights.

### 3. View or Export the Diagram

![View diagram](Images/viewer.png)

- **View Diagram / View Simplified** opens the interactive SVG viewer (full type names vs. short class names; hover any box or arrow for full names). Use **Save SVG...** in the viewer if you want to keep the file.
- **Copy Mermaid** copies Mermaid `sequenceDiagram` text straight to the clipboard for Markdown docs (GitHub, GitLab, Obsidian, VS Code; hold `Shift` for full namespaces).
- **Solid arrows** represent direct calls; **dashed arrows** indicate indirect calls where intermediate callers were unchecked.

## Filtering (`filters.txt`)

Both `MiniProfiler` (at JIT compile time) and the UI match rules against the full function name `Module.dll!Namespace.Type.Method`.

- **No rules:** Everything is included.
- **Only `@exclude_function_patterns` (default):** Everything is included except matches.
- **Only `@include_function_patterns` (whitelist):** Everything is excluded by default; only matching functions are recorded/shown.
- **Both include and exclude:** Starts excluded → include allows matches → **exclude always overrides include**.

**Tip for large apps:** Instead of excluding dozens of third-party assemblies, use an include whitelist for your own assemblies plus a few excludes for noise:

```text
@include_function_patterns
^MyApp\.

@exclude_function_patterns
get_
set_
```

*(Optional: place a separate `profiler_filters.txt` next to `MiniProfiler_*.dll` if you want broader capture-time rules while keeping stricter UI-time rules in `filters.txt`.)*
