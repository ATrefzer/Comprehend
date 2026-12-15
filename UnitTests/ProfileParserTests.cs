using System.Buffers.Binary;
using System.Text;
using Launcher.Models;
using Launcher.Profiler;

namespace UnitTests
{
    [TestClass]
    public class ProfileParserTests
    {
        private string _tempDir = null!;

        [TestInitialize]
        public void Setup()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "ComprehendTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        private string WriteV2Profile(string name, params (ulong threadId, (Tokens tok, ulong fid)[] events)[] chunks)
        {
            var path = Path.Combine(_tempDir, name);
            using var fs = File.Create(path);
            using var bw = new BinaryWriter(fs);

            // 16-byte file header: "MPRF", version=2, eventSize=9, flags=0
            bw.Write(Encoding.ASCII.GetBytes("MPRF"));
            bw.Write((uint)2);
            bw.Write((uint)9);
            bw.Write((uint)0);

            foreach (var (tid, events) in chunks)
            {
                bw.Write(tid);
                bw.Write((uint)events.Length);
                bw.Write((uint)0);

                foreach (var (tok, fid) in events)
                {
                    bw.Write((byte)tok);
                    bw.Write(fid);
                }
            }

            return path;
        }

        private string WriteLegacyV1Profile(string name, params (Tokens tok, ulong tid, ulong fid)[] events)
        {
            var path = Path.Combine(_tempDir, name);
            using var fs = File.Create(path);
            using var bw = new BinaryWriter(fs);

            foreach (var (tok, tid, fid) in events)
            {
                bw.Write((ushort)tok);
                bw.Write(tid);
                if (tok == Tokens.TokenEnter || tok == Tokens.TokenLeave || tok == Tokens.TokenTailCall)
                {
                    bw.Write(fid);
                }
            }

            return path;
        }

        [TestMethod]
        public void ParseIndex_ReadsUtf16LeIndexFile()
        {
            var indexPath = Path.Combine(_tempDir, "app.index");
            File.WriteAllText(
                indexPath,
                "100\tApp.dll!Ns.TypeA.Entry\t+\r\n200\tApp.dll!Ns.TypeB.Helper\t-",
                Encoding.Unicode);

            var parser = new ProfileParser();
            var map = parser.ParseIndex(indexPath, Filter.Default());

            Assert.AreEqual(2, map.Count);
            Assert.AreEqual("Entry", map[100].Function);
            Assert.IsTrue(map[100].IsPublic);
            Assert.AreEqual("Helper", map[200].Function);
            Assert.IsFalse(map[200].IsPublic);
        }

        [TestMethod]
        public void CallTree_V2MultiThread_WithExceptionUnwindAndTailCall()
        {
            var fNoise = new FunctionInfo(1, "App.dll!Ns.Noise.Run", true, false);
            var fEntry = new FunctionInfo(10, "App.dll!Ns.Service.Execute", true, false);
            var fChild = new FunctionInfo(20, "App.dll!Ns.Service.Step", true, false);
            var fThrow = new FunctionInfo(30, "App.dll!Ns.Service.Thrower", false, false);
            var fTail = new FunctionInfo(40, "App.dll!Ns.Service.TailTarget", true, false);

            var funcs = new Dictionary<ulong, FunctionInfo>
            {
                [1] = fNoise,
                [10] = fEntry,
                [20] = fChild,
                [30] = fThrow,
                [40] = fTail,
            };

            // Thread 1: noise -> Entry -> Child -> Thrower -> (exception skips Leave for Thrower & Child) -> Leave Entry
            // Thread 2: Entry -> TailCall(TailTarget) -> Leave Entry
            var profilePath = WriteV2Profile(
                "tree_v2.profile",
                (1UL, new[]
                {
                    (Tokens.TokenEnter, 1UL),
                    (Tokens.TokenLeave, 1UL),
                    (Tokens.TokenEnter, 10UL),
                    (Tokens.TokenEnter, 20UL),
                    (Tokens.TokenEnter, 30UL),
                }),
                (2UL, new[]
                {
                    (Tokens.TokenEnter, 10UL),
                    (Tokens.TokenTailCall, 40UL),
                    (Tokens.TokenLeave, 10UL),
                }),
                (1UL, new[]
                {
                    // Continues thread 1 across a second chunk!
                    (Tokens.TokenLeave, 10UL),
                    (Tokens.TokenDestroyThread, 0UL),
                }));

            var tree = CallTree.FromProfile(profilePath, funcs, fEntry);

            Assert.AreEqual(2, tree.SequenceVariations.Count);

            // Thread 2 completed first in chunk order
            var seqThread2 = tree.SequenceVariations[0];
            Assert.AreEqual(10UL, seqThread2.Id);
            Assert.AreEqual(1, seqThread2.Children.Count);
            Assert.AreEqual(40UL, seqThread2.Children[0].Id);
            Assert.IsFalse(seqThread2.Children[0].HasChildren);

            // Thread 1 completed in chunk 3 after exception unwind
            var seqThread1 = tree.SequenceVariations[1];
            Assert.AreEqual(10UL, seqThread1.Id);
            Assert.AreEqual(1, seqThread1.Children.Count);
            Assert.AreEqual(20UL, seqThread1.Children[0].Id);
            Assert.AreEqual(1, seqThread1.Children[0].Children.Count);
            Assert.AreEqual(30UL, seqThread1.Children[0].Children[0].Id);
        }

        [TestMethod]
        public void CallTree_LegacyV1_BackwardsCompatible()
        {
            var fEntry = new FunctionInfo(10, "App.dll!Ns.Service.Execute", true, false);
            var fChild = new FunctionInfo(20, "App.dll!Ns.Service.Step", true, false);
            var funcs = new Dictionary<ulong, FunctionInfo> { [10] = fEntry, [20] = fChild };

            var profilePath = WriteLegacyV1Profile(
                "tree_v1.profile",
                (Tokens.TokenEnter, 1UL, 10UL),
                (Tokens.TokenEnter, 1UL, 20UL),
                (Tokens.TokenLeave, 1UL, 20UL),
                (Tokens.TokenLeave, 1UL, 10UL));

            var tree = CallTree.FromProfile(profilePath, funcs, fEntry);

            Assert.AreEqual(1, tree.SequenceVariations.Count);
            Assert.AreEqual(10UL, tree.SequenceVariations[0].Id);
            Assert.AreEqual(1, tree.SequenceVariations[0].Children.Count);
            Assert.AreEqual(20UL, tree.SequenceVariations[0].Children[0].Id);
        }

        [TestMethod]
        public void CallGraph_PrunesPureBannedBranches_KeepsBannedBridgeAndRecursion()
        {
            var fMain = new FunctionInfo(1, "App.dll!Ns.App.Main", true, isBanned: false);
            var fBannedBridge = new FunctionInfo(2, "Sys.dll!Sys.Bridge.Run", true, isBanned: true);
            var fVisibleCallback = new FunctionInfo(3, "App.dll!Ns.App.Callback", true, isBanned: false);
            var fBannedDeadEnd = new FunctionInfo(4, "Sys.dll!Sys.DeadEnd.Work", true, isBanned: true);

            var funcs = new Dictionary<ulong, FunctionInfo>
            {
                [1] = fMain,
                [2] = fBannedBridge,
                [3] = fVisibleCallback,
                [4] = fBannedDeadEnd,
            };

            // Main -> BannedDeadEnd (should be pruned)
            // Main -> BannedBridge -> VisibleCallback -> VisibleCallback (recursive; bridge kept!)
            var profilePath = WriteV2Profile(
                "graph_v2.profile",
                (1UL, new[]
                {
                    (Tokens.TokenEnter, 1UL),
                    (Tokens.TokenEnter, 4UL),
                    (Tokens.TokenLeave, 4UL),
                    (Tokens.TokenEnter, 2UL),
                    (Tokens.TokenEnter, 3UL),
                    (Tokens.TokenEnter, 3UL),
                    (Tokens.TokenLeave, 3UL),
                    (Tokens.TokenLeave, 3UL),
                    (Tokens.TokenLeave, 2UL),
                    (Tokens.TokenLeave, 1UL),
                }));

            var graph = CallGraph.FromProfile(profilePath, funcs);

            var byId = graph.AllFunctions.ToDictionary(f => f.Id);
            Assert.AreEqual(3, byId.Count);
            Assert.IsTrue(byId.ContainsKey(1UL));
            Assert.IsTrue(byId.ContainsKey(2UL));
            Assert.IsTrue(byId.ContainsKey(3UL));
            Assert.IsFalse(byId.ContainsKey(4UL), "Pure banned dead-end should be pruned.");
            Assert.IsTrue(byId[2UL].HasVisibleChildren);
            Assert.IsTrue(byId[3UL].IsRecursive);
        }

        [TestMethod]
        public async Task SequenceTraceExplorerViewModel_ScansSummaryAndLoadsVariations()
        {
            var indexPath = Path.Combine(_tempDir, "app.index");
            File.WriteAllText(
                indexPath,
                "1\tApp.dll!Ns.App.Main\t+\r\n2\tApp.dll!Ns.Worker.Process\t+\r\n3\tApp.dll!Ns.Worker.Leaf\t-\r\n4\tApp.dll!Ns.Unused.NeverCalled\t+",
                Encoding.Unicode);

            var profilePath = WriteV2Profile(
                "app.profile",
                (1UL, new[]
                {
                    (Tokens.TokenEnter, 1UL),
                    (Tokens.TokenEnter, 2UL),
                    (Tokens.TokenEnter, 3UL),
                    (Tokens.TokenLeave, 3UL),
                    (Tokens.TokenLeave, 2UL),
                    (Tokens.TokenEnter, 2UL),
                    (Tokens.TokenLeave, 2UL),
                    (Tokens.TokenLeave, 1UL),
                }));

            var vm = new Launcher.SequenceTraceExplorerViewModel();
            await vm.LoadProfileAsync(profilePath, indexPath, Filter.Default());

            // OnlyCalledFunctions=true hides NeverCalled -> 3 functions visible
            Assert.AreEqual(3, vm.FilteredFunctions.Count);
            var mainStats = vm.FilteredFunctions.Single(f => f.FullName.EndsWith(".Main"));
            var processStats = vm.FilteredFunctions.Single(f => f.FullName.EndsWith(".Process"));
            Assert.IsTrue(mainStats.IsThreadRoot);
            Assert.AreEqual(1, mainStats.CallCount);
            Assert.IsFalse(processStats.IsThreadRoot);
            Assert.AreEqual(2, processStats.CallCount);

            // Roots only filter
            vm.OnlyRootFunctions = true;
            Assert.AreEqual(1, vm.FilteredFunctions.Count);
            vm.OnlyRootFunctions = false;

            // Select Process -> should find 2 variations + 1 "All combined" item = 3 dropdown entries
            await vm.SelectEntryFunctionAsync("App.dll!Ns.Worker.Process");
            Assert.AreEqual(3, vm.TraceVariations.Count);
            Assert.AreEqual(2, vm.CallTreeVm.TotalNodeCount); // Trace #1: Process -> Leaf

            // Switch to Trace #2 (Process with no children)
            vm.SelectedTraceVariation = vm.TraceVariations[1];
            Assert.AreEqual(1, vm.CallTreeVm.TotalNodeCount);
        }
    }
}
