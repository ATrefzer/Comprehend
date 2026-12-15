using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Launcher.Common;
using Launcher.Models;
using Prism.Commands;

namespace Launcher
{
    public sealed class CallTreeExplorerViewModel : INotifyPropertyChanged
    {
        private TreeCall _root;
        private readonly Stack<TreeCall> _rootHistory = new Stack<TreeCall>();
        private List<FlatTreeNode> _allNodes = new List<FlatTreeNode>();
        private bool[] _filterMask;
        private bool _suppressStatsRefresh;
        private int _lastMatchCount;
        private long _lastSearchMs;
        private int _includedCallCount;
        private int _includedTypeCount;
        private string _statusText = string.Empty;
        private string _selectionSummaryText = string.Empty;

        public CallTreeExplorerViewModel()
        {
            SearchCommand = new DelegateCommand<string>(DoSearch);
        }

        public BulkObservableCollection<FlatTreeNode> VisibleItems { get; } = new BulkObservableCollection<FlatTreeNode>();

        public ICommand SearchCommand { get; }

        public TreeCall CurrentRoot => _root;

        public string CurrentRootName => _root?.FullName ?? string.Empty;

        public bool CanNavigateBack => _rootHistory.Count > 0;

        public int TotalNodeCount => _allNodes.Count;

        public int IncludedCallCount => _includedCallCount;

        public int IncludedTypeCount => _includedTypeCount;

        public string StatusText
        {
            get => _statusText;
            private set
            {
                if (_statusText != value)
                {
                    _statusText = value;
                    OnPropertyChanged();
                }
            }
        }

        public string SelectionSummaryText
        {
            get => _selectionSummaryText;
            private set
            {
                if (_selectionSummaryText != value)
                {
                    _selectionSummaryText = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public void LoadRoot(TreeCall root, bool clearHistory = true)
        {
            if (clearHistory)
            {
                _rootHistory.Clear();
            }

            _root = root;
            _filterMask = null;
            _lastMatchCount = 0;
            _lastSearchMs = 0;

            BuildFlatIndex(root);

            if (_allNodes.Count > 0 && _allNodes[0].HasChildren)
            {
                _allNodes[0].IsExpanded = true;
            }

            RebuildVisible();
            RefreshSelectionStats();
            OnPropertyChanged(nameof(CurrentRoot));
            OnPropertyChanged(nameof(CurrentRootName));
            OnPropertyChanged(nameof(CanNavigateBack));
            OnPropertyChanged(nameof(TotalNodeCount));
        }

        public void ZoomInto(FlatTreeNode node)
        {
            if (node == null || ReferenceEquals(node.Call, _root))
            {
                return;
            }

            if (_root != null)
            {
                _rootHistory.Push(_root);
            }

            LoadRoot(node.Call, clearHistory: false);
        }

        public void NavigateBack()
        {
            if (_rootHistory.Count == 0)
            {
                return;
            }

            var previous = _rootHistory.Pop();
            LoadRoot(previous, clearHistory: false);
        }

        private void BuildFlatIndex(TreeCall root)
        {
            _allNodes = new List<FlatTreeNode>();
            if (root == null)
            {
                return;
            }

            // Iterative DFS pre-order traversal -> O(N), zero recursion, computes exact SubtreeEnd per node.
            var stack = new Stack<(TreeCall Call, int Depth, int ParentIndex)>();
            var openAncestors = new Stack<int>();

            stack.Push((root, 0, -1));

            while (stack.Count > 0)
            {
                var (call, depth, parentIndex) = stack.Pop();
                int currentIndex = _allNodes.Count;

                while (openAncestors.Count > 0 && _allNodes[openAncestors.Peek()].Depth >= depth)
                {
                    int closedIdx = openAncestors.Pop();
                    _allNodes[closedIdx].SubtreeEnd = currentIndex;
                }

                var node = new FlatTreeNode(call, currentIndex, parentIndex, depth, OnNodeIncludedChanged);
                _allNodes.Add(node);
                openAncestors.Push(currentIndex);

                if (call.HasChildren)
                {
                    var children = call.Children;
                    for (int i = children.Count - 1; i >= 0; i--)
                    {
                        stack.Push((children[i], depth + 1, currentIndex));
                    }
                }
            }

            int totalCount = _allNodes.Count;
            while (openAncestors.Count > 0)
            {
                _allNodes[openAncestors.Pop()].SubtreeEnd = totalCount;
            }
        }

        public void ToggleExpand(FlatTreeNode node)
        {
            if (node == null || !node.HasChildren)
            {
                return;
            }

            node.IsExpanded = !node.IsExpanded;
            RebuildVisible();
        }

        public void SetExpanded(FlatTreeNode node, bool expanded)
        {
            if (node == null || !node.HasChildren || node.IsExpanded == expanded)
            {
                return;
            }

            node.IsExpanded = expanded;
            RebuildVisible();
        }

        public FlatTreeNode GetParentNode(FlatTreeNode node)
        {
            if (node == null || node.ParentIndex < 0 || node.ParentIndex >= _allNodes.Count)
            {
                return null;
            }

            return _allNodes[node.ParentIndex];
        }

        public void SetIncludedForNodes(IEnumerable<FlatTreeNode> nodes, bool included)
        {
            _suppressStatsRefresh = true;
            try
            {
                foreach (var node in nodes)
                {
                    if (node != null)
                    {
                        node.IsIncluded = included;
                    }
                }
            }
            finally
            {
                _suppressStatsRefresh = false;
                RefreshSelectionStats();
            }
        }

        public void ToggleIncludedForNodes(IReadOnlyList<FlatTreeNode> nodes)
        {
            if (nodes == null || nodes.Count == 0)
            {
                return;
            }

            // If any selected item is not included, include all; otherwise exclude all
            bool targetState = false;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (!nodes[i].IsIncluded)
                {
                    targetState = true;
                    break;
                }
            }

            SetIncludedForNodes(nodes, targetState);
        }

        public void SetIncludedForBranches(IEnumerable<FlatTreeNode> roots, bool included)
        {
            _suppressStatsRefresh = true;
            try
            {
                foreach (var root in roots)
                {
                    if (root == null)
                    {
                        continue;
                    }

                    int end = root.SubtreeEnd;
                    for (int i = root.Index; i < end; i++)
                    {
                        _allNodes[i].IsIncluded = included;
                    }
                }
            }
            finally
            {
                _suppressStatsRefresh = false;
                RefreshSelectionStats();
            }
        }

        public void SetIncludedByMaxDepth(int maxDepth, bool adjustExpansion = true)
        {
            if (_allNodes.Count == 0)
            {
                return;
            }

            _suppressStatsRefresh = true;
            try
            {
                for (int i = 0; i < _allNodes.Count; i++)
                {
                    var node = _allNodes[i];
                    node.IsIncluded = !node.IsBanned && node.Depth <= maxDepth;
                    if (adjustExpansion && node.HasChildren)
                    {
                        node.IsExpanded = node.Depth < maxDepth;
                    }
                }
            }
            finally
            {
                _suppressStatsRefresh = false;
                RefreshSelectionStats();
            }

            if (adjustExpansion)
            {
                RebuildVisible();
            }
        }

        private void OnNodeIncludedChanged()
        {
            if (!_suppressStatsRefresh)
            {
                RefreshSelectionStats();
            }
        }

        public void RefreshSelectionStats()
        {
            if (_allNodes.Count == 0)
            {
                _includedCallCount = 0;
                _includedTypeCount = 0;
                SelectionSummaryText = string.Empty;
                OnPropertyChanged(nameof(IncludedCallCount));
                OnPropertyChanged(nameof(IncludedTypeCount));
                return;
            }

            int includedCalls = 0;
            var distinctTypes = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _allNodes.Count; i++)
            {
                var call = _allNodes[i].Call;
                if (call.IsIncluded)
                {
                    includedCalls++;
                    if (!string.IsNullOrEmpty(call.TypeName))
                    {
                        distinctTypes.Add(call.TypeName);
                    }
                }
            }

            _includedCallCount = includedCalls;
            _includedTypeCount = distinctTypes.Count;
            SelectionSummaryText = $"Diagram: {includedCalls:N0} calls, {distinctTypes.Count:N0} classes";
            OnPropertyChanged(nameof(IncludedCallCount));
            OnPropertyChanged(nameof(IncludedTypeCount));
        }

        public void SetExpandedForBranches(IEnumerable<FlatTreeNode> roots, bool expanded)
        {
            bool changed = false;
            foreach (var root in roots)
            {
                if (root == null)
                {
                    continue;
                }

                int end = root.SubtreeEnd;
                for (int i = root.Index; i < end; i++)
                {
                    var node = _allNodes[i];
                    if (node.HasChildren && node.IsExpanded != expanded)
                    {
                        node.IsExpanded = expanded;
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                RebuildVisible();
            }
        }

        public void RemoveBannedBranches()
        {
            if (_root == null)
            {
                return;
            }

            var simplified = _root.Clone(removeBannedBranches: true);
            LoadRoot(simplified);
        }

        public void DoSearch(string text)
        {
            var sw = Stopwatch.StartNew();
            text ??= string.Empty;
            var trimmed = text.Trim();

            if (string.IsNullOrEmpty(trimmed))
            {
                // Empty search: show all and clear highlighting
                _filterMask = null;
                _lastMatchCount = 0;
                for (int i = 0; i < _allNodes.Count; i++)
                {
                    if (_allNodes[i].IsHighlighted)
                    {
                        _allNodes[i].IsHighlighted = false;
                    }
                }

                sw.Stop();
                _lastSearchMs = sw.ElapsedMilliseconds;
                RebuildVisible();
                return;
            }

            if (trimmed == "!")
            {
                // '!' shortcut: show all nodes but keep existing highlighting
                _filterMask = null;
                sw.Stop();
                _lastSearchMs = sw.ElapsedMilliseconds;
                RebuildVisible();
                return;
            }

            // Evaluate string search ONCE per unique FunctionID (dramatically faster on large trees!)
            var funcMatchCache = new Dictionary<ulong, bool>(256);
            var mask = new bool[_allNodes.Count];
            int matchCount = 0;

            for (int i = 0; i < _allNodes.Count; i++)
            {
                var node = _allNodes[i];
                ulong fid = node.Call.Id;

                if (!funcMatchCache.TryGetValue(fid, out bool isMatch))
                {
                    isMatch = node.Name.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0;
                    funcMatchCache.Add(fid, isMatch);
                }

                if (node.IsHighlighted != isMatch)
                {
                    node.IsHighlighted = isMatch;
                }

                if (isMatch)
                {
                    matchCount++;
                    mask[i] = true;

                    // Mark and expand all ancestors, stopping as soon as an ancestor is already marked (O(N) total)
                    int p = node.ParentIndex;
                    while (p >= 0 && !mask[p])
                    {
                        mask[p] = true;
                        _allNodes[p].IsExpanded = true;
                        p = _allNodes[p].ParentIndex;
                    }

                    // Ensure immediate already-marked parent is also expanded
                    if (p >= 0)
                    {
                        _allNodes[p].IsExpanded = true;
                    }
                }
            }

            _filterMask = mask;
            _lastMatchCount = matchCount;
            sw.Stop();
            _lastSearchMs = sw.ElapsedMilliseconds;

            RebuildVisible();
        }

        private void RebuildVisible()
        {
            var visible = new List<FlatTreeNode>(Math.Min(_allNodes.Count, 4096));
            var mask = _filterMask;
            int count = _allNodes.Count;

            int i = 0;
            while (i < count)
            {
                if (mask != null && !mask[i])
                {
                    // Skip entire non-matching subtree in O(1)
                    i = _allNodes[i].SubtreeEnd;
                    continue;
                }

                var node = _allNodes[i];
                visible.Add(node);

                if (!node.IsExpanded && node.HasChildren)
                {
                    // Skip entire collapsed subtree in O(1)
                    i = node.SubtreeEnd;
                }
                else
                {
                    i++;
                }
            }

            VisibleItems.ReplaceAll(visible);
            UpdateStatusText(visible.Count);
        }

        private void UpdateStatusText(int visibleCount)
        {
            if (_filterMask != null)
            {
                StatusText = $"Showing {visibleCount:N0} of {_allNodes.Count:N0} nodes | {_lastMatchCount:N0} matches ({_lastSearchMs} ms)";
            }
            else if (_lastMatchCount > 0)
            {
                StatusText = $"Showing {visibleCount:N0} of {_allNodes.Count:N0} nodes | {_lastMatchCount:N0} highlighted";
            }
            else
            {
                StatusText = $"Showing {visibleCount:N0} of {_allNodes.Count:N0} nodes";
            }
        }

        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
