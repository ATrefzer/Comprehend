using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace SequenceTraceExplorer.Profiler
{
    public enum Tokens : byte
    {
        TokenCreateThread = 0,
        TokenDestroyThread = 1,
        TokenEnter = 2,
        TokenLeave = 3,
        TokenTailCall = 4
    }

    /// <summary>
    ///     Callback invoked per thread chunk.
    ///     Each record in <paramref name="events"/> is 9 bytes: [0]=Tokens, [1..8]=ulong FunctionId (little-endian).
    /// </summary>
    public delegate void ProfileChunkHandler(ulong threadId, ReadOnlySpan<byte> events, int eventCount);

    public sealed class ProfileParser
    {
        public const int EventRecordSize = 9;
        private const int FileHeaderSize = 16;
        private const int ChunkHeaderSize = 16;
        private const uint FormatMagic = 0x4652504D; // "MPRF" little-endian
        private const uint ExpectedVersion = 2;
        private const int ReadBufferSize = 4 * 1024 * 1024; // 4 MB sequential read buffer

        private readonly Action<string, int> _progress;

        public ProfileParser(Action<string, int> progress = null)
        {
            _progress = progress;
        }

        public Dictionary<ulong, FunctionInfo> ParseIndex(string path, Filter filter)
        {
            var dictionary = new Dictionary<ulong, FunctionInfo>(4096);

            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var span = line.AsSpan().Trim();
                if (span.IsEmpty)
                {
                    continue;
                }

                var firstTab = span.IndexOf('\t');
                if (firstTab <= 0)
                {
                    continue;
                }

                var rest = span.Slice(firstTab + 1);
                var secondTab = rest.IndexOf('\t');
                if (secondTab <= 0)
                {
                    continue;
                }

                var idSpan = span.Slice(0, firstTab).Trim();
                var nameSpan = rest.Slice(0, secondTab).Trim();
                var visSpan = rest.Slice(secondTab + 1).Trim();

                var funcId = ulong.Parse(idSpan);
                var funcName = nameSpan.ToString();
                var isPublic = visSpan.Length > 0 && visSpan[0] == '+';

                var filtered = filter != null && filter.IsFiltered(funcName);
                dictionary[funcId] = new FunctionInfo(funcId, funcName, isPublic, filtered);
            }

            return dictionary;
        }

        public void ReadEventChunks(string path, ProfileChunkHandler onChunk, CancellationToken cancellationToken = default)
        {
            if (onChunk == null)
            {
                throw new ArgumentNullException(nameof(onChunk));
            }

            cancellationToken.ThrowIfCancellationRequested();

            using var handle = File.OpenHandle(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                FileOptions.SequentialScan);

            long fileLength = RandomAccess.GetLength(handle);
            if (fileLength == 0)
            {
                return;
            }

            Span<byte> headerProbe = stackalloc byte[FileHeaderSize];
            int headerRead = fileLength >= FileHeaderSize
                ? RandomAccess.Read(handle, headerProbe, 0)
                : 0;

            if (headerRead == FileHeaderSize &&
                BinaryPrimitives.ReadUInt32LittleEndian(headerProbe) == FormatMagic)
            {
                uint version = BinaryPrimitives.ReadUInt32LittleEndian(headerProbe.Slice(4));
                uint eventSize = BinaryPrimitives.ReadUInt32LittleEndian(headerProbe.Slice(8));

                if (version != ExpectedVersion || eventSize != EventRecordSize)
                {
                    throw new InvalidDataException(
                        $"Unsupported MiniProfiler format: version={version}, eventSize={eventSize}.");
                }

                ReadV2Chunks(handle, fileLength, onChunk, cancellationToken);
            }
            else
            {
                ReadLegacyV1AsChunks(handle, fileLength, onChunk, cancellationToken);
            }
        }

        private void ReadV2Chunks(
            Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            long fileLength,
            ProfileChunkHandler onChunk,
            CancellationToken cancellationToken)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
            try
            {
                long fileOffset = FileHeaderSize;
                int validBytes = 0;
                int pos = 0;
                long totalEvents = 0;
                int lastProgress = -1;

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int available = validBytes - pos;
                    if (available < ChunkHeaderSize)
                    {
                        if (!RefillBuffer(handle, ref buffer, ref pos, ref validBytes, ref fileOffset, ChunkHeaderSize))
                        {
                            break;
                        }
                        available = validBytes - pos;
                        if (available < ChunkHeaderSize)
                        {
                            break;
                        }
                    }

                    var headerSpan = buffer.AsSpan(pos, ChunkHeaderSize);
                    ulong threadId = BinaryPrimitives.ReadUInt64LittleEndian(headerSpan);
                    uint eventCount = BinaryPrimitives.ReadUInt32LittleEndian(headerSpan.Slice(8));
                    int payloadBytes = checked((int)(eventCount * EventRecordSize));
                    int totalChunkBytes = ChunkHeaderSize + payloadBytes;

                    if (available < totalChunkBytes)
                    {
                        if (!RefillBuffer(handle, ref buffer, ref pos, ref validBytes, ref fileOffset, totalChunkBytes))
                        {
                            break;
                        }
                        if (validBytes - pos < totalChunkBytes)
                        {
                            break;
                        }
                    }

                    if (eventCount > 0)
                    {
                        onChunk(threadId, buffer.AsSpan(pos + ChunkHeaderSize, payloadBytes), (int)eventCount);
                        totalEvents += eventCount;
                    }

                    pos += totalChunkBytes;

                    if (_progress != null)
                    {
                        long processedBytes = fileOffset - (validBytes - pos);
                        int currentProgress = (int)((double)processedBytes / fileLength * 100.0);
                        if (currentProgress > lastProgress)
                        {
                            lastProgress = currentProgress;
                            _progress($"Reading profile: {totalEvents:N0} events", currentProgress);
                        }
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static bool RefillBuffer(
            Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            ref byte[] buffer,
            ref int pos,
            ref int validBytes,
            ref long fileOffset,
            int minBytesRequired)
        {
            int remaining = validBytes - pos;

            if (minBytesRequired > buffer.Length)
            {
                byte[] larger = ArrayPool<byte>.Shared.Rent(minBytesRequired);
                if (remaining > 0)
                {
                    Buffer.BlockCopy(buffer, pos, larger, 0, remaining);
                }
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = larger;
            }
            else if (remaining > 0 && pos > 0)
            {
                Buffer.BlockCopy(buffer, pos, buffer, 0, remaining);
            }

            pos = 0;
            validBytes = remaining;

            while (validBytes < minBytesRequired)
            {
                int bytesRead = RandomAccess.Read(handle, buffer.AsSpan(validBytes), fileOffset);
                if (bytesRead == 0)
                {
                    return validBytes >= minBytesRequired;
                }
                validBytes += bytesRead;
                fileOffset += bytesRead;
            }

            return true;
        }

        private void ReadLegacyV1AsChunks(
            Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            long fileLength,
            ProfileChunkHandler onChunk,
            CancellationToken cancellationToken)
        {
            const int maxBatchEvents = 8192;
            byte[] readBuf = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
            byte[] batchBuf = ArrayPool<byte>.Shared.Rent(maxBatchEvents * EventRecordSize);

            try
            {
                long fileOffset = 0;
                int validBytes = 0;
                int pos = 0;
                long totalEvents = 0;
                int lastProgress = -1;

                bool hasBatchTid = false;
                ulong batchTid = 0;
                int batchCount = 0;

                while (true)
                {
                    if ((totalEvents & 0x1FFF) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (validBytes - pos < 18)
                    {
                        if (!RefillBuffer(handle, ref readBuf, ref pos, ref validBytes, ref fileOffset, 10))
                        {
                            break;
                        }
                    }

                    int available = validBytes - pos;
                    if (available < 10)
                    {
                        break;
                    }

                    ushort rawToken = BinaryPrimitives.ReadUInt16LittleEndian(readBuf.AsSpan(pos, 2));
                    bool hasFuncId = rawToken == (ushort)Tokens.TokenEnter ||
                                     rawToken == (ushort)Tokens.TokenLeave ||
                                     rawToken == (ushort)Tokens.TokenTailCall;
                    int recordSize = hasFuncId ? 18 : 10;

                    if (available < recordSize)
                    {
                        if (!RefillBuffer(handle, ref readBuf, ref pos, ref validBytes, ref fileOffset, recordSize))
                        {
                            break;
                        }
                    }

                    ulong tid = BinaryPrimitives.ReadUInt64LittleEndian(readBuf.AsSpan(pos + 2, 8));
                    ulong fid = hasFuncId
                        ? BinaryPrimitives.ReadUInt64LittleEndian(readBuf.AsSpan(pos + 10, 8))
                        : 0;
                    pos += recordSize;

                    if (hasBatchTid && (tid != batchTid || batchCount == maxBatchEvents))
                    {
                        onChunk(batchTid, batchBuf.AsSpan(0, batchCount * EventRecordSize), batchCount);
                        batchCount = 0;
                    }

                    batchTid = tid;
                    hasBatchTid = true;

                    int dst = batchCount * EventRecordSize;
                    batchBuf[dst] = (byte)rawToken;
                    Unsafe.WriteUnaligned(ref batchBuf[dst + 1], fid);
                    batchCount++;
                    totalEvents++;

                    if (_progress != null && (totalEvents & 0x3FFFF) == 0)
                    {
                        long processedBytes = fileOffset - (validBytes - pos);
                        int currentProgress = (int)((double)processedBytes / fileLength * 100.0);
                        if (currentProgress > lastProgress)
                        {
                            lastProgress = currentProgress;
                            _progress($"Reading profile (v1): {totalEvents:N0} events", currentProgress);
                        }
                    }
                }

                if (batchCount > 0)
                {
                    onChunk(batchTid, batchBuf.AsSpan(0, batchCount * EventRecordSize), batchCount);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(readBuf);
                ArrayPool<byte>.Shared.Return(batchBuf);
            }
        }
    }
}
