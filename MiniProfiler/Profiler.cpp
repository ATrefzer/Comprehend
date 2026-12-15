#include "pch.h"
#include "Profiler.h"
#include <corhlpr.h>
#include <corprof.h>
#include <string>
#include <unordered_map>
#include "Common/TextFileWriter.h"
#include "ProfilerApi.h"
#include "ProfileWriter.h"
#include "Common/Encodings.h"
#include "Common/Environment.h"
#include "Common/FilePath.h"
#include "Callbacks.h"

// http://www.blong.com/conferences/dcon2003/internals/profiling.htm

// https://github.com/microsoft/clr-samples/blob/master/ProfilingAPI/ELTProfiler/CorProfiler.cpp

// https://github.com/maybattle/Profiler1/blob/master/Profiler1/Profiler.cpp

// https://github.com/OpenCover/opencover/blob/master/main/OpenCover.Profiler/CodeCoverage_ProfilerInfo.cpp

// http://read.pudn.com/downloads64/sourcecode/windows/system/228104/leave_x86.cpp__.htm


UINT_PTR __stdcall FunctionIDMapperFunc(FunctionID funcId, void* clientData, BOOL* pbHookFunction)
{
	// Called once per FunctionID during JIT/loading.
	// If the function is excluded by the filter, setting *pbHookFunction = FALSE
	// prevents the JIT from emitting any Enter/Leave/TailCall hooks at all.
	const bool shouldHook = _callTrace->AddFunctionInfo(funcId);
	if (pbHookFunction != nullptr)
	{
		*pbHookFunction = shouldHook ? TRUE : FALSE;
	}
	return funcId;
}


#ifndef _WIN64

void __stdcall EnterNakedFunc(FunctionIDOrClientID functionIDOrClientID);
void __stdcall LeaveNakedFunc(FunctionIDOrClientID functionIDOrClientID);
void __stdcall TailCallNakedFunc(FunctionIDOrClientID functionIDOrClientID);

#else

// defined in assembly module Hooks_x64.asm
extern "C" void EnterNakedFunc(FunctionIDOrClientID functionIDOrClientID);
extern "C" void LeaveNakedFunc(FunctionIDOrClientID functionIDOrClientID);
extern "C" void TailCallNakedFunc(FunctionIDOrClientID functionIDOrClientID);

#endif

static std::wstring TryGetEnvVar(const wchar_t* name)
{
	wchar_t buffer[4096] = {};
	const DWORD len = ::GetEnvironmentVariableW(name, buffer, static_cast<DWORD>(sizeof(buffer) / sizeof(wchar_t)));
	if (len == 0 || len >= sizeof(buffer) / sizeof(wchar_t))
	{
		return L"";
	}
	return std::wstring(buffer, len);
}


BOOL IsSignaled(HANDLE hEvent)
{
	BOOL bSignaled = FALSE;
	DWORD dwResult = WaitForSingleObject(hEvent, 0);
	if (dwResult == WAIT_OBJECT_0)
	{
		bSignaled = TRUE;
	}

	return bSignaled;
}

void Profiler::UpdateEnableState()
{
	// Update tracking state			
	::OutputDebugString(L"\nUpdating tracking state");
	if (IsSignaled(_recordingState))
	{
		OutputDebugString(L"\nEnabled");
		_callTrace->Enable();
	}
	else
	{
		OutputDebugString(L"\nDisabled");
		_callTrace->Disable();
	}
}

void Profiler::ControllingThread()
{
	while (true)
	{
		HANDLE events[2];
		events[0] = _stop;
		events[1] = _recordingStateChanged;
		const auto result = WaitForMultipleObjects(2, events, FALSE, INFINITE);

		if (result == WAIT_OBJECT_0)
		{
			// Shutdown was called

			::OutputDebugString(L"\nTerminating controlling thread.");
			return;
		}

		UpdateEnableState();
	}
}

Profiler::Profiler() : _referenceCounter(0)
{
	_api = nullptr;
	_recordingStateChanged = nullptr;
	_recordingState = nullptr;
	_stop = nullptr;
}

Profiler::~Profiler()
{
	if (_stop != nullptr)
	{
		CloseHandle(_stop);
	}
	if (_recordingStateChanged != nullptr)
	{
		CloseHandle(_recordingStateChanged);
	}
	if (_recordingState != nullptr)
	{
		CloseHandle(_recordingState);
	}
}

wstring g_module;

HRESULT STDMETHODCALLTYPE Profiler::Initialize(IUnknown* pICorProfilerInfo)
{
	// Optional named events created by Launcher for live enable/disable control.
	// If absent (e.g. standalone CLI profiling), profiling starts enabled immediately.
	_recordingStateChanged = ::OpenEvent(SYNCHRONIZE, FALSE, L"MiniProfiler_RecordingStateChanged_Event");
	_recordingState = ::OpenEvent(SYNCHRONIZE, FALSE, L"MiniProfiler_RecordingState_Event");

	const bool hasControllerEvents = (_recordingStateChanged != nullptr && _recordingState != nullptr);
	if (hasControllerEvents)
	{
		_stop = ::CreateEvent(nullptr, TRUE, FALSE, nullptr);
		if (_stop == nullptr)
		{
			OutputDebugString(L"Event setup failed");
			return E_FAIL;
		}
	}

	// Disable profiling for child sub-processes (.NET Framework and CoreCLR)
	::SetEnvironmentVariableW(L"COR_ENABLE_PROFILING", L"0");
	::SetEnvironmentVariableW(L"CORECLR_ENABLE_PROFILING", L"0");

	/// Passed in from CLR when Initialize is called
	ICorProfilerInfo8* corProfilerInfo = nullptr;

	HRESULT result = pICorProfilerInfo->QueryInterface(__uuidof(ICorProfilerInfo8),
	                                                   reinterpret_cast<void**>(&corProfilerInfo));

	if (FAILED(result))
	{
		return E_FAIL;
	}

	_module = CppEssentials::Environment::GetModuleName();
	_outputDirectory = TryGetEnvVar(L"MINI_PROFILER_OUT_DIR");
	if (_outputDirectory.empty())
	{
		corProfilerInfo->Release();
		return E_FAIL;
	}

	// Load optional JIT pre-filter rules (same format as filters.txt)
	const std::wstring filterFile = TryGetEnvVar(L"MINI_PROFILER_FILTER_FILE");
	if (!filterFile.empty())
	{
		_filter.LoadFromFile(filterFile);
	}

	// Only monitor Enter/Leave and Thread lifecycle (no COR_PRF_ENABLE_FRAME_INFO overhead!)
	DWORD eventMask = COR_PRF_MONITOR_ENTERLEAVE | COR_PRF_MONITOR_THREADS;

	_api = new ProfilerApi(corProfilerInfo);

	auto path = CppEssentials::FilePath::Combine(_outputDirectory, _module + L".profile");

	_callTrace = new ProfileWriter(_api, path, &_filter);

	if (hasControllerEvents)
	{
		UpdateEnableState();
	}
	else
	{
		_callTrace->Enable();
	}

	corProfilerInfo->SetFunctionIDMapper2(FunctionIDMapperFunc, nullptr);

	auto hr = corProfilerInfo->SetEventMask(eventMask);
	if (hr != S_OK)
	{
		printf("ERROR: Profiler SetEventMask failed (HRESULT: %d)", hr);
	}

	hr = corProfilerInfo->SetEnterLeaveFunctionHooks3(EnterNakedFunc, LeaveNakedFunc, TailCallNakedFunc);

	if (hr != S_OK)
	{
		printf("ERROR: Profiler SetEnterLeaveFunctionHooks3 failed (HRESULT: %d)", hr);
	}

	if (hasControllerEvents)
	{
		// Run controlling thread to detect start/stop events
		_controller = std::thread(&Profiler::ControllingThread, this);
	}

	return S_OK;
}


HRESULT STDMETHODCALLTYPE Profiler::Shutdown()
{
	::OutputDebugString(L"\nProfiler::Shutdown");

	if (_stop != nullptr)
	{
		::OutputDebugString(L"\nStopping controlling thread.");
		SetEvent(_stop);
	}
	if (_controller.joinable())
	{
		_controller.join();
	}
	::OutputDebugString(L"\nControlling thread stopped!");

	if (_callTrace != nullptr)
	{
		// Disable recording, flush all thread-local buffers, and join the writer thread
		_callTrace->FlushAndStop();
	}

	WriteIndexFile();

	if (_callTrace != nullptr)
	{
		_callTrace->Release();
	}

	if (_api != nullptr)
	{
		_api->Release();
		delete _api;
		_api = nullptr;
	}

	if (TryGetEnvVar(L"MINI_PROFILER_NO_POPUP") != L"1")
	{
		::MessageBox(nullptr, L"Shutdown done!", L"", 0);
	}
	::OutputDebugString(L"\nShutdown done");

	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::AppDomainCreationStarted(AppDomainID appDomainId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::AppDomainCreationFinished(AppDomainID appDomainId, HRESULT hrStatus)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::AppDomainShutdownStarted(AppDomainID appDomainId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::AppDomainShutdownFinished(AppDomainID appDomainId, HRESULT hrStatus)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::AssemblyLoadStarted(AssemblyID assemblyId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::AssemblyLoadFinished(AssemblyID assemblyId, HRESULT hrStatus)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::AssemblyUnloadStarted(AssemblyID assemblyId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::AssemblyUnloadFinished(AssemblyID assemblyId, HRESULT hrStatus)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ModuleLoadStarted(ModuleID moduleId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ModuleLoadFinished(ModuleID moduleId, HRESULT hrStatus)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ModuleUnloadStarted(ModuleID moduleId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ModuleUnloadFinished(ModuleID moduleId, HRESULT hrStatus)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ModuleAttachedToAssembly(ModuleID moduleId, AssemblyID AssemblyId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ClassLoadStarted(ClassID classId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ClassLoadFinished(ClassID classId, HRESULT hrStatus)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ClassUnloadStarted(ClassID classId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ClassUnloadFinished(ClassID classId, HRESULT hrStatus)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::FunctionUnloadStarted(FunctionID functionId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::JITCompilationStarted(FunctionID functionId, BOOL fIsSafeToBlock)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::JITCompilationFinished(FunctionID functionId, HRESULT hrStatus, BOOL fIsSafeToBlock)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::JITCachedFunctionSearchStarted(FunctionID functionId, BOOL* pbUseCachedFunction)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::JITCachedFunctionSearchFinished(FunctionID functionId, COR_PRF_JIT_CACHE result)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::JITFunctionPitched(FunctionID functionId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::JITInlining(FunctionID callerId, FunctionID calleeId, BOOL* pfShouldInline)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ThreadCreated(ThreadID threadId)
{
	_callTrace->OnThreadCreated(threadId);
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ThreadDestroyed(ThreadID threadId)
{
	_callTrace->OnThreadDestroyed(threadId);
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ThreadAssignedToOSThread(ThreadID managedThreadId, DWORD osThreadId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RemotingClientInvocationStarted()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RemotingClientSendingMessage(GUID* pCookie, BOOL fIsAsync)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RemotingClientReceivingReply(GUID* pCookie, BOOL fIsAsync)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RemotingClientInvocationFinished()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RemotingServerReceivingMessage(GUID* pCookie, BOOL fIsAsync)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RemotingServerInvocationStarted()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RemotingServerInvocationReturned()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RemotingServerSendingReply(GUID* pCookie, BOOL fIsAsync)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::UnmanagedToManagedTransition(FunctionID functionId,
                                                                 COR_PRF_TRANSITION_REASON reason)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ManagedToUnmanagedTransition(FunctionID functionId,
                                                                 COR_PRF_TRANSITION_REASON reason)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RuntimeSuspendStarted(COR_PRF_SUSPEND_REASON suspendReason)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RuntimeSuspendFinished()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RuntimeSuspendAborted()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RuntimeResumeStarted()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RuntimeResumeFinished()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RuntimeThreadSuspended(ThreadID threadId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RuntimeThreadResumed(ThreadID threadId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::MovedReferences(ULONG cMovedObjectIDRanges, ObjectID oldObjectIDRangeStart[],
                                                    ObjectID newObjectIDRangeStart[], ULONG cObjectIDRangeLength[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ObjectAllocated(ObjectID objectId, ClassID classId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ObjectsAllocatedByClass(ULONG cClassCount, ClassID classIds[], ULONG cObjects[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ObjectReferences(ObjectID objectId, ClassID classId, ULONG cObjectRefs,
                                                     ObjectID objectRefIds[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RootReferences(ULONG cRootRefs, ObjectID rootRefIds[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionThrown(ObjectID thrownObjectId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionSearchFunctionEnter(FunctionID functionId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionSearchFunctionLeave()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionSearchFilterEnter(FunctionID functionId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionSearchFilterLeave()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionSearchCatcherFound(FunctionID functionId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionOSHandlerEnter(UINT_PTR __unused)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionOSHandlerLeave(UINT_PTR __unused)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionUnwindFunctionEnter(FunctionID functionId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionUnwindFunctionLeave()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionUnwindFinallyEnter(FunctionID functionId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionUnwindFinallyLeave()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionCatcherEnter(FunctionID functionId, ObjectID objectId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionCatcherLeave()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::COMClassicVTableCreated(ClassID wrappedClassId, REFGUID implementedIID,
                                                            void* pVTable, ULONG cSlots)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::COMClassicVTableDestroyed(ClassID wrappedClassId, REFGUID implementedIID,
                                                              void* pVTable)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionCLRCatcherFound()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ExceptionCLRCatcherExecute()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ThreadNameChanged(ThreadID threadId, ULONG cchName, WCHAR name[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::GarbageCollectionStarted(int cGenerations, BOOL generationCollected[],
                                                             COR_PRF_GC_REASON reason)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::SurvivingReferences(ULONG cSurvivingObjectIDRanges, ObjectID objectIDRangeStart[],
                                                        ULONG cObjectIDRangeLength[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::GarbageCollectionFinished()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::FinalizeableObjectQueued(DWORD finalizerFlags, ObjectID objectID)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::RootReferences2(ULONG cRootRefs, ObjectID rootRefIds[],
                                                    COR_PRF_GC_ROOT_KIND rootKinds[], COR_PRF_GC_ROOT_FLAGS rootFlags[],
                                                    UINT_PTR rootIds[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::HandleCreated(GCHandleID handleId, ObjectID initialObjectId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::HandleDestroyed(GCHandleID handleId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::InitializeForAttach(IUnknown* pCorProfilerInfoUnk, void* pvClientData,
                                                        UINT cbClientData)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ProfilerAttachComplete()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ProfilerDetachSucceeded()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ReJITCompilationStarted(FunctionID functionId, ReJITID rejitId, BOOL fIsSafeToBlock)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::GetReJITParameters(ModuleID moduleId, mdMethodDef methodId,
                                                       ICorProfilerFunctionControl* pFunctionControl)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ReJITCompilationFinished(FunctionID functionId, ReJITID rejitId, HRESULT hrStatus,
                                                             BOOL fIsSafeToBlock)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ReJITError(ModuleID moduleId, mdMethodDef methodId, FunctionID functionId,
                                               HRESULT hrStatus)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::MovedReferences2(ULONG cMovedObjectIDRanges, ObjectID oldObjectIDRangeStart[],
                                                     ObjectID newObjectIDRangeStart[], SIZE_T cObjectIDRangeLength[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::SurvivingReferences2(ULONG cSurvivingObjectIDRanges, ObjectID objectIDRangeStart[],
                                                         SIZE_T cObjectIDRangeLength[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ConditionalWeakTableElementReferences(
	ULONG cRootRefs, ObjectID keyRefIds[], ObjectID valueRefIds[], GCHandleID rootIds[])
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::GetAssemblyReferences(const WCHAR* wszAssemblyPath,
                                                          ICorProfilerAssemblyReferenceProvider* pAsmRefProvider)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::ModuleInMemorySymbolsUpdated(ModuleID moduleId)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::DynamicMethodJITCompilationStarted(FunctionID functionId, BOOL fIsSafeToBlock,
                                                                       LPCBYTE ilHeader, ULONG cbILHeader)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE Profiler::DynamicMethodJITCompilationFinished(FunctionID functionId, HRESULT hrStatus,
                                                                        BOOL fIsSafeToBlock)
{
	return S_OK;
}


HRESULT Profiler::QueryInterface(const IID& riid, void** ppvObject)
{
	if (riid == __uuidof(ICorProfilerCallback8) ||
		riid == __uuidof(ICorProfilerCallback7) ||
		riid == __uuidof(ICorProfilerCallback6) ||
		riid == __uuidof(ICorProfilerCallback5) ||
		riid == __uuidof(ICorProfilerCallback4) ||
		riid == __uuidof(ICorProfilerCallback3) ||
		riid == __uuidof(ICorProfilerCallback2) ||
		riid == __uuidof(ICorProfilerCallback) ||
		riid == IID_IUnknown)
	{
		*ppvObject = this;
		this->AddRef();
		return S_OK;
	}

	*ppvObject = nullptr;
	return E_NOINTERFACE;
}

ULONG Profiler::AddRef()
{
	return ::InterlockedIncrement(&_referenceCounter);
}

ULONG Profiler::Release()
{
	auto newValue = ::InterlockedDecrement(&_referenceCounter);

	if (newValue == 0)
	{
		delete this;
	}

	return newValue;
}


void Profiler::WriteIndexFile()
{
	CppEssentials::TextFileWriter writer;
	const auto indexFile = CppEssentials::FilePath::Combine(_outputDirectory, _module + L".index");
	writer.Open(indexFile, CppEssentials::FileOpenMode::CreateNew, CppEssentials::UTF16LittleEndianEncoder());
	_callTrace->WriteIndexFile(writer);
	writer.Close();

	::OutputDebugString(L"\nIndex written");
}
