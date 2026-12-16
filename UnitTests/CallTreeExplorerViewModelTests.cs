using System.Diagnostics;
using SequenceTraceExplorer.Models;
using SequenceTraceExplorer.Profiler;
using SequenceTraceExplorer.UI;

namespace UnitTests
{
    [TestClass]
    public class CallTreeExplorerViewModelTests
    {
        private static TreeCall BuildSampleTree()
        {
            var fRoot = new FunctionInfo(1, "App.dll!Ns.App.Main", true, false);
            var fA = new FunctionInfo(2, "App.dll!Ns.Service.ProcessOrder", true, false);
            var fA1 = new FunctionInfo(3, "App.dll!Ns.Repo.SaveOrder", true, false);
            var fB = new FunctionInfo(4, "Sys.dll!System.Internal.Helper", false, isBanned: true);
            var fB1 = new FunctionInfo(5, "Sys.dll!System.Internal.Leaf", false, isBanned: true);
            var fC = new FunctionInfo(6, "Sys.dll!System.Bridge.Invoke", false, isBanned: true);
            var fC1 = new FunctionInfo(7, "App.dll!Ns.Callback.OnDone", true, false);

            var root = new TreeCall(fRoot);
            var a = new TreeCall(fA);
            a.AddChild(new TreeCall(fA1));
            var b = new TreeCall(fB);
            b.AddChild(new TreeCall(fB1));
            var c = new TreeCall(fC);
            c.AddChild(new TreeCall(fC1));

            root.AddChild(a);
            root.AddChild(b);
            root.AddChild(c);
            return root;
        }

        [TestMethod]
        public void LoadRoot_ExpandsRootOnly_AndToggleExpandWorks()
        {
            var vm = new CallTreeExplorerViewModel();
            vm.LoadRoot(BuildSampleTree());

            Assert.AreEqual(7, vm.TotalNodeCount);
            // Root (expanded) + 3 direct children (collapsed) = 4 visible rows
            Assert.AreEqual(4, vm.VisibleItems.Count);
            Assert.AreEqual(0, vm.VisibleItems[0].Depth);
            Assert.AreEqual(1, vm.VisibleItems[1].Depth);

            // Expand first child ("ProcessOrder")
            vm.ToggleExpand(vm.VisibleItems[1]);
            Assert.AreEqual(5, vm.VisibleItems.Count);
            Assert.AreEqual("App.dll!Ns.Repo.SaveOrder", vm.VisibleItems[2].Name);
            Assert.AreEqual(2, vm.VisibleItems[2].Depth);

            // Collapse root -> only root visible
            vm.ToggleExpand(vm.VisibleItems[0]);
            Assert.AreEqual(1, vm.VisibleItems.Count);
        }

        [TestMethod]
        public void Search_FiltersToMatchingBranches_BangKeepsHighlights_EmptyResets()
        {
            var vm = new CallTreeExplorerViewModel();
            vm.LoadRoot(BuildSampleTree());

            vm.DoSearch("OnDone");
            // Visible: Main -> Bridge.Invoke -> Callback.OnDone
            Assert.AreEqual(3, vm.VisibleItems.Count);
            Assert.IsFalse(vm.VisibleItems[0].IsHighlighted);
            Assert.IsFalse(vm.VisibleItems[1].IsHighlighted);
            Assert.IsTrue(vm.VisibleItems[2].IsHighlighted);
            Assert.AreEqual("App.dll!Ns.Callback.OnDone", vm.VisibleItems[2].Name);

            // "!" shows all expanded nodes again while preserving highlight
            vm.DoSearch("!");
            Assert.IsTrue(vm.VisibleItems.Count >= 5);
            Assert.IsTrue(vm.VisibleItems.Any(n => n.Name.EndsWith("OnDone") && n.IsHighlighted));

            // Empty clears highlight
            vm.DoSearch("");
            Assert.IsFalse(vm.VisibleItems.Any(n => n.IsHighlighted));
        }

        [TestMethod]
        public void MultiSelect_BranchAndNodeIncludeExclude_Works()
        {
            var vm = new CallTreeExplorerViewModel();
            vm.LoadRoot(BuildSampleTree());
            vm.SetExpandedForBranches(new[] { vm.VisibleItems[0] }, true);
            Assert.AreEqual(7, vm.VisibleItems.Count);

            var branchA = vm.VisibleItems[1]; // ProcessOrder (subtree: ProcessOrder, SaveOrder)
            var branchC = vm.VisibleItems[5]; // Bridge.Invoke (subtree: Bridge.Invoke, OnDone)

            vm.SetIncludedForBranches(new[] { branchA, branchC }, false);
            Assert.IsFalse(branchA.IsIncluded);
            Assert.IsFalse(vm.VisibleItems[2].IsIncluded); // SaveOrder
            Assert.IsFalse(vm.VisibleItems[6].IsIncluded); // OnDone

            // Toggle selected nodes back on (just SaveOrder and OnDone)
            vm.ToggleIncludedForNodes(new[] { vm.VisibleItems[2], vm.VisibleItems[6] });
            Assert.IsTrue(vm.VisibleItems[2].IsIncluded);
            Assert.IsTrue(vm.VisibleItems[6].IsIncluded);
        }

        [TestMethod]
        public void RemoveBannedBranches_PrunesDeadBannedSubtrees_KeepsBridges()
        {
            var vm = new CallTreeExplorerViewModel();
            vm.LoadRoot(BuildSampleTree());

            vm.RemoveBannedBranches();

            // B (Helper -> Leaf) removed; C (Bridge -> OnDone) kept -> 5 nodes remaining
            Assert.AreEqual(5, vm.TotalNodeCount);
            vm.DoSearch("Helper");
            Assert.AreEqual(0, vm.VisibleItems.Count);
            vm.DoSearch("OnDone");
            Assert.AreEqual(3, vm.VisibleItems.Count);
        }

        [TestMethod]
        public void Performance_200kNodes_LoadSearchExpandCollapseIsFast()
        {
            // Build a 200,000-node call tree with 50 unique FunctionInfo instances
            var infos = new FunctionInfo[50];
            for (int i = 0; i < infos.Length; i++)
            {
                infos[i] = new FunctionInfo((ulong)(i + 1), $"App.dll!Ns.Service{i}.Method{i}", true, false);
            }
            var rareTarget = new FunctionInfo(9999, "App.dll!Ns.Special.NeedleMethod", true, false);

            var root = new TreeCall(infos[0]);
            for (int b = 0; b < 200; b++)
            {
                var branch = new TreeCall(infos[1 + (b % 10)]);
                root.AddChild(branch);
                for (int c = 0; c < 999; c++)
                {
                    var leafInfo = (b == 123 && c == 456) ? rareTarget : infos[11 + (c % 39)];
                    branch.AddChild(new TreeCall(leafInfo));
                }
            }

            var vm = new CallTreeExplorerViewModel();

            var swLoad = Stopwatch.StartNew();
            vm.LoadRoot(root);
            swLoad.Stop();

            var swSearch = Stopwatch.StartNew();
            vm.DoSearch("NeedleMethod");
            swSearch.Stop();

            Assert.AreEqual(200_001, vm.TotalNodeCount);
            Assert.AreEqual(3, vm.VisibleItems.Count);
            Assert.IsTrue(vm.VisibleItems[2].IsHighlighted);

            var swReset = Stopwatch.StartNew();
            vm.DoSearch("");
            swReset.Stop();

            Console.WriteLine($"200k nodes: Load={swLoad.ElapsedMilliseconds}ms, Search={swSearch.ElapsedMilliseconds}ms, Reset={swReset.ElapsedMilliseconds}ms");
            Assert.IsTrue(swSearch.ElapsedMilliseconds < 250, $"Search took too long: {swSearch.ElapsedMilliseconds}ms");
        }

        [TestMethod]
        public void ZoomIn_NavigateBack_DepthSelect_AndLiveStats_Work()
        {
            var vm = new CallTreeExplorerViewModel();
            vm.LoadRoot(BuildSampleTree());

            // Initially 4 non-banned nodes: Main, ProcessOrder, SaveOrder, OnDone
            Assert.AreEqual(4, vm.IncludedCallCount);
            Assert.AreEqual(4, vm.IncludedTypeCount);
            Assert.IsFalse(vm.CanNavigateBack);

            // Depth <= 1 includes only Main + ProcessOrder (B and C are banned!)
            vm.SetIncludedByMaxDepth(1);
            Assert.AreEqual(2, vm.IncludedCallCount);

            // Zoom into ProcessOrder (index 1)
            vm.ZoomInto(vm.VisibleItems[1]);
            Assert.IsTrue(vm.CanNavigateBack);
            Assert.AreEqual("App.dll!Ns.Service.ProcessOrder", vm.CurrentRootName);
            Assert.AreEqual(2, vm.TotalNodeCount); // ProcessOrder + SaveOrder

            // Navigate back to Main
            vm.NavigateBack();
            Assert.IsFalse(vm.CanNavigateBack);
            Assert.AreEqual("App.dll!Ns.App.Main", vm.CurrentRootName);
            Assert.AreEqual(7, vm.TotalNodeCount);
        }
    }
}
