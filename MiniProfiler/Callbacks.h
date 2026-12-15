#pragma once
#include <cstdint>
#include <corhlpr.h>
#include <corprof.h>
#include "ProfileWriter.h"

extern ProfileWriter* _callTrace;

// Fast-path flag checked directly by assembly hooks before saving registers
extern "C" volatile uint8_t g_profilingEnabled;

// Callbacks for x86 and x64 code (FunctionEnter3 / FunctionLeave3 / FunctionTailcall3)
// Extern C is needed for x64 MASM target(!)
extern "C" void __stdcall OnEnter(FunctionIDOrClientID functionIDOrClientID);
extern "C" void __stdcall OnLeave(FunctionIDOrClientID functionIDOrClientID);
extern "C" void __stdcall OnTailCall(FunctionIDOrClientID functionIDOrClientID);
