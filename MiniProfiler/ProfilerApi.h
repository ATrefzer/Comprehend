#pragma once

#include <string>
#include <unordered_map>
#include <corhlpr.h>
#include <corprof.h>
#include "FunctionFilter.h"

class FunctionInfo;

class IProfilerApi
{
public:
	virtual ~IProfilerApi() = default;
	virtual void Release() = 0;
	virtual FunctionInfo* CreateFunctionInfo(FunctionID funcId) = 0;
	virtual FunctionInfo* CreateFunctionInfo(FunctionID funcId, const FunctionFilter* filter)
	{
		return CreateFunctionInfo(funcId);
	}
	virtual ThreadID GetThreadId() = 0;
};

class FunctionInfo
{
public:
	FunctionID _id;
	std::wstring _moduleName;
	std::wstring _funcName;
	DWORD _attributes;
	std::wstring _typeName;
	std::wstring _fullName;

public:
	bool IsPublic() const
	{
		return (_attributes & 6) == 6; // See MethodAttributes in reflection
	}

	const std::wstring& GetFullName() const
	{
		return _fullName;
	}

	std::wstring ToString() const;

	FunctionInfo(FunctionID id, const std::wstring& moduleName, const std::wstring& typeName,
	             const std::wstring& funcName, DWORD attributes)
		: _id(id),
		  _moduleName(moduleName),
		  _funcName(funcName),
		  _attributes(attributes),
		  _typeName(typeName),
		  _fullName(moduleName + L"!" + typeName + L"." + funcName)
	{
	}
};

class ProfilerApi : public IProfilerApi
{
public:
	ICorProfilerInfo8* _corProfilerInfo;

	void Release() override;

	explicit ProfilerApi(ICorProfilerInfo8* profilerInfo);

	FunctionInfo* CreateFunctionInfo(FunctionID funcId) override;
	FunctionInfo* CreateFunctionInfo(FunctionID funcId, const FunctionFilter* filter) override;

	ThreadID GetThreadId() override;

	std::wstring GetModuleName(FunctionID functionId);

private:
	struct ModuleCacheEntry
	{
		std::wstring moduleName;
		bool isGuaranteedExcluded = false;
	};

	ModuleCacheEntry GetOrCacheModule(ModuleID moduleId, const FunctionFilter* filter);

	SRWLOCK _moduleCacheLock = SRWLOCK_INIT;
	std::unordered_map<ModuleID, ModuleCacheEntry> _moduleCache;
};
