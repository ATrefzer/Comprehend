using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Launcher.Execution;
using Launcher.Profiler;

namespace Launcher.Models
{
    /// <summary>
    ///     Pre-filtered, but contains banned function calls that later call visible functions.
    /// </summary>
    internal sealed class CallGraph
    {
        private const int CacheSize = 256;
        private const int CacheMask = CacheSize - 1;

        /// <summary>
        ///     All functions collected during processing of the profile.
        /// </summary>
        private Dictionary<ulong, GraphCall> _functions;
        private readonly Dictionary<ulong, Stack<GraphCall>> _tidToStack = new Dictionary<ulong, Stack<GraphCall>>();

        // Tiny L1-resident direct-mapped caches eliminate 99%+ of Dictionary/HashSet lookups in tight loops
        private readonly ulong[] _funcCacheIds = new ulong[CacheSize];
        private readonly GraphCall[] _funcCacheNodes = new GraphCall[CacheSize];
        private readonly GraphCall[] _edgeCacheParents = new GraphCall[CacheSize];
        private readonly GraphCall[] _edgeCacheChildren = new GraphCall[CacheSize];

        public CallGraph(List<GraphCall> model)
        {
            AllFunctions = model;
        }

        private CallGraph()
        {
        }

        public List<GraphCall> AllFunctions { get; private set; }

        public static CallGraph FromProfile(
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo,
            IProgress progress = null)
        {
            var parser = new ProfileParser(progress);
            return FromParser(parser, profilePath, idToFuncInfo);
        }

        internal static CallGraph FromParser(
            ProfileParser parser,
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo)
        {
            var model = new CallGraph();
            model.BuildFromProfile(parser, profilePath, idToFuncInfo);
            return model;
        }

        private void BuildFromProfile(
            ProfileParser parser,
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo)
        {
            _tidToStack.Clear();
            _functions = new Dictionary<ulong, GraphCall>(idToFuncInfo.Count);
            Array.Clear(_funcCacheIds);
            Array.Clear(_funcCacheNodes);
            Array.Clear(_edgeCacheParents);
            Array.Clear(_edgeCacheChildren);

            parser.ReadEventChunks(profilePath, (threadId, events, eventCount) =>
            {
                ProcessChunk(threadId, events, eventCount, idToFuncInfo);
            });

            // Single-pass ancestor marking & pruning on unique functions only (instead of per-event churn)
            FinalizeAndPruneHiddenCalls();

            AllFunctions = new List<GraphCall>(_functions.Values);
            _tidToStack.Clear();
            _functions.Clear();
        }

        private unsafe void ProcessChunk(
            ulong threadId,
            ReadOnlySpan<byte> events,
            int eventCount,
            Dictionary<ulong, FunctionInfo> idToFuncInfo)
        {
            // Look up thread stack ONCE per chunk
            if (!_tidToStack.TryGetValue(threadId, out var stack))
            {
                stack = new Stack<GraphCall>(32);
                _tidToStack.Add(threadId, stack);
            }

            GraphCall activeFunc = stack.Count > 0 ? stack.Peek() : null;
            var funcCacheIds = _funcCacheIds;
            var funcCacheNodes = _funcCacheNodes;
            var edgeCacheParents = _edgeCacheParents;
            var edgeCacheChildren = _edgeCacheChildren;

            fixed (byte* basePtr = events)
            {
                byte* p = basePtr;
                byte* end = basePtr + eventCount * ProfileParser.EventRecordSize;

                while (p < end)
                {
                    byte token = *p;
                    ulong fid = Unsafe.ReadUnaligned<ulong>(p + 1);
                    p += ProfileParser.EventRecordSize;

                    if (token == (byte)Tokens.TokenEnter)
                    {
                        if (stack == null)
                        {
                            stack = new Stack<GraphCall>(32);
                            _tidToStack[threadId] = stack;
                        }

                        // L1 direct-mapped lookup for fid -> GraphCall
                        int fSlot = (int)((fid >> 4) ^ (fid >> 12)) & CacheMask;
                        GraphCall enterFunc = funcCacheNodes[fSlot];
                        if (enterFunc == null || funcCacheIds[fSlot] != fid)
                        {
                            if (!_functions.TryGetValue(fid, out enterFunc))
                            {
                                if (!idToFuncInfo.TryGetValue(fid, out var info))
                                {
                                    continue;
                                }
                                enterFunc = new GraphCall(info);
                                _functions.Add(fid, enterFunc);
                            }
                            funcCacheIds[fSlot] = fid;
                            funcCacheNodes[fSlot] = enterFunc;
                        }

                        if (activeFunc != null)
                        {
                            if (ReferenceEquals(activeFunc, enterFunc))
                            {
                                activeFunc.IsRecursive = true;
                            }

                            // L1 direct-mapped edge deduplication cache (skips HashSet.Add on repeated edges)
                            ulong pId = activeFunc.Id;
                            int eSlot = (int)(((pId >> 4) * 31) ^ (fid >> 4)) & CacheMask;
                            if (!ReferenceEquals(edgeCacheParents[eSlot], activeFunc) ||
                                !ReferenceEquals(edgeCacheChildren[eSlot], enterFunc))
                            {
                                if (activeFunc.Children.Add(enterFunc))
                                {
                                    enterFunc.Parents.Add(activeFunc);
                                }
                                edgeCacheParents[eSlot] = activeFunc;
                                edgeCacheChildren[eSlot] = enterFunc;
                            }
                        }

                        stack.Push(enterFunc);
                        activeFunc = enterFunc;
                    }
                    else if (token == (byte)Tokens.TokenLeave)
                    {
                        if (activeFunc != null)
                        {
                            // Fast path: normal non-exception return matches top of stack immediately
                            if (activeFunc.Id == fid)
                            {
                                stack.Pop();
                                activeFunc = stack.Count > 0 ? stack.Peek() : null;
                            }
                            else
                            {
                                // Exception unwind
                                while (stack.Count > 0 && stack.Peek().Id != fid)
                                {
                                    stack.Pop();
                                }

                                if (stack.Count > 0)
                                {
                                    stack.Pop();
                                    activeFunc = stack.Count > 0 ? stack.Peek() : null;
                                }
                                else
                                {
                                    activeFunc = null;
                                }
                            }
                        }
                    }
                    else if (token == (byte)Tokens.TokenTailCall)
                    {
                        if (!_functions.TryGetValue(fid, out var tailFunc))
                        {
                            if (!idToFuncInfo.TryGetValue(fid, out var info))
                            {
                                continue;
                            }
                            tailFunc = new GraphCall(info);
                            _functions.Add(fid, tailFunc);
                        }
                        tailFunc.TailCall = true;
                    }
                    else if (token == (byte)Tokens.TokenDestroyThread)
                    {
                        _tidToStack.Remove(threadId);
                        stack = null;
                        activeFunc = null;
                    }
                }
            }
        }

        /// <summary>
        ///     Marks all ancestors of visible functions once, then removes banned functions
        ///     that never lead to any visible function.
        /// </summary>
        private void FinalizeAndPruneHiddenCalls()
        {
            var queue = new Queue<GraphCall>();

            // Seed BFS with every visible (non-banned) function
            foreach (var func in _functions.Values)
            {
                if (!func.IsBanned)
                {
                    queue.Enqueue(func);
                }
            }

            // Propagate HasVisibleChildren upwards through Parents
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var parent in current.Parents)
                {
                    if (!parent.HasVisibleChildren)
                    {
                        parent.HasVisibleChildren = true;
                        queue.Enqueue(parent);
                    }
                }
            }

            // Collect and remove all banned nodes that have no visible descendants
            var toRemove = new List<GraphCall>();
            foreach (var func in _functions.Values)
            {
                if (func.IsBanned && !func.HasVisibleChildren)
                {
                    toRemove.Add(func);
                }
            }

            foreach (var dead in toRemove)
            {
                _functions.Remove(dead.Id);
                foreach (var parent in dead.Parents)
                {
                    parent.Children.Remove(dead);
                }
                dead.Parents.Clear();
            }
        }
    }
}
