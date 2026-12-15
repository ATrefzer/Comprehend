#pragma once

#include <cstdint>

// Binary format Version 2 for MiniProfiler (.profile)
//
// File layout:
//   [ProfileFileHeader (16 bytes)]
//   [ProfileChunkHeader (16 bytes)][ProfileEventRecord * eventCount (9 bytes each)]
//   [ProfileChunkHeader (16 bytes)][ProfileEventRecord * eventCount (9 bytes each)]
//   ...
//
// Each chunk belongs to a single ThreadID, so ThreadID is stored once per chunk
// instead of once per event (halving file size while keeping full 64-bit FunctionIDs).

namespace MiniProfilerFormat
{
	constexpr char FILE_MAGIC[4] = { 'M', 'P', 'R', 'F' };
	constexpr uint32_t FORMAT_VERSION = 2;

	enum EventToken : uint8_t
	{
		TokenCreateThread = 0,
		TokenDestroyThread = 1,
		TokenEnter = 2,
		TokenLeave = 3,
		TokenTailCall = 4,
	};

#pragma pack(push, 1)
	struct ProfileFileHeader
	{
		char magic[4];
		uint32_t version;
		uint32_t eventSize;
		uint32_t flags;
	};

	struct ProfileChunkHeader
	{
		uint64_t threadId;
		uint32_t eventCount;
		uint32_t reserved;
	};

	struct ProfileEventRecord
	{
		uint8_t token;
		uint64_t functionId;
	};
#pragma pack(pop)

	static_assert(sizeof(ProfileFileHeader) == 16, "ProfileFileHeader must be 16 bytes");
	static_assert(sizeof(ProfileChunkHeader) == 16, "ProfileChunkHeader must be 16 bytes");
	static_assert(sizeof(ProfileEventRecord) == 9, "ProfileEventRecord must be 9 bytes");
}
