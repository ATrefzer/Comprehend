# Performance-Engineering in der Praxis: Ein Tutorial anhand von *Comprehend*

Dieses Tutorial erklärt Schritt für Schritt **alle Performance-Techniken**, die wir beim Umbau von *Comprehend* (C++-Profiler, .NET-10-Parser und WPF-UI) eingesetzt haben.  
Es setzt **kein Vorwissen in Low-Level-Optimierung** voraus – jede Technik beginnt mit dem *Warum*, einer einfachen Analogie und einem konkreten *Vorher/Nachher*-Vergleich aus dem Projekt.

---

## Inhaltsverzeichnis

1. [Grundlagen: Warum ist Software überhaupt langsam?](#1-grundlagen-warum-ist-software-überhaupt-langsam)
2. [Teil 1 – Der C++-Profiler (`MiniProfiler`)](#2-teil-1--der-c-profiler-miniprofiler)
   - [1.1 Arbeit gar nicht erst machen: JIT-Vorfilterung (`*pbHookFunction = FALSE`)](#11-arbeit-gar-nicht-erst-machen-jit-vorfilterung-pbhookfunction--false)
   - [1.2 Modul-Caching & Hybrid-Filter (Literal statt Regex)](#12-modul-caching--hybrid-filter-literal-statt-regex)
   - [1.3 Lock-Contention eliminieren: Thread-Local Buffers (TLS)](#13-lock-contention-eliminieren-thread-local-buffers-tls)
   - [1.4 Producer-Consumer, Background-Writer & Deadlock-freies Backpressure](#14-producer-consumer-background-writer--deadlock-freies-backpressure)
   - [1.5 Kompaktes Binärformat & Zero-Copy-Schreiben](#15-kompaktes-binärformat--zero-copy-schreiben)
   - [1.6 x64-Assembly-Hooks, `XMM`-Register & Stack-Alignment (`AND RSP, -16`)](#16-x64-assembly-hooks-xmm-register--stack-alignment-and-rsp--16)
3. [Teil 2 – Das Einlesen in C# / .NET 10 (`Launcher`)](#3-teil-2--das-einlesen-in-c--net-10-launcher)
   - [2.1 Warum `new` in heißen Schleifen langsam ist (Heap, Stack & GC)](#21-warum-new-in-heißen-schleifen-langsam-ist-heap-stack--gc)
   - [2.2 Zero-Allocation Streaming (`RandomAccess`, `ArrayPool`, `Span<byte>`)](#22-zero-allocation-streaming-randomaccess-arraypool-spanbyte)
   - [2.3 Die Progress-Bar- und Syscall-Falle](#23-die-progress-bar--und-syscall-falle)
   - [2.4 Fast-Skip-Loop & `Unsafe.ReadUnaligned` (4,1 GB/s im `CallTree`)](#24-fast-skip-loop--unsafereadunaligned-41-gbs-im-calltree)
   - [2.5 Direct-Mapped L1-Caches & Single-Pass-BFS (`CallGraph`)](#25-direct-mapped-l1-caches--single-pass-bfs-callgraph)
   - [2.6 Lazy Allocation (Blattknoten sparen 80 % Listen)](#26-lazy-allocation-blattknoten-sparen-80--listen)
4. [Teil 3 – Schnelle WPF-UI (`CallTreeExplorerView`)](#4-teil-3--schnelle-wpf-ui-calltreeexplorerview)
   - [3.1 UI-Virtualisierung & Container-Recycling (`ListView` statt `TreeView`)](#31-ui-virtualisierung--container-recycling-listview-statt-treeview)
   - [3.2 Der Flat-DFS-Trick mit `SubtreeEnd` (O(1) Auf-/Zuklappen)](#32-der-flat-dfs-trick-mit-subtreeend-o1-auf-zuklappen)
   - [3.3 Suche in 8 ms: Deduplizierung & `BulkObservableCollection`](#33-suche-in-8-ms-deduplizierung--bulkobservablecollection)
5. [Die 7 goldenen Daumenregeln für Performance](#5-die-7-goldenen-daumenregeln-für-performance)
6. [Übersicht: Wo steckt welche Technik im Code?](#6-übersicht-wo-steckt-welche-technik-im-code)

---

## 1. Grundlagen: Warum ist Software überhaupt langsam?

Bevor man Code optimiert, braucht man ein Gefühl für **Größenordnungen**. Nicht alle Operationen im Computer sind gleich teuer – manche sind **millionenfach langsamer** als andere.

### Die wichtigsten Zeit-Größenordnungen

Stell dir vor, eine einzelne CPU-Instruktion dauert **1 Sekunde** (in echt ~0,3 Nanosekunden):

| Operation | Echte Zeit | Umrechnung (1 Instruktion = 1 Sek.) |
| :--- | :---: | :---: |
| 1 CPU-Rechenoperation (`a + b`) | ~0,3 ns | **1 Sekunde** |
| Lesen aus **L1-Cache** (32–64 KB direkt am Kern) | ~1 ns | **3 Sekunden** |
| Lesen aus **L2/L3-Cache** | ~4–15 ns | **12–45 Sekunden** |
| Lesen aus **RAM** (Hauptspeicher) | ~70–100 ns | **~4 Minuten** |
| `Dictionary`-Lookup (Hash + RAM-Sprung) | ~20–60 ns | **~1–3 Minuten** |
| Lock erwerben **ohne Streit** (`CRITICAL_SECTION`) | ~15–25 ns | **~1 Minute** |
| Lock erwerben **mit Streit** (mehrere Threads warten) | ~1.000–50.000 ns | **1 Stunde – 2 Tage!** |
| **System Call** ins OS (`WriteFile`, `ReadFile`, `stream.Position`) | ~1.000–5.000 ns | **1 – 4 Stunden** |
| **NVMe-SSD** sequentiell lesen (4 MB am Stück) | ~3–5 GB/s | extrem schnell im Bulk |
| **NVMe-SSD** viele winzige Zugriffe (z.B. je 10 Bytes) | katastrophal | Syscall-Overhead dominiert alles |

> **Die wichtigste Erkenntnis:**  
> Wenn eine Schleife **100 Mal** läuft, ist fast alles egal.  
> Wenn eine Schleife **50.000.000 Mal** läuft (wie bei Profiler-Events), dann entscheiden **ein paar Nanosekunden pro Durchlauf** über *0,1 Sekunden* vs. *30 Sekunden*!
>
> Rechnung: `50.000.000 × 20 ns = 1 Sekunde`.  
> Aber `50.000.000 × 500 ns = 25 Sekunden`!

### Was ist der "Hotpath" (heißer Pfad)?

Als **Hotpath** bezeichnet man den Code, der millionen- oder milliardenfach ausgeführt wird:
- Im Profiler: `OnEnter`, `OnLeave`, `OnTailCall`.
- Im Parser: die Schleife über die Events in der `.profile`-Datei.
- In der UI: das Erzeugen von Zeilen beim Scrollen und die Schleife bei der Suche.

**Goldene Regel:** Alles, was selten passiert (z.B. 1× pro App-Start, 1× pro Thread oder 1× pro geladener DLL), nennen wir **Coldpath**. Arbeit vom Hotpath in den Coldpath zu verschieben, ist eine der wirksamsten Techniken überhaupt.

---

## 2. Teil 1 – Der C++-Profiler (`MiniProfiler`)

### Das Ausgangsproblem

```
[Vorher] Jeder einzelne Methodenaufruf (auch System.String.Equals, List.Add, get_Count):
  .NET Methode
    → CLR Hook (mit COR_PRF_ENABLE_FRAME_INFO)
      → COM-Aufruf GetCurrentThreadID()
        → Globaler Lock (alle Threads stehen Schlange!)
          → 3x virtueller BinaryWriter-Aufruf (18 Bytes)
            → gelegentlich synchrones WriteFile() IM LOCK!
```

Ergebnis: Die Ziel-App wurde 10x–50x langsamer, und selbst kleine Programme erzeugten **5+ GB** Daten.

---

### 1.1 Arbeit gar nicht erst machen: JIT-Vorfilterung (`*pbHookFunction = FALSE`)

**Die schnellste Arbeit ist die, die gar nicht erst passiert.**

Wenn .NET eine C#-Methode zum ersten Mal ausführt, übersetzt der **JIT-Compiler** (Just-In-Time) den IL-Bytecode in Maschinencode. Dabei ruft die .NET-Runtime einmalig unseren Callback `FunctionIDMapper2` auf:

```cpp
UINT_PTR __stdcall FunctionIDMapperFunc(
    FunctionID funcId,
    void* clientData,
    BOOL* pbHookFunction) // <-- DER ZAUBER-SCHALTER!
```

- Setzt man `*pbHookFunction = TRUE`, baut der JIT am Anfang und Ende der Methode Aufrufe an unseren Profiler ein (und schaltet dafür sogar Optimierungen wie *Inlining* ab).
- Setzt man `*pbHookFunction = FALSE`, baut der JIT **überhaupt keinen Hook ein**. Die Methode läuft mit **100 % Originalgeschwindigkeit** und erzeugt **0 Bytes** Daten!

**Vorher:** Wir haben *alles* gehookt (`System.*`, `mscorlib.*`, `PresentationCore.*`, `get_*`, `set_*`), Milliarden Events auf Platte geschrieben und erst Stunden später im C#-Launcher weggefiltert.  
**Nachher:** Wir prüfen bereits in `FunctionIDMapperFunc` gegen `filters.txt`. Bei 90–99 % der Methoden setzen wir `*pbHookFunction = FALSE`.

> **Wichtiger Nebeneffekt für Sequenzdiagramme:**  
> Wenn `MeinCode → System.Linq.Where → MeinCallback` läuft und `System.*` nicht gehookt wird, geht der Zusammenhang **nicht verloren**: `MeinCode` liegt auf dem Call-Stack, `Where` erzeugt kein Event, und `MeinCallback` wird trotzdem als Kind von `MeinCode` erkannt.

---

### 1.2 Modul-Caching & Hybrid-Filter (Literal statt Regex)

Auch `FunctionIDMapperFunc` läuft in einer großen App (z.B. mit Roslyn + WPF) durchaus 30.000 Mal beim Start. Zwei Dinge machten ihn langsam:

1. **Redundante COM-Abfragen pro Methode:**  
   Vorher fragte `ProfilerApi::CreateFunctionInfo` bei *jeder* Methode die .NET-Runtime erneut nach dem Modulnamen (`GetModuleInfo`) und zerlegte den Dateipfad – obwohl tausende Methoden aus derselben DLL kommen (z.B. `System.Private.CoreLib.dll`).
   - **Lösung:** Ein Cache `ModuleID → { moduleName, isGuaranteedExcluded }`, geschützt mit einem **`SRWLOCK`** (Slim Reader/Writer Lock).
   - *Warum `SRWLOCK` statt `mutex`?* Ein `SRWLOCK` erlaubt **beliebig vielen Threads gleichzeitig zu lesen** (`AcquireSRWLockShared`). Nur die ~50 Male, wenn eine komplett neue DLL geladen wird, sperrt er kurz exklusiv (`AcquireSRWLockExclusive`).
   - **Modul-Fast-Reject:** Wenn schon der Modulname (`System.Private.CoreLib.dll!`) gegen eine Exclude-Regel wie `System.` passt, wissen wir sofort: *Jede einzelne der 20.000 Methoden in dieser DLL ist ausgeschlossen.* Wir überspringen `GetTokenAndMetaDataFromFunction`, `GetMethodProps` und `GetTypeDefProps` komplett!

2. **Hybrid-Filter (warum wir `std::wregex` vermeiden):**  
   Reguläre Ausdrücke (`std::wregex` in C++) sind sehr mächtig, aber tausendfach langsamer als eine einfache Textsuche.  
   Schaut man sich `filters.txt` an, sind fast alle Regeln trivial:
   - `System\..*` bedeutet einfach: *Enthält den Text `"System."`*
   - `get_` bedeutet einfach: *Enthält den Text `"get_"`*

   In `FunctionFilter::CompileRule` analysieren wir daher jede Regel einmalig beim Laden:
   - Enthält sie keine echten Regex-Sonderzeichen (nach Entfernen von `.*` am Ende und Ent-Escapen von `\.`), wird sie als **reiner Text-Treffer (`std::wstring::find`)** gespeichert.
   - Nur echte komplexe Regex-Ausdrücke (z.B. mit `|` oder `[0-9]`) landen wirklich in `std::wregex`.

---

### 1.3 Lock-Contention eliminieren: Thread-Local Buffers (TLS)

**Analogie Supermarkt:**
- **Vorher (Globaler Lock):** 8 Kunden (CPU-Kerne) laufen im Supermarkt herum. Für **jedes einzelne Produkt**, das jemand in die Hand nimmt, muss er an **einer einzigen Kasse** anstehen, zahlen und wieder zurücklaufen. Die Kunden stehen 95 % der Zeit in der Schlange – mehr Kerne machen es sogar *langsamer*!
- **Nachher (Thread-Local Buffer):** Jeder Kunde bekommt seinen **eigenen Einkaufswagen** (einen 72-KB-Puffer für `8.192` Events). Er wirft 8.192 Produkte ohne jemanden zu fragen in seinen eigenen Wagen. Erst wenn der Wagen voll ist, schiebt er ihn ans Band und holt sich einen neuen leeren Wagen.

Technisch heißt der "eigene Einkaufswagen" **TLS (Thread-Local Storage)**:

```cpp
// Jeder Thread hat seine eigene, private Instanz dieser Zeiger-Variable!
thread_local void* t_threadContext = nullptr;
```

Im Hotpath (`OnEnter`) passiert jetzt **kein Lock, kein COM-Aufruf, kein Syscall**:

```cpp
const uint32_t idx = chunk->header.eventCount;
chunk->events[idx].token = TokenEnter;
chunk->events[idx].functionId = funcId;
chunk->header.eventCount = idx + 1;

if (idx + 1 >= CHUNK_CAPACITY) {
    SubmitFullChunk(ctx); // <-- passiert nur 1x pro 8.192 Events!
}
```

**Der gesamte Hotpath sind ~10 Maschinenbefehle im L1-Cache!**  
Auch die `ThreadID` müssen wir nicht mehr bei jedem Event über COM abfragen – sie wird **einmalig** ermittelt, wenn der Thread seinen `ThreadContext` anlegt, und dann einfach gemerkt.

#### Cache-Line-Padding (False Sharing vermeiden)
CPUs laden Speicher nicht byteweise, sondern immer in **64-Byte-Blöcken (Cache Lines)**. Liegen die `ThreadContext`-Objekte von Thread 1 und Thread 2 direkt nebeneinander in derselben 64-Byte-Cache-Line, invalidieren sich beide Kerne bei jedem Schreibzugriff gegenseitig den Cache (*False Sharing*).  
Deshalb füllen wir `ThreadContext` mit `uint8_t cacheLinePadding[48]` auf mindestens 64 Bytes auf – jeder Thread hat seine eigene Cache Line.

---

### 1.4 Producer-Consumer, Background-Writer & Deadlock-freies Backpressure

Vorher hat ein Worker-Thread direkt `WriteFile()` auf die Festplatte aufgerufen, wenn der Puffer voll war – währenddessen standen alle anderen Threads still.

Jetzt arbeiten wir nach dem **Producer-Consumer-Muster**:

```mermaid
flowchart LR
    T1["Thread 1 (TLS Chunk 72 KB)"] -->|voll: Pointer pushen| Q["_pendingQueue (FIFO)"]
    T2["Thread 2 (TLS Chunk 72 KB)"] -->|voll: Pointer pushen| Q
    T3["Thread N (TLS Chunk 72 KB)"] -->|voll: Pointer pushen| Q
    Q --> W["Background Writer-Thread\n1x WriteFile() pro Chunk"]
    W -->|Chunk leeren & zurückgeben| P["_freePool (Recycling)"]
    P -->|leeren Chunk holen| T1
```

Drei wichtige Details dabei:
1. **Object Pooling (`_freePool`):** Statt ständig `new EventChunk` und `delete EventChunk` aufzurufen (Heap-Locks!), werden leere Chunks nach dem Schreiben in `_freePool` recycelt. Überschreitet der Pool nach einem Thread-Peak `MAX_FREE_POOL = 64`, werden überschüssige Chunks wieder freigegeben.
2. **Entkopplung von Disk-I/O:** Der Mutex `_queueMutex` wird nur für ~20 Nanosekunden gehalten, um einen **8-Byte-Pointer** in einen `std::vector` zu schieben. Das langsame `WriteFile()` läuft **außerhalb jedes Locks** im eigenen Writer-Thread.
3. **Deadlock-freies Backpressure:** Was, wenn die CPU schneller Events produziert, als die Festplatte wegschreiben kann? Ohne Bremse würde der RAM volllaufen.
   - **Falle:** Begrenzt man die *Gesamtzahl* aller Chunks (z.B. auf 128), und eine App hat 150 gleichzeitig lebende Threads, die je 1 Event schreiben, hängen Thread 129..150 im Deadlock!
   - **Saubere Lösung:** Lebende Threads dürfen immer ihren eigenen aktiven 72-KB-Chunk holen (`AcquireChunk` blockiert nie). Gebremst wird **nur** beim Einreihen in `_pendingQueue`, wenn dort bereits `>= 256` volle Chunks (~18 MB) auf die Festplatte warten. Da der Writer-Thread `_pendingQueue` garantiert leert, ist ein Deadlock mathematisch ausgeschlossen.

---

### 1.5 Kompaktes Binärformat & Zero-Copy-Schreiben

**Vorher (Format v1):** Jedes Event schrieb `2 B Token + 8 B ThreadID + 8 B FunctionID = 18 Bytes` (also 36 Bytes pro Funktionsaufruf). Dazu 3 separate virtuelle Aufrufe (`WriteUInt16`, `WriteUInt64`, `WriteUInt64`) mit jeweils `memcpy_s`.

**Nachher (Format v2):** Da ein Chunk ohnehin immer genau einem Thread gehört, steht die `ThreadID` **nur noch 1× im 16-Byte-Chunk-Header**! Pro Event bleiben `1 B Token + 8 B FunctionID = 9 Bytes` (exakt **halbe Dateigröße** bei vollen 64-Bit-IDs und ohne Kompression).

Der Trick für **Zero-Copy-Schreiben**: Die Speicherstruktur in C++ entspricht **Byte für Byte** dem Dateiformat auf der Festplatte (`#pragma pack(push, 1)` verhindert, dass der Compiler unsichtbare Füll-Bytes zwischen `uint8_t` und `uint64_t` einfügt):

```cpp
#pragma pack(push, 1)
struct ProfileChunkHeader {
    uint64_t threadId;
    uint32_t eventCount;
    uint32_t reserved;
};

struct ProfileEventRecord {
    uint8_t  token;
    uint64_t functionId;
};

struct EventChunk {
    ProfileChunkHeader header;
    ProfileEventRecord events[CHUNK_CAPACITY + 1];
};
#pragma pack(pop)
```

Damit schreibt der Writer-Thread einen kompletten 72-KB-Chunk mit **einem einzigen `WriteFile`-Aufruf** ohne eine einzige Kopie:

```cpp
WriteFile(_fileHandle, chunk, sizeof(ProfileChunkHeader) + count * 9, &written, nullptr);
```

---

### 1.6 x64-Assembly-Hooks, `XMM`-Register & Stack-Alignment (`AND RSP, -16`)

Die CLR-Profiling-API ruft unsere Enter/Leave-Hooks **mitten im Maschinencode** der JIT-kompilierten .NET-Methode auf. Dabei gelten zwei strikte Regeln:

1. **Kein `COR_PRF_ENABLE_FRAME_INFO`:**  
   Vorher nutzten wir `SetEnterLeaveFunctionHooks3WithInfo`, was die CLR zwingt, bei jedem Aufruf ein `COR_PRF_ELT_INFO`-Objekt zu bauen – obwohl wir gar keine Funktionsargumente auslesen. Der Wechsel auf `SetEnterLeaveFunctionHooks3` spart spürbar Overhead.

2. **3-Instruktionen-Fast-Path bei deaktivierter Aufnahme:**  
   Ist das Häkchen *"Enable Profiling"* aus, prüft `Hooks_x64.asm` sofort ein einzelnes globales Byte `g_profilingEnabled`:
   ```asm
   EnterNakedFunc PROC
       CMP BYTE PTR [g_profilingEnabled], 0
       JNE EnterSlowPath
       RET
   EnterNakedFunc ENDP
   ```
   Bei `0` werden weder Register gesichert noch C++-Code betreten (~1 ns Overhead).

3. **Register sichern (`GPR` + `XMM0–XMM5`) und Stack-Alignment (`AND RSP, -16`):**  
   Eine .NET-Methode hält ihre Parameter und Fließkomma-Ergebnisse in CPU-Registern (`RAX, RCX, RDX, R8–R11` und den 128-Bit-SSE/Float-Registern `XMM0–XMM5`). Unser C++-Code (`OnEnter`) darf diese Register aber frei überschreiben! Deshalb muss unser Assembly-Stub sie vorher auf dem Stack sichern und nachher exakt wiederherstellen.

   **Die x64-Alignment-Falle (die wir bei `CSharpCodeAnalyst.exe` live erlebt haben!):**  
   Der Befehl `MOVAPS` (Aligned Move) verlangt, dass die Zieladresse ein **Vielfaches von 16** ist. Wenn der .NET-JIT einen Hook (z.B. bei TailCalls oder komplexen Methoden) mit einem um 8 Byte verschobenen Stack-Pointer `RSP` aufruft, stürzt `MOVAPS` sofort mit **`0xC0000005` (Access Violation)** ab!  
   **Lösung:** Wir merken uns den alten Stack-Pointer in `RBP`, runden `RSP` per Bitmaske auf das nächste 16er-Vielfache ab (`AND RSP, -16`), nutzen das fehlertolerante `MOVDQU` für `XMM0–XMM5`, rufen `OnEnter` mit garantiert 16-Byte-aligned Stack auf und stellen am Ende mit `MOV RSP, RBP` alles wieder her.

---

## 3. Teil 2 – Das Einlesen in C# / .NET 10 (`Launcher`)

Nach dem Umbau des Profilers liest `Launcher` auf **.NET 10** eine 368-MB-Datei (40,9 Millionen Events) in **84 ms** (CallTree) bzw. **194 ms** (CallGraph). Hier sind die Techniken dahinter.

---

### 2.1 Warum `new` in heißen Schleifen langsam ist (Heap, Stack & GC)

In C# gibt es zwei Arten von Speicher:
- **Stack (Werttypen / `struct` / `Span<T>`):** Kostet quasi 0 Zeit zum Anlegen und wird beim Verlassen der Methode automatisch freigegeben – der Garbage Collector (GC) merkt nichts davon.
- **Heap (Klassen / `new MeinObjekt()`):** Muss vom GC verwaltet werden.

**Was vorher beim Lesen einer 5-GB-Datei (~280 Mio. Events) passierte:**
1. `ProfileParser` machte `new ProfilerEvent()` + `yield return` → **280 Mio. Heap-Objekte** (~10 GB Müll!).
2. `CallTree` machte `new TreeCall(...)` (inkl. `new List<TreeCall>()`) **bevor** geprüft wurde, ob das Event überhaupt innerhalb der gesuchten Startfunktion liegt → weitere **~280 Mio. weggeworfene Heap-Objekte**!

Insgesamt musste der Garbage Collector über **20 GB Wegwerf-Objekte** anlegen und wieder wegräumen – nur um eine Datei zu scannen!

---

### 2.2 Zero-Allocation Streaming (`RandomAccess`, `ArrayPool`, `Span<byte>`)

Statt `BinaryReader` (virtuelle Aufrufe, winziger 4-KB-Standardpuffer) und `yield return` (`IEnumerator`-State-Machine) nutzen wir moderne .NET-Primitives:

1. **`File.OpenHandle(..., FileOptions.SequentialScan)` + `RandomAccess.Read`:**  
   Teilt Windows mit: *"Wir lesen diese Datei stur von vorn nach hinten."* Windows lädt die nächsten Megabytes automatisch im Hintergrund von der SSD vor (*Read-Ahead*).
2. **`ArrayPool<byte>.Shared.Rent(4 * 1024 * 1024)`:**  
   Wir leihen uns **einmalig** einen 4-MB-Puffer aus dem .NET-Pool und geben ihn am Ende zurück – **0 GC-Allokationen** für I/O.
3. **`ReadOnlySpan<byte>`:**  
   Ein `Span<T>` ist ein winziger Stack-Wert (nur 16 Byte: ein Zeiger + eine Länge), der auf ein Stück innerhalb unseres 4-MB-Puffers zeigt – **ohne Bytes zu kopieren**!  
   Der Parser ruft für jeden Chunk im 4-MB-Puffer einfach unseren Callback auf:
   ```csharp
   onChunk(threadId, buffer.AsSpan(pos + 16, payloadBytes), eventCount);
   ```

---

### 2.3 Die Progress-Bar- und Syscall-Falle

Vorher stand mitten in der 280-Millionen-Schleife:
```csharp
var currentProgress = (int)(stream.Position / (double)length * 100);
```
Das ist eine klassische Falle:
- `stream.Position` ist eine Property auf `FileStream` (oft mit internen Prüfungen/Syscalls).
- Eine Fließkomma-Division (`double`) wird **280 Millionen Mal** berechnet – obwohl die Progress-Bar nur **100 Werte** (0 % bis 100 %) darstellen kann!

**Nachher:** Wir berechnen den Fortschritt nur noch **1× pro Chunk/4-MB-Block** – mehrere tausend Mal seltener, bei identischer Anzeige.

---

### 2.4 Fast-Skip-Loop & `Unsafe.ReadUnaligned` (4,1 GB/s im `CallTree`)

Im `CallTree` suchen wir alle Aufrufe einer bestimmten Startfunktion. In einer 5-GB-Aufnahme liegen oft **99 % der Events außerhalb** dieser Startfunktion.

Hier greifen vier Optimierungen ineinander:

1. **Thread-Lookup nur 1× pro Chunk (statt 8.192×):**  
   Da ein Chunk nur Events eines einzigen Threads enthält, schlagen wir `_tidToStack.TryGetValue(threadId, out var stack)` **einmal am Anfang des Chunks** nach.
2. **Startfunktions-IDs vorab auflösen:**  
   Statt bei jedem Event Strings zu vergleichen (`enterFunc.FullName == entryFunction.FullName`), sammeln wir **vorab** alle `ulong`-IDs mit diesem Namen. Meist ist es genau eine einzige `singleEntryId`.
3. **Der Fast-Skip-Loop mit `byte*` und `Unsafe.ReadUnaligned<ulong>`:**  
   Wenn `stack == null` (Thread ist gerade nicht in der Startfunktion), schaut der Code weder im `Dictionary<ulong, FunctionInfo>` nach noch erzeugt er ein `TreeCall`-Objekt. Er rast direkt über die Roh-Bytes:
   ```csharp
   while (p < end)
   {
       byte tok = *p;
       if ((tok == (byte)Tokens.TokenEnter || tok == (byte)Tokens.TokenTailCall) &&
           Unsafe.ReadUnaligned<ulong>(p + 1) == singleEntryId)
       {
           break;
       }
       p += 9;
   }
   ```
   - `Unsafe.ReadUnaligned<ulong>(p + 1)` übersetzt der .NET-10-JIT in **einen einzigen CPU-Befehl** (`mov rax, [p+1]`) – kein `BitConverter`, keine Bounds-Checks!
   - Ergebnis: **~4,1 GB/s** (~485 Millionen Events pro Sekunde auf einem Kern!).
4. **`TokenLeave` ohne `FunctionInfo`-Lookup:**  
   Beim Verlassen einer Methode vergleichen wir direkt `stack.Peek().Id != fid` (zwei `ulong`-Zahlen). Für 50 % aller Events innerhalb eines Traces entfällt der `Dictionary`-Lookup komplett!

---

### 2.5 Direct-Mapped L1-Caches & Single-Pass-BFS (`CallGraph`)

Im `CallGraph` können wir Events nicht einfach überspringen – wir müssen **alle 40,9 Millionen Events** auswerten, um jede Aufrufkante `Caller → Callee` zu finden.

Anfangs schaffte unser neuer `CallGraph` bereits ~600 MB/s. Mit zwei Ideen haben wir das noch einmal **verdreifacht (1,8 GB/s)**:

1. **Das Problem:** In echten Programmen laufen Schleifen (`A → B → C → B → C ...`). Ohne Cache schlägt jeder `TokenEnter` zweimal in großen Hash-Tabellen nach:
   - `_functions.TryGetValue(fid, ...)`
   - `activeFunc.Children.Add(enterFunc)` (obwohl diese Kante schon 1 Million Mal hinzugefügt wurde!)
2. **Die Lösung – ein winziger Direct-Mapped Cache (256 Slots):**  
   Statt eines großen `Dictionary` legen wir zwei winzige Arrays mit je 256 Einträgen an (~4 KB total – **passt komplett in den CPU-L1-Cache!**):
   ```csharp
   // Aus der 64-Bit-ID direkt einen Array-Index 0..255 berechnen (Bit-Shift + Bit-AND = ~1 ns!)
   int fSlot = (int)((fid >> 4) ^ (fid >> 12)) & 255;
   GraphCall enterFunc = funcCacheNodes[fSlot];
   if (enterFunc == null || funcCacheIds[fSlot] != fid)
   {
       // Cache-Miss (sehr selten!) -> erst jetzt das echte Dictionary fragen
       ...
   }
   ```
   Dasselbe für die Kante `(activeFunc, enterFunc)`! Wenn der Cache trifft (>99 % in Schleifen), sparen wir uns **sowohl den `Dictionary`-Lookup als auch `HashSet.Add()`**!

3. **Einmaliges Bereinigen am Ende (Single-Pass BFS):**  
   Vorher löschte `CallGraph` gebannte Funktionen bei jedem `Leave` aus dem Graphen – nur um sie in der nächsten Schleifeniteration wieder mit `new GraphCall()` + 2× `new HashSet()` neu anzulegen, und rief bei jedem sichtbaren `Enter` `GetAllAncestors()` (mit neuem `HashSet` + `Queue` + `List`) auf.  
   **Nachher:** Während des 40-Mio.-Event-Streams sammeln wir nur die eindeutigen Kanten (bei ~2.000 Methoden sind das < 1 MB RAM). Erst **einmalig ganz am Ende** markiert eine einzige Breitensuche (BFS) rückwärts von allen sichtbaren Funktionen alle Vorfahren (`HasVisibleChildren = true`) und entfernt tote gebannte Äste in `< 1 ms`.

---

### 2.6 Lazy Allocation (Blattknoten sparen 80 % Listen)

In einem Aufrufbaum sind typischerweise **70–80 % aller Knoten Blätter** (Methoden, die nichts weiter aufrufen).

- **Vorher:** `public List<TreeCall> Children { get; } = new List<TreeCall>();`  
  Jeder der 5 Millionen Blattknoten legte sofort eine leere `List<TreeCall>` auf dem Heap an (+32 Bytes Objekt-Overhead pro Knoten = **160 MB verschwendeter RAM**).
- **Nachher:** `private List<TreeCall> _children;` bleibt `null`, bis wirklich zum ersten Mal `AddChild(...)` aufgerufen wird. Über `HasChildren` prüfen UI und Export ohne eine Liste zu erzeugen.

---

## 4. Teil 3 – Schnelle WPF-UI (`CallTreeExplorerView`)

Selbst wenn das Einlesen 0,1 Sekunden dauert, fühlt sich die App kaputt an, wenn das Öffnen oder Durchsuchen des Baums 20 Sekunden einfriert.

---

### 3.1 UI-Virtualisierung & Container-Recycling (`ListView` statt `TreeView`)

**Warum war das WPF `<TreeView>` unerträglich langsam?**  
Jede Zeile in WPF besteht nicht aus "einem String", sondern aus einem ganzen Baum aus UI-Objekten (`TreeViewItem` → `Border` → `Grid` → `ToggleButton` → `StackPanel` → `CheckBox` → `TextBlock` → `ContextMenu`).  
Bei 20.000 aufgeklappten Knoten erzeugt ein unvirtualisiertes `TreeView` **200.000 WPF-Steuerelemente**, obwohl dein Bildschirm nur **30 Zeilen** gleichzeitig anzeigen kann!

**Die Lösung: Eine `ListView` mit UI-Virtualisierung und Recycling:**
```xml
<ListView ItemsSource="{Binding VisibleItems}"
          SelectionMode="Extended"
          VirtualizingPanel.IsVirtualizing="True"
          VirtualizingPanel.VirtualizationMode="Recycling"
          ScrollViewer.CanContentScroll="True" />
```
- **`IsVirtualizing="True"`:** WPF erzeugt immer nur für die ~30 gerade sichtbaren Zeilen echte UI-Objekte. Ob `VisibleItems` 50 oder 500.000 Einträge hat, macht für das Rendern keinen Unterschied!
- **`VirtualizationMode="Recycling"`:** Beim Scrollen zerstört WPF die oben herausscrollenden Zeilen nicht, sondern **verwendet dieselben 30 `ListViewItem`-Objekte unten einfach mit neuen Daten wieder**.
- **Tree-Look in der `ListView`:** Einrückung über `Margin="{Binding Indent}"` (`Depth * 16` Pixel) + ein kleiner `▸`/`▾`-Chevron-Button + `Left`/`Right`-Tastatursteuerung.
- **Gratis-Bonus:** `SelectionMode="Extended"` liefert sofort echtes **Multi-Select** (`Ctrl+Click`, `Shift+Click`, `Ctrl+A`)!

---

### 3.2 Der Flat-DFS-Trick mit `SubtreeEnd` (O(1) Auf-/Zuklappen)

Wie macht man aus einem Baum eine flache Liste, ohne dass Aufklappen, Zuklappen und Filtern langsam werden?

Wir durchlaufen den Baum beim Laden einmalig **iterativ in Tiefensuche (DFS Pre-Order)** und speichern alle Knoten in einer flachen Liste `_allNodes`. Jeder Knoten merkt sich drei Zahlen:
- `Index`: seine eigene Position im Array
- `ParentIndex`: Position seines Vaters (`-1` bei Root)
- `SubtreeEnd`: die erste Position **hinter** seinem gesamten Teilbaum!

Beispiel:
```text
Index | Depth | Name       | ParentIndex | SubtreeEnd
------+-------+------------+-------------+-----------
  0   |   0   | Main       |     -1      |     6      (gesamter Baum: 0..5)
  1   |   1   |   Order    |      0      |     4      (Teilbaum: 1..3)
  2   |   2   |     Save   |      1      |     3
  3   |   2   |     Log    |      1      |     4
  4   |   1   |   Cleanup  |      0      |     6      (Teilbaum: 4..5)
  5   |   2   |     Close  |      4      |     6
```

**Schau, was `SubtreeEnd` ermöglicht:**

1. **Zugeklappte Äste in O(1) überspringen:**  
   Ist `Order` (Index `1`) zugeklappt, springt die Schleife einfach mit `i = node.SubtreeEnd` direkt auf Index `4` (`Cleanup`)! Selbst wenn unter `Order` **300.000 Knoten** hängen, kostet das Überspringen **einen einzigen CPU-Befehl**!
2. **Ganzen Ast an-/abwählen (ohne Rekursion!):**  
   *"Deselect branch"* ist eine simple `for`-Schleife:
   ```csharp
   for (int i = root.Index; i < root.SubtreeEnd; i++)
       _allNodes[i].IsIncluded = false;
   ```
   Kein Stack-Overflow bei tiefer Rekursion, lineare Speicherzugriffe (perfekt für die CPU-Cache-Prefetcher)!

---

### 3.3 Suche in 8 ms: Deduplizierung & `BulkObservableCollection`

Vorher dauerte die Suche bei großen Bäumen viele Sekunden, weil:
1. für jeden Knoten `.Name.ToUpperInvariant()` einen neuen String allokierte,
2. pro Knoten `PropertyChanged` auf `IsVisible` gefeuert wurde,
3. ein `TreeView` selbst für `Visibility="Collapsed"`-Knoten Layout-Arbeit leisten musste.

**Nachher (gemessen: `8 ms` für 200.001 Knoten!):**

1. **Deduplizierung pro `FunctionID`:**  
   In einem Baum mit 200.000 Knoten tauchen meist nur ~500–2.000 *verschiedene* Methoden immer wieder auf. Wir prüfen `IndexOf(query, StringComparison.OrdinalIgnoreCase)` nur **1× pro eindeutiger `FunctionID`** und cachen das Ergebnis (`bool`). Danach ist jeder weitere der 200.000 Knoten nur noch ein schneller Lookup!
2. **O(N)-Ahnen-Markierung:**  
   Treffer setzen `mask[i] = true` und laufen über `ParentIndex` nach oben, um die Vorfahren einzublenden und aufzuklappen – brechen aber ab, sobald ein Vorfahre bereits `mask[p] == true` hat. Dadurch wird kein Vorfahre doppelt abgelaufen.
3. **`BulkObservableCollection.ReplaceAll`:**  
   Eine normale `ObservableCollection` feuert bei jedem `.Add()` ein UI-Event. Bei 10.000 Treffern würde WPF 10.000× das Layout neu berechnen!  
   `BulkObservableCollection.ReplaceAll` tauscht die interne Liste still aus und feuert **am Ende genau EIN `NotifyCollectionChangedAction.Reset`-Event**. WPF aktualisiert daraufhin genau die 30 sichtbaren Zeilen – fertig.

---

## 5. Die 7 goldenen Daumenregeln für Performance

Wenn dir in Zukunft ein Programm langsam vorkommt, prüfe diese Punkte **in genau dieser Reihenfolge** (von größtem Hebel zum feinsten Tuning):

1. **Weniger Arbeit machen:** Kann ich Daten schon an der Quelle filtern oder gar nicht erst erzeugen? *(Beispiel: `*pbHookFunction = FALSE` → Faktor 10x–100x)*
2. **Datenformat & I/O-Größe verkleinern:** Weniger Bytes über Bus/SSD = automatisch schneller. Große sequentielle Blöcke (64 KB – 4 MB) statt vieler kleiner Einzelzugriffe. *(Beispiel: 9-Byte-Chunk-Format + 4-MB-ReadBuffer)*
3. **Locks aus dem Hotpath entfernen:** Jeder Thread arbeitet erst in seinem eigenen lokalen Puffer; Synchronisation passiert nur alle paar tausend Operationen. *(Beispiel: TLS-Chunks + Async Writer)*
4. **Allokationen im Hotpath auf 0 drücken:** Kein `new`, kein `string.Split`, kein `ToUpper()`, kein LINQ (`.Any()`, `.ToList()`) in Schleifen mit Millionen Durchläufen. Stattdessen `Span<T>`, `ArrayPool<T>`, `struct` oder Puffer wiederverwenden.
5. **Datenstrukturen passend zum Zugriffsmuster wählen:** Lineare Arrays (cache-freundlich!) schlagen Pointer-Bäume; kleine Direct-Mapped-Caches schlagen große `Dictionary`-Lookups; `SubtreeEnd` ersetzt Rekursion.
6. **UI-Elemente virtualisieren & Updates bündeln:** Niemals zehntausende UI-Elemente erzeugen oder tausende `CollectionChanged`-Events einzeln feuern.
7. **Immer messen, nie raten:** Ein einfacher `Stopwatch` mit echten Datenmengen (Millionen Events / 200k Knoten) deckt sofort auf, wo die Zeit wirklich bleibt – z.B. hätten wir ohne Messung im `CallGraph` den Faktor 3x durch den L1-Cache leicht übersehen.

---

## 6. Übersicht: Wo steckt welche Technik im Code?

| Bereich | Technik | Datei im Projekt |
| :--- | :--- | :--- |
| **C++ Profiler** | JIT-Vorfilterung (`*pbHookFunction = FALSE`) & `Hooks3` | `MiniProfiler/Profiler.cpp` |
| **C++ Profiler** | Hybrid-Filter (Literal vs. Regex) | `MiniProfiler/FunctionFilter.cpp` |
| **C++ Profiler** | Modul-Cache mit `SRWLOCK` & Modul-Fast-Reject | `MiniProfiler/ProfilerApi.cpp` |
| **C++ Profiler** | Lock-free TLS-Chunks, Async Writer, Pooling & Backpressure | `MiniProfiler/ProfileWriter.cpp` |
| **C++ Profiler** | Kompaktes 9-Byte-v2-Binärformat (`#pragma pack(1)`) | `MiniProfiler/ProfileFormat.h` |
| **C++ Profiler** | Fast-Path-Toggle, `XMM0–XMM5`-Sicherung & `AND RSP, -16` | `MiniProfiler/Hooks_x64.asm` |
| **C# Parser** | Zero-Alloc 4-MB-Streaming (`RandomAccess`, `ArrayPool`, `Span`) | `Launcher/Profiler/ProfileParser.cs` |
| **C# CallTree** | Fast-Skip-Loop (`Unsafe.ReadUnaligned`), ID-Vorauflösung | `Launcher/Models/CallTree.cs` |
| **C# CallTree** | Lazy `Children`-Liste & iteratives `Clone` / Pruning | `Launcher/Models/TreeCall.cs` |
| **C# CallGraph** | 256-Slot L1-Direct-Mapped-Caches & Single-Pass-BFS | `Launcher/Models/CallGraph.cs` |
| **WPF UI** | Flat-DFS-Array (`SubtreeEnd`), deduplizierte Suche | `Launcher/CallTreeExplorerViewModel.cs` |
| **WPF UI** | Single-Event `ReplaceAll` | `Launcher/Common/BulkObservableCollection.cs` |
| **WPF UI** | Virtualisierte Multi-Select `ListView` im Tree-Look | `Launcher/CallTreeExplorerView.xaml` |
