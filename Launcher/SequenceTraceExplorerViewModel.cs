using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Launcher.Common;
using Launcher.Models;
using Launcher.Profiler;

namespace Launcher
{
    public sealed class TraceVariationItem
    {
        public TraceVariationItem(string displayName, TreeCall root, int nodeCount)
        {
            DisplayName = displayName;
            Root = root;
            NodeCount = nodeCount;
        }

        public string DisplayName { get; }
        public TreeCall Root { get; }
        public int NodeCount { get; }

        public override string ToString() => DisplayName;
    }

    /// <summary>
    ///     Master-detail ViewModel for the reusable SequenceTraceExplorerControl.
    ///     Left pane: fast-indexed function list with call counts and thread-root markers.
    ///     Right pane: virtualized CallTreeExplorerViewModel with trace variation picker, zoom-in, and live diagram stats.
    /// </summary>
    public sealed class SequenceTraceExplorerViewModel : INotifyPropertyChanged
    {
        private string _profilePath;
        private Dictionary<ulong, FunctionInfo> _idToFuncInfo;
        private IReadOnlyList<FunctionStats> _allFunctions = Array.Empty<FunctionStats>();
        private CancellationTokenSource _traceLoadCts;

        private string _functionSearchText = string.Empty;
        private bool _onlyRootFunctions;
        private bool _showBannedFunctions;
        private bool _isFunctionListVisible = true;
        private bool _isLoadingProfile;
        private bool _isLoadingTrace;
        private string _profileStatusText = string.Empty;
        private string _errorText = string.Empty;

        private FunctionStats _selectedFunction;
        private TraceVariationItem _selectedTraceVariation;

        public CallTreeExplorerViewModel CallTreeVm { get; } = new CallTreeExplorerViewModel();

        public BulkObservableCollection<FunctionStats> FilteredFunctions { get; } = new BulkObservableCollection<FunctionStats>();

        public BulkObservableCollection<TraceVariationItem> TraceVariations { get; } = new BulkObservableCollection<TraceVariationItem>();

        public string FunctionSearchText
        {
            get => _functionSearchText;
            set
            {
                if (_functionSearchText != value)
                {
                    _functionSearchText = value ?? string.Empty;
                    OnPropertyChanged();
                    ApplyFunctionFilter();
                }
            }
        }

        public bool OnlyRootFunctions
        {
            get => _onlyRootFunctions;
            set
            {
                if (_onlyRootFunctions != value)
                {
                    _onlyRootFunctions = value;
                    OnPropertyChanged();
                    ApplyFunctionFilter();
                }
            }
        }

        public bool ShowBannedFunctions
        {
            get => _showBannedFunctions;
            set
            {
                if (_showBannedFunctions != value)
                {
                    _showBannedFunctions = value;
                    OnPropertyChanged();
                    ApplyFunctionFilter();
                }
            }
        }

        public bool IsFunctionListVisible
        {
            get => _isFunctionListVisible;
            set
            {
                if (_isFunctionListVisible != value)
                {
                    _isFunctionListVisible = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsLoadingProfile
        {
            get => _isLoadingProfile;
            private set
            {
                if (_isLoadingProfile != value)
                {
                    _isLoadingProfile = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsLoadingTrace
        {
            get => _isLoadingTrace;
            private set
            {
                if (_isLoadingTrace != value)
                {
                    _isLoadingTrace = value;
                    OnPropertyChanged();
                }
            }
        }

        public string ProfileStatusText
        {
            get => _profileStatusText;
            private set
            {
                if (_profileStatusText != value)
                {
                    _profileStatusText = value;
                    OnPropertyChanged();
                }
            }
        }

        public string ErrorText
        {
            get => _errorText;
            private set
            {
                if (_errorText != value)
                {
                    _errorText = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => !string.IsNullOrEmpty(_errorText);

        public FunctionStats SelectedFunction
        {
            get => _selectedFunction;
            set
            {
                if (!ReferenceEquals(_selectedFunction, value))
                {
                    _selectedFunction = value;
                    OnPropertyChanged();
                    _ = LoadTracesForSelectedFunctionAsync(value);
                }
            }
        }

        public TraceVariationItem SelectedTraceVariation
        {
            get => _selectedTraceVariation;
            set
            {
                if (!ReferenceEquals(_selectedTraceVariation, value))
                {
                    _selectedTraceVariation = value;
                    OnPropertyChanged();
                    CallTreeVm.LoadRoot(value?.Root, clearHistory: true);
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>
        ///     Loads index + scans .profile summary asynchronously (call counts &amp; thread roots).
        /// </summary>
        public async Task LoadProfileAsync(string profilePath, string indexPath, Filter filter)
        {
            CancelPendingTraceLoad();
            ErrorText = string.Empty;
            IsLoadingProfile = true;
            ProfileStatusText = "Indexing profile...";
            _profilePath = profilePath;

            FilteredFunctions.ReplaceAll(Array.Empty<FunctionStats>());
            TraceVariations.ReplaceAll(Array.Empty<TraceVariationItem>());
            CallTreeVm.LoadRoot(null);

            try
            {
                var sw = Stopwatch.StartNew();
                var (idMap, summary) = await Task.Run(() =>
                {
                    var parser = new ProfileParser();
                    var map = parser.ParseIndex(indexPath, filter ?? Filter.Default());
                    var sum = ProfileSummary.Scan(parser, profilePath, map);
                    return (map, sum);
                });
                sw.Stop();

                _idToFuncInfo = idMap;
                _allFunctions = summary.Functions;
                ProfileStatusText = $"{summary.TotalEvents:N0} events | {summary.Functions.Count:N0} functions | {summary.ThreadCount} threads ({sw.ElapsedMilliseconds} ms)";

                ApplyFunctionFilter();
            }
            catch (Exception ex)
            {
                ErrorText = $"Failed to load profile: {ex.Message}";
                ProfileStatusText = string.Empty;
            }
            finally
            {
                IsLoadingProfile = false;
            }
        }

        /// <summary>
        ///     Programmatically selects an entry function by full name (e.g. from CSharpCodeAnalyst).
        /// </summary>
        public async Task SelectEntryFunctionAsync(string fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName) || _allFunctions.Count == 0)
            {
                return;
            }

            var match = _allFunctions.FirstOrDefault(f =>
                            string.Equals(f.FullName, fullName, StringComparison.Ordinal))
                        ?? _allFunctions.FirstOrDefault(f =>
                            f.FullName.EndsWith(fullName, StringComparison.OrdinalIgnoreCase));

            if (match != null)
            {
                _selectedFunction = match;
                OnPropertyChanged(nameof(SelectedFunction));
                await LoadTracesForSelectedFunctionAsync(match);
            }
        }

        public void ApplyFunctionFilter()
        {
            if (_allFunctions.Count == 0)
            {
                FilteredFunctions.ReplaceAll(Array.Empty<FunctionStats>());
                return;
            }

            string query = _functionSearchText.Trim();
            bool hasQuery = query.Length > 0;
            var filtered = new List<FunctionStats>(_allFunctions.Count);

            for (int i = 0; i < _allFunctions.Count; i++)
            {
                var f = _allFunctions[i];

                if (f.CallCount == 0)
                {
                    continue;
                }

                if (_onlyRootFunctions && !f.IsThreadRoot)
                {
                    continue;
                }

                if (!_showBannedFunctions && f.IsBanned)
                {
                    continue;
                }

                if (hasQuery &&
                    f.FullName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                filtered.Add(f);
            }

            FilteredFunctions.ReplaceAll(filtered);
        }

        private async Task LoadTracesForSelectedFunctionAsync(FunctionStats functionStats)
        {
            CancelPendingTraceLoad();
            ErrorText = string.Empty;

            if (functionStats == null || string.IsNullOrEmpty(_profilePath) || _idToFuncInfo == null)
            {
                TraceVariations.ReplaceAll(Array.Empty<TraceVariationItem>());
                SelectedTraceVariation = null;
                return;
            }

            var cts = new CancellationTokenSource();
            _traceLoadCts = cts;
            var token = cts.Token;
            IsLoadingTrace = true;

            try
            {
                var sw = Stopwatch.StartNew();
                var variations = await Task.Run(() =>
                {
                    var tree = CallTree.FromProfile(_profilePath, _idToFuncInfo, functionStats.Representative);
                    return BuildVariationItems(tree.SequenceVariations);
                }, token);
                sw.Stop();

                if (token.IsCancellationRequested)
                {
                    return;
                }

                TraceVariations.ReplaceAll(variations);
                SelectedTraceVariation = variations.Count > 0 ? variations[0] : null;
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer selection
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    ErrorText = $"Failed to extract traces: {ex.Message}";
                }
            }
            finally
            {
                if (ReferenceEquals(_traceLoadCts, cts))
                {
                    IsLoadingTrace = false;
                }
            }
        }

        private static List<TraceVariationItem> BuildVariationItems(List<TreeCall> sequences)
        {
            var items = new List<TraceVariationItem>();
            if (sequences == null || sequences.Count == 0)
            {
                return items;
            }

            int totalNodesAll = 0;
            for (int i = 0; i < sequences.Count; i++)
            {
                int count = CountNodesIterative(sequences[i]);
                totalNodesAll += count;
                items.Add(new TraceVariationItem($"Trace #{i + 1} ({count:N0} calls)", sequences[i], count));
            }

            if (sequences.Count > 1)
            {
                var actor = TreeCall.CreateActor();
                for (int i = 0; i < sequences.Count; i++)
                {
                    actor.AddChild(sequences[i]);
                }

                items.Add(new TraceVariationItem(
                    $"All {sequences.Count:N0} traces combined ({totalNodesAll:N0} calls)",
                    actor,
                    totalNodesAll + 1));
            }

            return items;
        }

        private static int CountNodesIterative(TreeCall root)
        {
            if (root == null)
            {
                return 0;
            }

            int count = 0;
            var stack = new Stack<TreeCall>(32);
            stack.Push(root);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                count++;
                if (current.HasChildren)
                {
                    var children = current.Children;
                    for (int i = 0; i < children.Count; i++)
                    {
                        stack.Push(children[i]);
                    }
                }
            }

            return count;
        }

        private void CancelPendingTraceLoad()
        {
            var prev = _traceLoadCts;
            _traceLoadCts = null;
            if (prev != null)
            {
                try { prev.Cancel(); } catch { }
                prev.Dispose();
            }
        }

        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
