#include "pch.h"
#include "ProfileWriter.h"
#include "Callbacks.h"
#include <algorithm>

using namespace MiniProfilerFormat;

namespace
{
	// Raw pointer TLS (no C++ TLS destructor -> safe during DLL unload / Loader Lock)
	thread_local void* t_threadContext = nullptr;
}

ProfileWriter::ProfileWriter(IProfilerApi* api, const std::wstring& profileFilePath, const FunctionFilter* filter)
	: _api(api), _filter(filter)
{
	_fileHandle = ::CreateFileW(
		profileFilePath.c_str(),
		GENERIC_WRITE,
		FILE_SHARE_READ,
		nullptr,
		CREATE_ALWAYS,
		FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN,
		nullptr);

	if (_fileHandle != INVALID_HANDLE_VALUE)
	{
		ProfileFileHeader fileHeader = {};
		fileHeader.magic[0] = FILE_MAGIC[0];
		fileHeader.magic[1] = FILE_MAGIC[1];
		fileHeader.magic[2] = FILE_MAGIC[2];
		fileHeader.magic[3] = FILE_MAGIC[3];
		fileHeader.version = FORMAT_VERSION;
		fileHeader.eventSize = static_cast<uint32_t>(sizeof(ProfileEventRecord));
		fileHeader.flags = 0;

		WriteAllBytes(_fileHandle, &fileHeader, static_cast<DWORD>(sizeof(fileHeader)));
	}

	// Pre-allocate a few chunks so initial threads don't hit heap allocation
	constexpr size_t initialChunks = 4;
	_freePool.reserve(MAX_FREE_POOL);
	_pendingQueue.reserve(MAX_PENDING_CHUNKS);
	for (size_t i = 0; i < initialChunks; ++i)
	{
		auto* chunk = new EventChunk();
		chunk->header.threadId = 0;
		chunk->header.eventCount = 0;
		chunk->header.reserved = 0;
		_freePool.push_back(chunk);
	}

	_writerThread = std::thread(&ProfileWriter::WriterThreadLoop, this);
}

ProfileWriter::~ProfileWriter()
{
	Release();
}

void ProfileWriter::Enable()
{
	if (_isShuttingDown.load(std::memory_order_acquire))
	{
		return;
	}
	_isEnabled.store(true, std::memory_order_release);
	g_profilingEnabled = 1;
}

void ProfileWriter::Disable()
{
	g_profilingEnabled = 0;
	_isEnabled.store(false, std::memory_order_release);
}

bool ProfileWriter::AddFunctionInfo(FunctionID funcId)
{
	FunctionInfo* info = _api->CreateFunctionInfo(funcId, _filter);
	if (info == nullptr)
	{
		// Excluded by filter or metadata unavailable -> do not hook this function
		return false;
	}

	AcquireSRWLockExclusive(&_funcInfosLock);
	auto result = _funcInfos.emplace(info->_id, info);
	ReleaseSRWLockExclusive(&_funcInfosLock);

	if (!result.second)
	{
		delete info;
	}

	return true;
}

ProfileWriter::ThreadContext* ProfileWriter::GetOrCreateThreadContext()
{
	if (_isShuttingDown.load(std::memory_order_acquire))
	{
		return nullptr;
	}

	ThreadID tid = _api->GetThreadId();
	if (tid == 0)
	{
		tid = static_cast<ThreadID>(::GetCurrentThreadId());
	}

	auto* ctx = new ThreadContext();
	ctx->threadId = static_cast<uint64_t>(tid);
	ctx->currentChunk = AcquireChunk(ctx->threadId);

	{
		std::lock_guard<std::mutex> lock(_contextsMutex);
		_activeContexts[ctx->threadId] = ctx;
		_allContexts.push_back(ctx);
	}

	t_threadContext = ctx;
	return ctx;
}

ProfileWriter::EventChunk* ProfileWriter::AcquireChunk(uint64_t threadId)
{
	EventChunk* chunk = nullptr;

	{
		std::unique_lock<std::mutex> lock(_queueMutex);
		if (!_freePool.empty())
		{
			chunk = _freePool.back();
			_freePool.pop_back();
		}
		else
		{
			// Never block a live thread just because other threads hold partial chunks.
			// Backpressure is enforced on _pendingQueue in SubmitChunk instead.
			lock.unlock();
			chunk = new EventChunk();
		}
	}

	chunk->header.threadId = threadId;
	chunk->header.eventCount = 0;
	chunk->header.reserved = 0;
	return chunk;
}

void ProfileWriter::SubmitChunk(EventChunk* chunk)
{
	if (chunk == nullptr)
	{
		return;
	}

	{
		std::unique_lock<std::mutex> lock(_queueMutex);
		// Backpressure only if disk writer has >= MAX_PENDING_CHUNKS queued;
		// guaranteed deadlock-free because writer thread is actively draining _pendingQueue.
		if (_pendingQueue.size() >= MAX_PENDING_CHUNKS && !_stopWriter)
		{
			_freeCv.wait(lock, [this]() { return _pendingQueue.size() < MAX_PENDING_CHUNKS || _stopWriter; });
		}
		_pendingQueue.push_back(chunk);
	}
	_pendingCv.notify_one();
}

void ProfileWriter::SubmitFullChunk(ThreadContext* ctx)
{
	_inFlightSubmits.fetch_add(1, std::memory_order_acq_rel);
	EventChunk* fullChunk = ctx->currentChunk;
	ctx->currentChunk = nullptr;
	SubmitChunk(fullChunk);
	_inFlightSubmits.fetch_sub(1, std::memory_order_acq_rel);

	if (!_isShuttingDown.load(std::memory_order_acquire))
	{
		ctx->currentChunk = AcquireChunk(ctx->threadId);
	}
}

__forceinline void ProfileWriter::RecordEvent(EventToken token, FunctionID funcId)
{
	if (!_isEnabled.load(std::memory_order_relaxed))
	{
		return;
	}

	auto* ctx = static_cast<ThreadContext*>(t_threadContext);
	if (ctx == nullptr)
	{
		ctx = GetOrCreateThreadContext();
		if (ctx == nullptr)
		{
			return;
		}
	}

	EventChunk* chunk = ctx->currentChunk;
	if (chunk == nullptr)
	{
		if (_isShuttingDown.load(std::memory_order_acquire))
		{
			return;
		}
		chunk = AcquireChunk(ctx->threadId);
		if (chunk == nullptr)
		{
			return;
		}
		ctx->currentChunk = chunk;
	}

	const uint32_t idx = chunk->header.eventCount;
	chunk->events[idx].token = static_cast<uint8_t>(token);
	chunk->events[idx].functionId = static_cast<uint64_t>(funcId);
	const uint32_t nextIdx = idx + 1;
	chunk->header.eventCount = nextIdx;

	if (nextIdx >= CHUNK_CAPACITY)
	{
		SubmitFullChunk(ctx);
	}
}

void ProfileWriter::OnEnter(FunctionID funcId)
{
	RecordEvent(TokenEnter, funcId);
}

void ProfileWriter::OnLeave(FunctionID funcId)
{
	RecordEvent(TokenLeave, funcId);
}

void ProfileWriter::OnTailCall(FunctionID funcId)
{
	RecordEvent(TokenTailCall, funcId);
}

void ProfileWriter::OnThreadCreated(ThreadID /*tid*/)
{
	// No chunk emitted until a thread actually executes a hooked method.
	// Prevents chunk churn when hundreds of idle/filtered threads spawn.
}

void ProfileWriter::OnThreadDestroyed(ThreadID tid)
{
	if (_isShuttingDown.load(std::memory_order_acquire))
	{
		return;
	}

	const uint64_t threadId = static_cast<uint64_t>(tid);
	EventChunk* chunkToFlush = nullptr;
	bool hadContext = false;

	{
		std::lock_guard<std::mutex> lock(_contextsMutex);
		auto it = _activeContexts.find(threadId);
		if (it != _activeContexts.end())
		{
			hadContext = true;
			ThreadContext* ctx = it->second;
			chunkToFlush = ctx->currentChunk;
			ctx->currentChunk = nullptr;
			_activeContexts.erase(it);
		}
	}

	if (!hadContext)
	{
		// Thread never recorded any hooked events -> nothing to flush or close.
		return;
	}

	if (chunkToFlush != nullptr)
	{
		// Append TokenDestroyThread at the end of this thread's final chunk
		// (+1 extra slot guarantees space even if count == CHUNK_CAPACITY)
		const uint32_t idx = chunkToFlush->header.eventCount;
		chunkToFlush->events[idx].token = static_cast<uint8_t>(TokenDestroyThread);
		chunkToFlush->events[idx].functionId = 0;
		chunkToFlush->header.eventCount = idx + 1;
		SubmitChunk(chunkToFlush);
	}
	else if (_isEnabled.load(std::memory_order_relaxed))
	{
		EventChunk* chunk = AcquireChunk(threadId);
		if (chunk != nullptr)
		{
			chunk->events[0].token = static_cast<uint8_t>(TokenDestroyThread);
			chunk->events[0].functionId = 0;
			chunk->header.eventCount = 1;
			SubmitChunk(chunk);
		}
	}
}

bool ProfileWriter::WriteAllBytes(HANDLE fileHandle, const void* data, DWORD size)
{
	const auto* ptr = static_cast<const uint8_t*>(data);
	DWORD remaining = size;

	while (remaining > 0)
	{
		DWORD written = 0;
		if (!::WriteFile(fileHandle, ptr, remaining, &written, nullptr) || written == 0)
		{
			return false;
		}
		ptr += written;
		remaining -= written;
	}

	return true;
}

void ProfileWriter::WriterThreadLoop()
{
	std::vector<EventChunk*> batch;
	batch.reserve(32);

	while (true)
	{
		{
			std::unique_lock<std::mutex> lock(_queueMutex);
			_pendingCv.wait(lock, [this]() { return !_pendingQueue.empty() || _stopWriter; });
			if (_pendingQueue.empty() && _stopWriter)
			{
				break;
			}
			batch.swap(_pendingQueue);
		}

		for (EventChunk* chunk : batch)
		{
			if (chunk->header.eventCount > 0 && _fileHandle != INVALID_HANDLE_VALUE)
			{
				const DWORD bytesToWrite = static_cast<DWORD>(
					sizeof(ProfileChunkHeader) +
					static_cast<size_t>(chunk->header.eventCount) * sizeof(ProfileEventRecord));
				WriteAllBytes(_fileHandle, chunk, bytesToWrite);
			}
		}

		{
			std::lock_guard<std::mutex> lock(_queueMutex);
			for (EventChunk* chunk : batch)
			{
				if (_freePool.size() < MAX_FREE_POOL)
				{
					chunk->header.eventCount = 0;
					_freePool.push_back(chunk);
				}
				else
				{
					delete chunk;
				}
			}
		}
		_freeCv.notify_all();
		batch.clear();
	}
}

void ProfileWriter::FlushAndStop()
{
	bool expected = false;
	if (!_isShuttingDown.compare_exchange_strong(expected, true, std::memory_order_acq_rel))
	{
		return;
	}

	Disable();

	// Wait for any thread currently inside SubmitFullChunk plus brief grace period for hotpath store
	while (_inFlightSubmits.load(std::memory_order_acquire) > 0)
	{
		::SwitchToThread();
	}
	::Sleep(5);

	// Drain all remaining partial thread chunks
	std::vector<EventChunk*> remainingChunks;
	{
		std::lock_guard<std::mutex> lock(_contextsMutex);
		for (auto& kv : _activeContexts)
		{
			ThreadContext* ctx = kv.second;
			if (ctx->currentChunk != nullptr)
			{
				if (ctx->currentChunk->header.eventCount > 0)
				{
					remainingChunks.push_back(ctx->currentChunk);
				}
				else
				{
					std::lock_guard<std::mutex> qlock(_queueMutex);
					_freePool.push_back(ctx->currentChunk);
				}
				ctx->currentChunk = nullptr;
			}
		}
		_activeContexts.clear();
	}

	{
		std::lock_guard<std::mutex> lock(_queueMutex);
		for (auto* chunk : remainingChunks)
		{
			_pendingQueue.push_back(chunk);
		}
		_stopWriter = true;
	}
	_pendingCv.notify_all();
	_freeCv.notify_all();

	if (_writerThread.joinable())
	{
		_writerThread.join();
	}

	if (_fileHandle != INVALID_HANDLE_VALUE)
	{
		::CloseHandle(_fileHandle);
		_fileHandle = INVALID_HANDLE_VALUE;
	}
}

void ProfileWriter::Release()
{
	FlushAndStop();

	{
		std::lock_guard<std::mutex> lock(_queueMutex);
		for (auto* chunk : _pendingQueue)
		{
			delete chunk;
		}
		_pendingQueue.clear();
		for (auto* chunk : _freePool)
		{
			delete chunk;
		}
		_freePool.clear();
	}

	AcquireSRWLockExclusive(&_funcInfosLock);
	for (auto& kv : _funcInfos)
	{
		delete kv.second;
	}
	_funcInfos.clear();
	ReleaseSRWLockExclusive(&_funcInfosLock);
}

void ProfileWriter::WriteIndexFile(CppEssentials::TextFileWriter& writer)
{
	// Batch index output into ~64K-char blocks to avoid 100k+ individual WriteFile syscalls
	std::wstring buffer;
	buffer.reserve(65536);

	AcquireSRWLockShared(&_funcInfosLock);
	bool first = true;
	for (const auto& kv : _funcInfos)
	{
		const FunctionInfo* func = kv.second;
		if (!first)
		{
			buffer.append(L"\r\n");
		}
		first = false;

		buffer.append(std::to_wstring(func->_id));
		buffer.push_back(L'\t');
		buffer.append(func->GetFullName());
		buffer.push_back(L'\t');
		buffer.push_back(func->IsPublic() ? L'+' : L'-');

		if (buffer.size() >= 60000)
		{
			writer.WriteString(buffer);
			buffer.clear();
		}
	}
	ReleaseSRWLockShared(&_funcInfosLock);

	if (!buffer.empty())
	{
		writer.WriteString(buffer);
	}
}
