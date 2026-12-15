#include "pch.h"
#include "ProfilerApi.h"
#include "Common/FilePath.h"
#include <string>

void ProfilerApi::Release()
{
	if (_corProfilerInfo != nullptr)
	{
		_corProfilerInfo->Release();
		_corProfilerInfo = nullptr;
	}
}

ProfilerApi::ProfilerApi(ICorProfilerInfo8* profilerInfo) : _corProfilerInfo(profilerInfo)
{
}

ProfilerApi::ModuleCacheEntry ProfilerApi::GetOrCacheModule(ModuleID moduleId, const FunctionFilter* filter)
{
	// Fast path: shared read lock
	AcquireSRWLockShared(&_moduleCacheLock);
	auto it = _moduleCache.find(moduleId);
	if (it != _moduleCache.end())
	{
		ModuleCacheEntry entry = it->second;
		ReleaseSRWLockShared(&_moduleCacheLock);
		return entry;
	}
	ReleaseSRWLockShared(&_moduleCacheLock);

	// Slow path: query CLR once per module
	wchar_t rawPath[1024] = {};
	ULONG actualChars = 0;
	const ULONG bufChars = static_cast<ULONG>(sizeof(rawPath) / sizeof(wchar_t));
	HRESULT hr = _corProfilerInfo->GetModuleInfo(moduleId, nullptr, bufChars, &actualChars, rawPath, nullptr);

	ModuleCacheEntry entry;
	if (SUCCEEDED(hr) && rawPath[0] != L'\0')
	{
		auto parts = CppEssentials::FilePath::Split(rawPath);
		entry.moduleName = std::move(parts._name);
	}
	else
	{
		entry.moduleName = L"unknown";
	}

	if (filter != nullptr && filter->HasRules())
	{
		entry.isGuaranteedExcluded = filter->IsModuleGuaranteedExcluded(entry.moduleName + L"!");
	}

	AcquireSRWLockExclusive(&_moduleCacheLock);
	auto inserted = _moduleCache.emplace(moduleId, entry);
	ModuleCacheEntry result = inserted.first->second;
	ReleaseSRWLockExclusive(&_moduleCacheLock);

	return result;
}

FunctionInfo* ProfilerApi::CreateFunctionInfo(FunctionID funcId)
{
	return CreateFunctionInfo(funcId, nullptr);
}

FunctionInfo* ProfilerApi::CreateFunctionInfo(FunctionID funcId, const FunctionFilter* filter)
{
	ClassID classId = 0;
	ModuleID moduleId = 0;
	mdToken functionToken = mdTokenNil;

	HRESULT hr = _corProfilerInfo->GetFunctionInfo(funcId, &classId, &moduleId, &functionToken);
	if (FAILED(hr) || moduleId == 0)
	{
		return nullptr;
	}

	const ModuleCacheEntry modEntry = GetOrCacheModule(moduleId, filter);
	if (modEntry.isGuaranteedExcluded)
	{
		// Entire module is excluded (e.g., System.*, mscorlib.*, PresentationCore.*)
		// Skip all expensive metadata COM calls.
		return nullptr;
	}

	IMetaDataImport* pMDImport = nullptr;
	hr = _corProfilerInfo->GetTokenAndMetaDataFromFunction(
		funcId,
		IID_IMetaDataImport,
		reinterpret_cast<IUnknown**>(&pMDImport),
		&functionToken);

	if (FAILED(hr) || pMDImport == nullptr)
	{
		return nullptr;
	}

	wchar_t funcName[1024] = {};
	wchar_t typeName[1024] = {};
	mdTypeDef classToken = mdTypeDefNil;
	DWORD attributes = 0;

	const ULONG funcChars = static_cast<ULONG>(sizeof(funcName) / sizeof(wchar_t));
	hr = pMDImport->GetMethodProps(
		functionToken,
		&classToken,
		funcName,
		funcChars,
		nullptr,
		&attributes,
		nullptr,
		nullptr,
		nullptr,
		nullptr);

	if (SUCCEEDED(hr) && classToken != mdTypeDefNil)
	{
		const ULONG typeChars = static_cast<ULONG>(sizeof(typeName) / sizeof(wchar_t));
		pMDImport->GetTypeDefProps(classToken, typeName, typeChars, nullptr, nullptr, nullptr);
	}

	// Properly release COM metadata interface (fixes leak in original code)
	pMDImport->Release();

	if (FAILED(hr))
	{
		return nullptr;
	}

	if (filter != nullptr && filter->HasRules())
	{
		std::wstring fullName;
		fullName.reserve(modEntry.moduleName.size() + 1 + wcslen(typeName) + 1 + wcslen(funcName));
		fullName.append(modEntry.moduleName);
		fullName.push_back(L'!');
		fullName.append(typeName);
		fullName.push_back(L'.');
		fullName.append(funcName);

		if (filter->IsFiltered(fullName))
		{
			return nullptr;
		}
	}

	return new FunctionInfo(funcId, modEntry.moduleName, typeName, funcName, attributes);
}

ThreadID ProfilerApi::GetThreadId()
{
	ThreadID id = 0;
	_corProfilerInfo->GetCurrentThreadID(&id);
	return id;
}

std::wstring ProfilerApi::GetModuleName(FunctionID functionId)
{
	ClassID classId = 0;
	ModuleID moduleId = 0;
	mdToken functionToken = mdTokenNil;
	HRESULT hr = _corProfilerInfo->GetFunctionInfo(functionId, &classId, &moduleId, &functionToken);
	if (FAILED(hr) || moduleId == 0)
	{
		return L"";
	}

	wchar_t name[1024] = {};
	const ULONG numChars = static_cast<ULONG>(sizeof(name) / sizeof(wchar_t));
	_corProfilerInfo->GetModuleInfo(moduleId, nullptr, numChars, nullptr, name, nullptr);
	return std::wstring(name);
}

std::wstring FunctionInfo::ToString() const
{
	return GetFullName();
}
