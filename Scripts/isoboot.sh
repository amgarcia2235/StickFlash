#!/bin/bash
# Assembles isoboot.s and prints the boot code as base64 (for ISOWriter.bootCode). Needs Xcode's clang and python3.
set -e
cd "$(dirname "$0")"
O=$(mktemp); clang -target i386-unknown-linux-elf -c isoboot.s -o "$O"
python3 - "$O" <<'P'
import struct,sys,base64
b=open(sys.argv[1],'rb').read()
sh=struct.unpack('<I',b[32:36])[0]; n,si=struct.unpack('<HH',b[48:52])
S=[struct.unpack('<10I',b[sh+40*i:sh+40*i+40]) for i in range(n)]
name=lambda s:b[S[si][4]+s[0]:].split(b'\0')[0]
t=next(s for s in S if name(s)==b'.text'); code=bytearray(b[t[4]:t[4]+t[5]])
sym=next(s for s in S if s[1]==2)
for s in S:
    if s[1]==9 and name(s)==b'.rel.text':
        for i in range(0,s[5],8):
            off,info=struct.unpack('<II',b[s[4]+i:s[4]+i+8]); val=struct.unpack('<I',b[sym[4]+16*(info>>8)+4:][:4])[0]
            assert info&255 in (20,21)
            a=struct.unpack('<H',code[off:off+2])[0]
            code[off:off+2]=struct.pack('<H',(a+val+(0x7c00 if info&255==20 else -off))&0xffff)
assert len(code)==512
print(base64.b64encode(code).decode())
P
