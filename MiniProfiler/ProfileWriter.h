#pragma once

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <mutex>
#include <string>
#include <thread>
#include <unordered_map>
#include <vector>
#include <corprof.h>
#include "Common/TextFileWriter.h"
#include "FunctionFilter.h"
#include "ProfileFormat.h"
#include "ProfilerApi.h"

class ProfileWriter
{
public:
	static constexpr uint32_t CHUNK_CAPACITY = 8192;        // 8K events * 9 bytes ~= 72 KB per thread (safe even for 500+ threads / x86)
	static constexpr size_t MAX_PENDING_CHUNKS = 256;       // ~18 MB backpressure cap on queued disk I/O
	static constexpr size_t MAX_FREE_POOL = 64;             // Max recycled chunks kept in pool (~4.6 MB)

	ProfileWriter(IProfilerApi* api, const std::wstring& profileFilePath, const FunctionFilter* filter = nullptr);
	~ProfileWriter();

	void FlushAndStop();
	void Release();

	void OnEnter(FunctionID funcId);
	void OnLeave(FunctionID funcId);
	void OnTailCall(FunctionID funcId);
	void OnThreadCreated(ThreadID tid);
	void OnThreadDestroyed(ThreadID tid);

	void WriteIndexFile(CppEssentials::TextFileWriter& writer);

	// Returns true if the function should be hooked (*pbHookFunction = TRUE),
	// false if it was excluded by the filter (*pbHookFunction = FALSE).
	bool AddFunctionInfo(FunctionID funcId);

	void Enable();
	void Disable();

	bool IsEnabled() const
	{
		return _isEnabled.load(std::memory_order_relaxed);
	}

private:
#pragma pack(push, 1)
	struct EventChunk
	{
		MiniProfilerFormat::ProfileChunkHeader header;
		// +1 extra slot so OnThreadDestroyed can append TokenDestroyThread directly
		MiniProfilerFormat::ProfileEventRecord events[CHUNK_CAPACITY + 1];
	};
#pragma pack(pop)

	struct ThreadContext
	{
		EventChunk* currentChunk = nullptr;
		uint64_t threadId = 0;
		uint8_t cacheLinePadding[48] = {};
	};

	void RecordEvent(MiniProfilerFormat::EventToken token, FunctionID funcId);
	ThreadContext* GetOrCreateThreadContext();
	EventChunk* AcquireChunk(uint64_t threadId);
	void SubmitChunk(EventChunk* chunk);
	void SubmitFullChunk(ThreadContext* ctx);
	void WriterThreadLoop();
	static bool WriteAllBytes(HANDLE fileHandle, const void* data, DWORD size);

private:
	std::atomic<bool> _isEnabled{ true };
	std::atomic<bool> _isShuttingDown{ false };

	IProfilerApi* _api = nullptr;
	const FunctionFilter* _filter = nullptr;
	HANDLE _fileHandle = INVALID_HANDLE_VALUE;

	// Function metadata table (protected independently from event recording)
	SRWLOCK _funcInfosLock = SRWLOCK_INIT;
	std::unordered_map<UINT_PTR, FunctionInfo*> _funcInfos;

	// Per-thread contexts (only locked once per thread creation/destruction/shutdown)
	std::mutex _contextsMutex;
	std::unordered_map<uint64_t, ThreadContext*> _activeContexts;
	std::vector<ThreadContext*> _allContexts;

	// Async writer queue and chunk pool (only locked once per CHUNK_CAPACITY events)
	std::mutex _queueMutex;
	std::condition_variable _pendingCv;
	std::condition_variable _freeCv;
	std::vector<EventChunk*> _pendingQueue;
	std::vector<EventChunk*> _freePool;
	std::atomic<uint32_t> _inFlightSubmits{ 0 };
	bool _stopWriter = false;
	std::thread _writerThread;
};
