
EXTERN OnEnter:PROC
EXTERN OnLeave:PROC
EXTERN OnTailCall:PROC
EXTERN g_profilingEnabled:BYTE

_text SEGMENT PARA 'CODE'

; ============================================================================
; EnterNakedFunc (FunctionEnter3)
; Fast-path checks g_profilingEnabled before touching stack or registers.
; Slow-path saves volatile GPRs (RAX, RCX, RDX, R8-R11) and XMM0-XMM5.
; ============================================================================

ALIGN 16
PUBLIC EnterNakedFunc
EnterNakedFunc PROC
    CMP BYTE PTR [g_profilingEnabled], 0
    JNE EnterSlowPath
    RET
EnterNakedFunc ENDP

ALIGN 16
EnterSlowPath PROC FRAME
    PUSH RAX
    .PUSHREG RAX
    PUSH RCX
    .PUSHREG RCX
    PUSH RDX
    .PUSHREG RDX
    PUSH R8
    .PUSHREG R8
    PUSH R9
    .PUSHREG R9
    PUSH R10
    .PUSHREG R10
    PUSH R11
    .PUSHREG R11

    SUB RSP, 80H
    .ALLOCSTACK 80H

    MOVAPS XMMWORD PTR [RSP+20H], XMM0
    .SAVEXMM128 XMM0, 20H
    MOVAPS XMMWORD PTR [RSP+30H], XMM1
    .SAVEXMM128 XMM1, 30H
    MOVAPS XMMWORD PTR [RSP+40H], XMM2
    .SAVEXMM128 XMM2, 40H
    MOVAPS XMMWORD PTR [RSP+50H], XMM3
    .SAVEXMM128 XMM3, 50H
    MOVAPS XMMWORD PTR [RSP+60H], XMM4
    .SAVEXMM128 XMM4, 60H
    MOVAPS XMMWORD PTR [RSP+70H], XMM5
    .SAVEXMM128 XMM5, 70H

    .ENDPROLOG

    CALL OnEnter

    MOVAPS XMM5, XMMWORD PTR [RSP+70H]
    MOVAPS XMM4, XMMWORD PTR [RSP+60H]
    MOVAPS XMM3, XMMWORD PTR [RSP+50H]
    MOVAPS XMM2, XMMWORD PTR [RSP+40H]
    MOVAPS XMM1, XMMWORD PTR [RSP+30H]
    MOVAPS XMM0, XMMWORD PTR [RSP+20H]

    ADD RSP, 80H

    POP R11
    POP R10
    POP R9
    POP R8
    POP RDX
    POP RCX
    POP RAX

    RET
EnterSlowPath ENDP

; ============================================================================
; LeaveNakedFunc (FunctionLeave3)
; ============================================================================

ALIGN 16
PUBLIC LeaveNakedFunc
LeaveNakedFunc PROC
    CMP BYTE PTR [g_profilingEnabled], 0
    JNE LeaveSlowPath
    RET
LeaveNakedFunc ENDP

ALIGN 16
LeaveSlowPath PROC FRAME
    PUSH RAX
    .PUSHREG RAX
    PUSH RCX
    .PUSHREG RCX
    PUSH RDX
    .PUSHREG RDX
    PUSH R8
    .PUSHREG R8
    PUSH R9
    .PUSHREG R9
    PUSH R10
    .PUSHREG R10
    PUSH R11
    .PUSHREG R11

    SUB RSP, 80H
    .ALLOCSTACK 80H

    MOVAPS XMMWORD PTR [RSP+20H], XMM0
    .SAVEXMM128 XMM0, 20H
    MOVAPS XMMWORD PTR [RSP+30H], XMM1
    .SAVEXMM128 XMM1, 30H
    MOVAPS XMMWORD PTR [RSP+40H], XMM2
    .SAVEXMM128 XMM2, 40H
    MOVAPS XMMWORD PTR [RSP+50H], XMM3
    .SAVEXMM128 XMM3, 50H
    MOVAPS XMMWORD PTR [RSP+60H], XMM4
    .SAVEXMM128 XMM4, 60H
    MOVAPS XMMWORD PTR [RSP+70H], XMM5
    .SAVEXMM128 XMM5, 70H

    .ENDPROLOG

    CALL OnLeave

    MOVAPS XMM5, XMMWORD PTR [RSP+70H]
    MOVAPS XMM4, XMMWORD PTR [RSP+60H]
    MOVAPS XMM3, XMMWORD PTR [RSP+50H]
    MOVAPS XMM2, XMMWORD PTR [RSP+40H]
    MOVAPS XMM1, XMMWORD PTR [RSP+30H]
    MOVAPS XMM0, XMMWORD PTR [RSP+20H]

    ADD RSP, 80H

    POP R11
    POP R10
    POP R9
    POP R8
    POP RDX
    POP RCX
    POP RAX

    RET
LeaveSlowPath ENDP

; ============================================================================
; TailCallNakedFunc (FunctionTailcall3)
; ============================================================================

ALIGN 16
PUBLIC TailCallNakedFunc
TailCallNakedFunc PROC
    CMP BYTE PTR [g_profilingEnabled], 0
    JNE TailCallSlowPath
    RET
TailCallNakedFunc ENDP

ALIGN 16
TailCallSlowPath PROC FRAME
    PUSH RAX
    .PUSHREG RAX
    PUSH RCX
    .PUSHREG RCX
    PUSH RDX
    .PUSHREG RDX
    PUSH R8
    .PUSHREG R8
    PUSH R9
    .PUSHREG R9
    PUSH R10
    .PUSHREG R10
    PUSH R11
    .PUSHREG R11

    SUB RSP, 80H
    .ALLOCSTACK 80H

    MOVAPS XMMWORD PTR [RSP+20H], XMM0
    .SAVEXMM128 XMM0, 20H
    MOVAPS XMMWORD PTR [RSP+30H], XMM1
    .SAVEXMM128 XMM1, 30H
    MOVAPS XMMWORD PTR [RSP+40H], XMM2
    .SAVEXMM128 XMM2, 40H
    MOVAPS XMMWORD PTR [RSP+50H], XMM3
    .SAVEXMM128 XMM3, 50H
    MOVAPS XMMWORD PTR [RSP+60H], XMM4
    .SAVEXMM128 XMM4, 60H
    MOVAPS XMMWORD PTR [RSP+70H], XMM5
    .SAVEXMM128 XMM5, 70H

    .ENDPROLOG

    CALL OnTailCall

    MOVAPS XMM5, XMMWORD PTR [RSP+70H]
    MOVAPS XMM4, XMMWORD PTR [RSP+60H]
    MOVAPS XMM3, XMMWORD PTR [RSP+50H]
    MOVAPS XMM2, XMMWORD PTR [RSP+40H]
    MOVAPS XMM1, XMMWORD PTR [RSP+30H]
    MOVAPS XMM0, XMMWORD PTR [RSP+20H]

    ADD RSP, 80H

    POP R11
    POP R10
    POP R9
    POP R8
    POP RDX
    POP RCX
    POP RAX

    RET
TailCallSlowPath ENDP

_text ENDS

END
