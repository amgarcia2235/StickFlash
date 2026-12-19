# Boot sector for the iKVM ISO's disk (legacy boot). BIOSes that show a CD as a hard disk may only offer the
# old cylinder/head/sector reads (INT 13h AH=02h), which the stick template's boot sector doesn't use.
# ISOWriter fills in the disk's measurements (bytes 3-89) and where KERNEL.SYS is (bytes 498-503).
# Build: Scripts/isoboot.sh prints the bytes that are in ISOWriter.swift.
.code16
.globl _start
_start:
 jmp code
 .org 0x5A
code:
 cli
 cld
 xorw %ax,%ax
 movw %ax,%ds
 movw $0x7c00,%si
 movw $0x1fe0,%ax
 movw %ax,%es
 movw %si,%di
 movw $256,%cx
 rep movsw                  # DOS loads over 0x7c00, so move out of its way
 ljmp $0x1fe0,$moved
moved:
 movw %ax,%ds
 movw %ax,%ss
 movw $0x7be0,%sp
 sti
 movb %dl,drive
# Ask the BIOS for the disk's shape; keep what the disk says if it has no answer.
 movb $8,%ah
 int $0x13
 jc known
 andw $63,%cx
 jz known
 movw %cx,0x7c18
 shrw $8,%dx
 incw %dx
 movw %dx,0x7c1a
known:
 pushw %cs
 popw %ds
 movw count,%di
 movw $0x60,%ax
 movw %ax,%es
next:
 movw $5,%bp                # tries
try:
 movl lba,%eax
 xorl %edx,%edx
 movzwl 0x7c18,%ecx         # sectors per track
 divl %ecx
 incw %dx
 pushw %dx
 xorl %edx,%edx
 movzwl 0x7c1a,%ecx         # heads
 divl %ecx
 popw %cx
 movb %dl,%dh
 movb %al,%ch
 shlb $6,%ah
 orb %ah,%cl
 movb drive,%dl
 xorw %bx,%bx
 movw $0x0201,%ax
 int $0x13
 jnc good
 xorw %ax,%ax
 movb drive,%dl
 int $0x13
 decw %bp
 jnz try
 movw $message,%si
say:
 lodsb
 testb %al,%al
 jz stop
 movb $14,%ah
 movw $7,%bx
 int $0x10
 jmp say
stop:
 hlt
 jmp stop
good:
 movw %es,%ax
 addw $32,%ax
 movw %ax,%es
 incl lba
 decw %di
 jnz next
 movb drive,%bl             # the FreeDOS kernel wants the boot drive in BL
 ljmp $0x60,$0
message: .asciz "StickFlash: can't read the ISO."
drive: .byte 0
 .org 498
lba: .long 0
count: .word 0
 .org 510
 .word 0xaa55
