using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Launcher.Execution;
using Launcher.Profiler;

namespace Launcher.Models
{
    /// <summary>
    ///     Given a start function find all traces where this start function is called.
    ///     <see cref="SequenceVariations" />
    ///     The traces contain all(!) invocations from the starting point.
    ///     This model requires new TreeCall instances whenever a function is called. This is different
    ///     in the call graph model.
    ///     Noteworthy things:
    ///     - A tail call has no associated leave token.
    ///     - You cannot compare function names due to method overloading. Always use the Ids.
    ///     - If a method is closed that is not the active function on the stack an exception or jump happened.
    /// </summary>
    internal sealed class CallTree
    {
        private readonly Dictionary<ulong, Stack<TreeCall>> _tidToStack = new Dictionary<ulong, Stack<TreeCall>>();

        private CallTree()
        {
        }

        /// <summary>
        ///     The final found sequences starting from the entry function.
        ///     Each entry is a trace of the start function.
        /// </summary>
        public List<TreeCall> SequenceVariations { get; private set; }

        public static CallTree FromProfile(
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo,
            FunctionInfo entryFunction,
            IProgress progress = null)
        {
            var parser = new ProfileParser(progress);
            return FromParser(parser, profilePath, idToFuncInfo, entryFunction);
        }

        internal static CallTree FromParser(
            ProfileParser parser,
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo,
            FunctionInfo entryFunction)
        {
            var model = new CallTree();
            model.BuildFromProfile(parser, profilePath, idToFuncInfo, entryFunction);
            return model;
        }

        private void BuildFromProfile(
            ProfileParser parser,
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo,
            FunctionInfo entryFunction)
        {
            var sequenceVariations = new List<TreeCall>();
            _tidToStack.Clear();

            // Pre-resolve all FunctionIDs matching entryFunction.FullName once,
            // avoiding per-event string comparisons and Dictionary lookups during scan.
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

            parser.ReadEventChunks(profilePath, (threadId, events, eventCount) =>
            {
                ProcessChunk(
                    threadId,
                    events,
                    eventCount,
                    idToFuncInfo,
                    entryFunction,
                    hasSingleEntryId,
                    singleEntryId,
                    multiEntryIds,
                    sequenceVariations);
            });

            SequenceVariations = sequenceVariations;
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
            List<TreeCall> sequenceVariations)
        {
            // Look up thread stack ONCE per chunk (e.g. once per 8,192 events)
            _tidToStack.TryGetValue(threadId, out var stack);

            ulong lastFid = 0;
            FunctionInfo lastFuncInfo = null;

            fixed (byte* basePtr = events)
            {
                byte* p = basePtr;
                byte* end = basePtr + eventCount * ProfileParser.EventRecordSize;

                while (p < end)
                {
                    // Fast skip loop when this thread is NOT inside the start function:
                    // Zero allocations, zero Dictionary lookups, pure linear scan.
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

                        // Found an invocation of the start function!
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
                            // Standalone tail call has no Leave event
                            sequenceVariations.Add(rootCall);
                        }

                        continue;
                    }

                    // Active trace tracking loop for this thread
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
                            // Tail calls do not produce a matching Leave event
                            stack.Push(enterFunc);
                        }
                    }
                    else if (token == (byte)Tokens.TokenLeave)
                    {
                        // Direct ulong comparison without looking up FunctionInfo
                        while (stack.Count > 0 && stack.Peek().Id != fid)
                        {
                            // Exception unwind
                            stack.Pop();
                        }

                        if (stack.Count > 0)
                        {
                            var leaveFunc = stack.Pop();
                            if (stack.Count == 0)
                            {
                                // Sequence complete
                                sequenceVariations.Add(leaveFunc);
                                _tidToStack.Remove(threadId);
                                stack = null;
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
