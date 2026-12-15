using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Launcher.Execution;
using Launcher.Profiler;

namespace Launcher.Models
{
    public sealed class FunctionStats
    {
        public FunctionStats(FunctionInfo representative, long callCount, bool isThreadRoot)
        {
            Representative = representative;
            CallCount = callCount;
            IsThreadRoot = isThreadRoot;
        }

        public FunctionInfo Representative { get; }
        public long CallCount { get; }
        public bool IsThreadRoot { get; }

        public string FullName => Representative.FullName;
        public string ShortName => string.IsNullOrEmpty(Representative.TypeName)
            ? Representative.Function
            : $"{Representative.TypeName}.{Representative.Function}";
        public string Module => Representative.Module;
        public bool IsBanned => Representative.IsBanned;
    }

    /// <summary>
    ///     Single-pass fast summary of a .profile file: counts invocations per unique function name
    ///     and identifies top-level thread root functions without building any call trees.
    /// </summary>
    internal sealed class ProfileSummary
    {
        private const int CacheSize = 256;
        private const int CacheMask = CacheSize - 1;

        public IReadOnlyList<FunctionStats> Functions { get; }
        public long TotalEvents { get; }
        public int ThreadCount { get; }

        private ProfileSummary(IReadOnlyList<FunctionStats> functions, long totalEvents, int threadCount)
        {
            Functions = functions;
            TotalEvents = totalEvents;
            ThreadCount = threadCount;
        }

        public static ProfileSummary Scan(
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo,
            IProgress progress = null)
        {
            var parser = new ProfileParser(progress);
            return Scan(parser, profilePath, idToFuncInfo);
        }

        internal static ProfileSummary Scan(
            ProfileParser parser,
            string profilePath,
            Dictionary<ulong, FunctionInfo> idToFuncInfo)
        {
            // Group duplicate FunctionIDs that share the same FullName into a single dense slot 0..N-1
            var nameToSlot = new Dictionary<string, int>(idToFuncInfo.Count, StringComparer.Ordinal);
            var representatives = new List<FunctionInfo>(idToFuncInfo.Count);
            var fidToSlot = new Dictionary<ulong, int>(idToFuncInfo.Count);

            foreach (var kv in idToFuncInfo)
            {
                if (!nameToSlot.TryGetValue(kv.Value.FullName, out int slot))
                {
                    slot = representatives.Count;
                    nameToSlot.Add(kv.Value.FullName, slot);
                    representatives.Add(kv.Value);
                }
                fidToSlot[kv.Key] = slot;
            }

            int slotCount = representatives.Count;
            var callCounts = new long[slotCount];
            var isRoot = new bool[slotCount];

            // Tiny L1 direct-mapped cache: fid -> dense slot
            var cacheFids = new ulong[CacheSize];
            var cacheSlots = new int[CacheSize];
            Array.Fill(cacheSlots, -1);

            var tidToStack = new Dictionary<ulong, Stack<ulong>>();
            long totalEvents = 0;

            parser.ReadEventChunks(profilePath, (threadId, events, eventCount) =>
            {
                totalEvents += eventCount;
                ProcessChunk(threadId, events, eventCount, fidToSlot, cacheFids, cacheSlots, callCounts, isRoot, tidToStack);
            });

            var result = new List<FunctionStats>(slotCount);
            for (int i = 0; i < slotCount; i++)
            {
                result.Add(new FunctionStats(representatives[i], callCounts[i], isRoot[i]));
            }

            // Sort: roots first, then descending call count, then alphabetically
            result.Sort((a, b) =>
            {
                int cmp = b.IsThreadRoot.CompareTo(a.IsThreadRoot);
                if (cmp != 0) return cmp;
                cmp = b.CallCount.CompareTo(a.CallCount);
                if (cmp != 0) return cmp;
                return string.Compare(a.ShortName, b.ShortName, StringComparison.OrdinalIgnoreCase);
            });

            return new ProfileSummary(result, totalEvents, tidToStack.Count);
        }

        private static unsafe void ProcessChunk(
            ulong threadId,
            ReadOnlySpan<byte> events,
            int eventCount,
            Dictionary<ulong, int> fidToSlot,
            ulong[] cacheFids,
            int[] cacheSlots,
            long[] callCounts,
            bool[] isRoot,
            Dictionary<ulong, Stack<ulong>> tidToStack)
        {
            if (!tidToStack.TryGetValue(threadId, out var stack))
            {
                stack = new Stack<ulong>(32);
                tidToStack.Add(threadId, stack);
            }

            fixed (byte* basePtr = events)
            {
                byte* p = basePtr;
                byte* end = basePtr + eventCount * ProfileParser.EventRecordSize;

                while (p < end)
                {
                    byte tok = *p;
                    ulong fid = Unsafe.ReadUnaligned<ulong>(p + 1);
                    p += ProfileParser.EventRecordSize;

                    if (tok == (byte)Tokens.TokenEnter || tok == (byte)Tokens.TokenTailCall)
                    {
                        int cSlot = (int)((fid >> 4) ^ (fid >> 12)) & CacheMask;
                        int slot = cacheSlots[cSlot];
                        if (slot < 0 || cacheFids[cSlot] != fid)
                        {
                            if (!fidToSlot.TryGetValue(fid, out slot))
                            {
                                if (tok == (byte)Tokens.TokenEnter)
                                {
                                    stack.Push(fid);
                                }
                                continue;
                            }
                            cacheFids[cSlot] = fid;
                            cacheSlots[cSlot] = slot;
                        }

                        if (stack.Count == 0)
                        {
                            isRoot[slot] = true;
                        }

                        callCounts[slot]++;

                        if (tok == (byte)Tokens.TokenEnter)
                        {
                            stack.Push(fid);
                        }
                    }
                    else if (tok == (byte)Tokens.TokenLeave)
                    {
                        if (stack.Count > 0)
                        {
                            if (stack.Peek() == fid)
                            {
                                stack.Pop();
                            }
                            else
                            {
                                while (stack.Count > 0 && stack.Peek() != fid)
                                {
                                    stack.Pop();
                                }
                                if (stack.Count > 0)
                                {
                                    stack.Pop();
                                }
                            }
                        }
                    }
                    else if (tok == (byte)Tokens.TokenDestroyThread)
                    {
                        stack.Clear();
                    }
                }
            }
        }
    }
}
