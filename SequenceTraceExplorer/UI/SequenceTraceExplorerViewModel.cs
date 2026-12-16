using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SequenceTraceExplorer.Common;
using SequenceTraceExplorer.Models;
using SequenceTraceExplorer.Profiler;

namespace SequenceTraceExplorer.UI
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

    public sealed class SequenceTraceExplorerViewModel : INotifyPropertyChanged
    {
        private const int MaxLoadedVariations = 200;
        private const int SelectionDebounceMs = 60;

        private string _profilePath;
        private Dictionary<ulong, FunctionInfo> _idToFuncInfo;
        private IReadOnlyList<FunctionStats> _allFunctions = Array.Empty<FunctionStats>();
        private CancellationTokenSource _traceLoadCts;
        private int _traceLoadGeneration;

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
        ///     Loads index + scans .profile summary asynchronously.
        /// </summary>
        public async Task LoadProfileAsync(string profilePath, string indexPath, Filter filter = null)
        {
            CancelPendingTraceLoad();
            IsLoadingTrace = false;
            _selectedFunction = null;
            OnPropertyChanged(nameof(SelectedFunction));
            _selectedTraceVariation = null;
            OnPropertyChanged(nameof(SelectedTraceVariation));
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

                ApplyLoadedProfile(profilePath, idMap, summary, sw.ElapsedMilliseconds);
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
        ///     Directly binds a profile that was already indexed in the background by the host application.
        /// </summary>
        public void LoadPreloadedProfile(string profilePath, Dictionary<ulong, FunctionInfo> idToFuncInfo, ProfileSummary summary)
        {
            CancelPendingTraceLoad();
            IsLoadingTrace = false;
            _selectedFunction = null;
            OnPropertyChanged(nameof(SelectedFunction));
            _selectedTraceVariation = null;
            OnPropertyChanged(nameof(SelectedTraceVariation));
            ErrorText = string.Empty;
            TraceVariations.ReplaceAll(Array.Empty<TraceVariationItem>());
            CallTreeVm.LoadRoot(null);
            ApplyLoadedProfile(profilePath, idToFuncInfo, summary, elapsedMs: -1);
        }

        private void ApplyLoadedProfile(string profilePath, Dictionary<ulong, FunctionInfo> idMap, ProfileSummary summary, long elapsedMs)
        {
            _profilePath = profilePath;
            _idToFuncInfo = idMap;
            _allFunctions = summary.Functions;
            ProfileStatusText = elapsedMs >= 0
                ? $"{summary.TotalEvents:N0} events | {summary.Functions.Count:N0} functions | {summary.ThreadCount} threads ({elapsedMs} ms)"
                : $"{summary.TotalEvents:N0} events | {summary.Functions.Count:N0} functions | {summary.ThreadCount} threads";

            ApplyFunctionFilter();
        }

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
            int generation = CancelPendingTraceLoad();
            ErrorText = string.Empty;

            if (functionStats == null || string.IsNullOrEmpty(_profilePath) || _idToFuncInfo == null)
            {
                IsLoadingTrace = false;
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
                // Brief debounce so rapid clicking through the function list cancels superseded scans immediately
                await Task.Delay(SelectionDebounceMs, token);

                var (variations, _) = await Task.Run(() =>
                {
                    var tree = CallTree.FromProfile(
                        _profilePath,
                        _idToFuncInfo,
                        functionStats.Representative,
                        maxVariations: MaxLoadedVariations,
                        cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    return (BuildVariationItems(tree.SequenceVariations, tree.WasTruncated), tree.WasTruncated);
                }, token);

                if (token.IsCancellationRequested || generation != _traceLoadGeneration)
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
                if (!token.IsCancellationRequested && generation == _traceLoadGeneration)
                {
                    ErrorText = $"Failed to extract traces: {ex.Message}";
                }
            }
            finally
            {
                if (ReferenceEquals(_traceLoadCts, cts))
                {
                    _traceLoadCts = null;
                }

                cts.Dispose();

                if (generation == _traceLoadGeneration)
                {
                    IsLoadingTrace = false;
                }
            }
        }

        private static List<TraceVariationItem> BuildVariationItems(List<TreeCall> sequences, bool wasTruncated)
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

                string label = wasTruncated
                    ? $"First {sequences.Count:N0} traces combined ({totalNodesAll:N0} calls, capped)"
                    : $"All {sequences.Count:N0} traces combined ({totalNodesAll:N0} calls)";

                items.Add(new TraceVariationItem(label, actor, totalNodesAll + 1));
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

        private int CancelPendingTraceLoad()
        {
            int generation = Interlocked.Increment(ref _traceLoadGeneration);
            var prev = _traceLoadCts;
            _traceLoadCts = null;
            if (prev != null)
            {
                try { prev.Cancel(); } catch { }
            }
            return generation;
        }

        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
