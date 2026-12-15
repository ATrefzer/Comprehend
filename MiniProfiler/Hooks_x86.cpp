#include <corhlpr.h>
#include <corprof.h>

#include "Callbacks.h"

// Idea of saving the FP related parts are from here.
// http://read.pudn.com/downloads64/sourcecode/windows/system/228104/leave_x86.cpp__.htm

void __declspec(naked) __stdcall EnterNakedFunc(FunctionIDOrClientID functionIDOrClientID)
{
	__asm
	{
		cmp byte ptr [g_profilingEnabled], 0
		jne DoEnter
		ret SIZE functionIDOrClientID

	DoEnter:
		push ebp
		mov ebp, esp
		pushad

		fstsw ax
		and ax, 3800h
		cmp ax, 0
		jnz SaveFPReg
		push 0
		jmp NoSaveFPReg
	SaveFPReg:
		sub esp, 8
		fstp qword ptr[esp]
		push 1
	NoSaveFPReg:
	}

	OnEnter(functionIDOrClientID);

	__asm
	{
		cmp dword ptr[esp], 0
		jz NoRestoreFPRegs
	RestoreFPRegs:
		fld qword ptr[esp + 4]
		add esp, 12
		jmp RestoreFPRegsDone
	NoRestoreFPRegs:
		add esp, 4
	RestoreFPRegsDone:
		popad
		pop ebp
		ret SIZE functionIDOrClientID
	}
}

void __declspec(naked) __stdcall LeaveNakedFunc(FunctionIDOrClientID functionIDOrClientID)
{
	__asm
	{
		cmp byte ptr [g_profilingEnabled], 0
		jne DoLeave
		ret SIZE functionIDOrClientID

	DoLeave:
		push ebp
		mov ebp, esp
		pushad

		fstsw ax
		and ax, 3800h
		cmp ax, 0
		jnz SaveFPReg
		push 0
		jmp NoSaveFPReg
	SaveFPReg:
		sub esp, 8
		fstp qword ptr[esp]
		push 1
	NoSaveFPReg:
	}

	OnLeave(functionIDOrClientID);

	__asm
	{
		cmp dword ptr[esp], 0
		jz NoRestoreFPRegs
	RestoreFPRegs:
		fld qword ptr[esp + 4]
		add esp, 12
		jmp RestoreFPRegsDone
	NoRestoreFPRegs:
		add esp, 4
	RestoreFPRegsDone:
		popad
		pop ebp
		ret SIZE functionIDOrClientID
	}
}

void __declspec(naked) __stdcall TailCallNakedFunc(FunctionIDOrClientID functionIDOrClientID)
{
	__asm
	{
		cmp byte ptr [g_profilingEnabled], 0
		jne DoTailCall
		ret SIZE functionIDOrClientID

	DoTailCall:
		push ebp
		mov ebp, esp
		pushad

		fstsw ax
		and ax, 3800h
		cmp ax, 0
		jnz SaveFPReg
		push 0
		jmp NoSaveFPReg
	SaveFPReg:
		sub esp, 8
		fstp qword ptr[esp]
		push 1
	NoSaveFPReg:
	}

	OnTailCall(functionIDOrClientID);

	__asm
	{
		cmp dword ptr[esp], 0
		jz NoRestoreFPRegs
	RestoreFPRegs:
		fld qword ptr[esp + 4]
		add esp, 12
		jmp RestoreFPRegsDone
	NoRestoreFPRegs:
		add esp, 4
	RestoreFPRegsDone:
		popad
		pop ebp
		ret SIZE functionIDOrClientID
	}
}
