using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using SequenceTraceExplorer.Profiler;

namespace SequenceTraceExplorer.Models
{
    public sealed class CallTree
    {
        private readonly Dictionary<ulong, Stack<TreeCall>> _tidToStack = new Dictionary<ulong, Stack<TreeCall>>();

        private CallTree()
        {
        }

        public List<TreeCall> SequenceVariations { get; private set; }
        public bool WasTruncated { get; private set; }

        public static CallTree FromProfile(
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo,
            FunctionInfo entryFunction,
            Action<string, int> progress = null,
            int maxVariations = int.MaxValue,
            CancellationToken cancellationToken = default)
        {
            var parser = new ProfileParser(progress);
            return FromParser(parser, profilePath, idToFuncInfo, entryFunction, maxVariations, cancellationToken);
        }

        public static CallTree FromParser(
            ProfileParser parser,
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo,
            FunctionInfo entryFunction,
            int maxVariations = int.MaxValue,
            CancellationToken cancellationToken = default)
        {
            var model = new CallTree();
            model.BuildFromProfile(parser, profilePath, idToFuncInfo, entryFunction, maxVariations, cancellationToken);
            return model;
        }

        private void BuildFromProfile(
            ProfileParser parser,
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo,
            FunctionInfo entryFunction,
            int maxVariations,
            CancellationToken cancellationToken)
        {
            var sequenceVariations = new List<TreeCall>();
            _tidToStack.Clear();

            var matchingIds = new List<ulong>(2);
            foreach (var kv in idToFuncInfo)
            {
                if (kv.Value.FullName == entryFunction.FullName)
                {
                    matchingIds.Add(kv.Key);
                }
            }

            if (matchingIds.Count == 0)
            {
                matchingIds.Add(entryFunction.Id);
            }

            bool hasSingleEntryId = matchingIds.Count == 1;
            ulong singleEntryId = hasSingleEntryId ? matchingIds[0] : 0;
            HashSet<ulong> multiEntryIds = hasSingleEntryId ? null : new HashSet<ulong>(matchingIds);

            using var limitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bool truncated = false;

            try
            {
                parser.ReadEventChunks(profilePath, (threadId, events, eventCount) =>
                {
                    if (sequenceVariations.Count >= maxVariations)
                    {
                        truncated = true;
                        limitCts.Cancel();
                        return;
                    }

                    ProcessChunk(
                        threadId,
                        events,
                        eventCount,
                        idToFuncInfo,
                        entryFunction,
                        hasSingleEntryId,
                        singleEntryId,
                        multiEntryIds,
                        sequenceVariations,
                        maxVariations);

                    if (sequenceVariations.Count >= maxVariations)
                    {
                        truncated = true;
                        limitCts.Cancel();
                    }
                }, limitCts.Token);
            }
            catch (OperationCanceledException) when (truncated && !cancellationToken.IsCancellationRequested)
            {
                // Stopped early because maxVariations limit was reached
            }

            SequenceVariations = sequenceVariations;
            WasTruncated = truncated;
            _tidToStack.Clear();
        }

        private unsafe void ProcessChunk(
            ulong threadId,
            ReadOnlySpan<byte> events,
            int eventCount,
            Dictionary<ulong, FunctionInfo> idToFuncInfo,
            FunctionInfo entryFunction,
            bool hasSingleEntryId,
            ulong singleEntryId,
            HashSet<ulong> multiEntryIds,
            List<TreeCall> sequenceVariations,
            int maxVariations)
        {
            _tidToStack.TryGetValue(threadId, out var stack);

            ulong lastFid = 0;
            FunctionInfo lastFuncInfo = null;

            fixed (byte* basePtr = events)
            {
                byte* p = basePtr;
                byte* end = basePtr + eventCount * ProfileParser.EventRecordSize;

                while (p < end)
                {
                    if (stack == null)
                    {
                        if (hasSingleEntryId)
                        {
                            while (p < end)
                            {
                                byte tok = *p;
                                if ((tok == (byte)Tokens.TokenEnter || tok == (byte)Tokens.TokenTailCall) &&
                                    Unsafe.ReadUnaligned<ulong>(p + 1) == singleEntryId)
                                {
                                    break;
                                }
                                p += ProfileParser.EventRecordSize;
                            }
                        }
                        else
                        {
                            while (p < end)
                            {
                                byte tok = *p;
                                if ((tok == (byte)Tokens.TokenEnter || tok == (byte)Tokens.TokenTailCall) &&
                                    multiEntryIds.Contains(Unsafe.ReadUnaligned<ulong>(p + 1)))
                                {
                                    break;
                                }
                                p += ProfileParser.EventRecordSize;
                            }
                        }

                        if (p >= end)
                        {
                            return;
                        }

                        byte entryTok = *p;
                        ulong entryFid = Unsafe.ReadUnaligned<ulong>(p + 1);
                        p += ProfileParser.EventRecordSize;

                        if (!idToFuncInfo.TryGetValue(entryFid, out var entryInfo))
                        {
                            entryInfo = entryFunction;
                        }

                        var rootCall = new TreeCall(entryInfo);
                        if (entryTok == (byte)Tokens.TokenEnter)
                        {
                            stack = new Stack<TreeCall>(32);
                            _tidToStack[threadId] = stack;
                            stack.Push(rootCall);
                        }
                        else
                        {
                            sequenceVariations.Add(rootCall);
                            if (sequenceVariations.Count >= maxVariations)
                            {
                                return;
                            }
                        }

                        continue;
                    }

                    byte token = *p;
                    ulong fid = Unsafe.ReadUnaligned<ulong>(p + 1);
                    p += ProfileParser.EventRecordSize;

                    if (token == (byte)Tokens.TokenEnter || token == (byte)Tokens.TokenTailCall)
                    {
                        FunctionInfo funcInfo;
                        if (fid == lastFid && lastFuncInfo != null)
                        {
                            funcInfo = lastFuncInfo;
                        }
                        else
                        {
                            if (!idToFuncInfo.TryGetValue(fid, out funcInfo))
                            {
                                continue;
                            }
                            lastFid = fid;
                            lastFuncInfo = funcInfo;
                        }

                        var enterFunc = new TreeCall(funcInfo);
                        if (stack.Count > 0)
                        {
                            stack.Peek().AddChild(enterFunc);
                        }

                        if (token == (byte)Tokens.TokenEnter)
                        {
                            stack.Push(enterFunc);
                        }
                    }
                    else if (token == (byte)Tokens.TokenLeave)
                    {
                        while (stack.Count > 0 && stack.Peek().Id != fid)
                        {
                            stack.Pop();
                        }

                        if (stack.Count > 0)
                        {
                            var leaveFunc = stack.Pop();
                            if (stack.Count == 0)
                            {
                                sequenceVariations.Add(leaveFunc);
                                _tidToStack.Remove(threadId);
                                stack = null;
                                if (sequenceVariations.Count >= maxVariations)
                                {
                                    return;
                                }
                            }
                        }
                    }
                    else if (token == (byte)Tokens.TokenDestroyThread)
                    {
                        _tidToStack.Remove(threadId);
                        stack = null;
                    }
                }
            }
        }
    }
}
