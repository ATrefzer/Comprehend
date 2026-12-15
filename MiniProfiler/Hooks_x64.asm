
EXTERN OnEnter:PROC
EXTERN OnLeave:PROC
EXTERN OnTailCall:PROC
EXTERN g_profilingEnabled:BYTE

_text SEGMENT PARA 'CODE'

; ============================================================================
; EnterNakedFunc (FunctionEnter3)
; Fast-path checks g_profilingEnabled before touching stack or registers.
; Slow-path uses an RBP frame + dynamic 16-byte stack alignment (AND RSP, -16)
; so hooks are 100% safe even if the CLR JIT invokes them with an 8-byte
; misaligned RSP (e.g. TailCall or complex prologs/epilogs).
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
    PUSH RBP
    .PUSHREG RBP
    MOV RBP, RSP
    .SETFRAME RBP, 0
    .ENDPROLOG

    AND RSP, -16
    SUB RSP, 0C0H

    MOV [RSP+20H], RAX
    MOV [RSP+28H], RCX
    MOV [RSP+30H], RDX
    MOV [RSP+38H], R8
    MOV [RSP+40H], R9
    MOV [RSP+48H], R10
    MOV [RSP+50H], R11

    MOVDQU XMMWORD PTR [RSP+60H], XMM0
    MOVDQU XMMWORD PTR [RSP+70H], XMM1
    MOVDQU XMMWORD PTR [RSP+80H], XMM2
    MOVDQU XMMWORD PTR [RSP+90H], XMM3
    MOVDQU XMMWORD PTR [RSP+0A0H], XMM4
    MOVDQU XMMWORD PTR [RSP+0B0H], XMM5

    CALL OnEnter

    MOVDQU XMM5, XMMWORD PTR [RSP+0B0H]
    MOVDQU XMM4, XMMWORD PTR [RSP+0A0H]
    MOVDQU XMM3, XMMWORD PTR [RSP+90H]
    MOVDQU XMM2, XMMWORD PTR [RSP+80H]
    MOVDQU XMM1, XMMWORD PTR [RSP+70H]
    MOVDQU XMM0, XMMWORD PTR [RSP+60H]

    MOV R11, [RSP+50H]
    MOV R10, [RSP+48H]
    MOV R9,  [RSP+40H]
    MOV R8,  [RSP+38H]
    MOV RDX, [RSP+30H]
    MOV RCX, [RSP+28H]
    MOV RAX, [RSP+20H]

    MOV RSP, RBP
    POP RBP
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
    PUSH RBP
    .PUSHREG RBP
    MOV RBP, RSP
    .SETFRAME RBP, 0
    .ENDPROLOG

    AND RSP, -16
    SUB RSP, 0C0H

    MOV [RSP+20H], RAX
    MOV [RSP+28H], RCX
    MOV [RSP+30H], RDX
    MOV [RSP+38H], R8
    MOV [RSP+40H], R9
    MOV [RSP+48H], R10
    MOV [RSP+50H], R11

    MOVDQU XMMWORD PTR [RSP+60H], XMM0
    MOVDQU XMMWORD PTR [RSP+70H], XMM1
    MOVDQU XMMWORD PTR [RSP+80H], XMM2
    MOVDQU XMMWORD PTR [RSP+90H], XMM3
    MOVDQU XMMWORD PTR [RSP+0A0H], XMM4
    MOVDQU XMMWORD PTR [RSP+0B0H], XMM5

    CALL OnLeave

    MOVDQU XMM5, XMMWORD PTR [RSP+0B0H]
    MOVDQU XMM4, XMMWORD PTR [RSP+0A0H]
    MOVDQU XMM3, XMMWORD PTR [RSP+90H]
    MOVDQU XMM2, XMMWORD PTR [RSP+80H]
    MOVDQU XMM1, XMMWORD PTR [RSP+70H]
    MOVDQU XMM0, XMMWORD PTR [RSP+60H]

    MOV R11, [RSP+50H]
    MOV R10, [RSP+48H]
    MOV R9,  [RSP+40H]
    MOV R8,  [RSP+38H]
    MOV RDX, [RSP+30H]
    MOV RCX, [RSP+28H]
    MOV RAX, [RSP+20H]

    MOV RSP, RBP
    POP RBP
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
    PUSH RBP
    .PUSHREG RBP
    MOV RBP, RSP
    .SETFRAME RBP, 0
    .ENDPROLOG

    AND RSP, -16
    SUB RSP, 0C0H

    MOV [RSP+20H], RAX
    MOV [RSP+28H], RCX
    MOV [RSP+30H], RDX
    MOV [RSP+38H], R8
    MOV [RSP+40H], R9
    MOV [RSP+48H], R10
    MOV [RSP+50H], R11

    MOVDQU XMMWORD PTR [RSP+60H], XMM0
    MOVDQU XMMWORD PTR [RSP+70H], XMM1
    MOVDQU XMMWORD PTR [RSP+80H], XMM2
    MOVDQU XMMWORD PTR [RSP+90H], XMM3
    MOVDQU XMMWORD PTR [RSP+0A0H], XMM4
    MOVDQU XMMWORD PTR [RSP+0B0H], XMM5

    CALL OnTailCall

    MOVDQU XMM5, XMMWORD PTR [RSP+0B0H]
    MOVDQU XMM4, XMMWORD PTR [RSP+0A0H]
    MOVDQU XMM3, XMMWORD PTR [RSP+90H]
    MOVDQU XMM2, XMMWORD PTR [RSP+80H]
    MOVDQU XMM1, XMMWORD PTR [RSP+70H]
    MOVDQU XMM0, XMMWORD PTR [RSP+60H]

    MOV R11, [RSP+50H]
    MOV R10, [RSP+48H]
    MOV R9,  [RSP+40H]
    MOV R8,  [RSP+38H]
    MOV RDX, [RSP+30H]
    MOV RCX, [RSP+28H]
    MOV RAX, [RSP+20H]

    MOV RSP, RBP
    POP RBP
    RET
TailCallSlowPath ENDP

_text ENDS

END
