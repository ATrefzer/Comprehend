#include "Callbacks.h"
#include "ProfileWriter.h"

ProfileWriter* _callTrace = nullptr;
extern "C" volatile uint8_t g_profilingEnabled = 0;

// Note: Naked function call needs __stdcall!
void __stdcall OnEnter(FunctionIDOrClientID functionIDOrClientID)
{
	if (_callTrace != nullptr)
	{
		_callTrace->OnEnter(functionIDOrClientID.functionID);
	}
}

void __stdcall OnLeave(FunctionIDOrClientID functionIDOrClientID)
{
	if (_callTrace != nullptr)
	{
		_callTrace->OnLeave(functionIDOrClientID.functionID);
	}
}

void __stdcall OnTailCall(FunctionIDOrClientID functionIDOrClientID)
{
	if (_callTrace != nullptr)
	{
		_callTrace->OnTailCall(functionIDOrClientID.functionID);
	}
}
