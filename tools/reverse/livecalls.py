"""Read-only: where the code of a running server differs from the exe, such as calls Plutonium took over: livecalls.py EXE PID"""
import struct, sys, pefile
pe=pefile.PE(sys.argv[1],fast_load=True); img=pe.get_memory_mapped_image(); b=pe.OPTIONAL_HEADER.ImageBase
s=pe.sections[0]; lo=b+s.VirtualAddress; n=s.Misc_VirtualSize
with open(f"/proc/{sys.argv[2]}/mem","rb") as f: f.seek(lo); live=f.read(n)
disk=img[lo-b:lo-b+n]
t=lambda d,o: lo+o+5+struct.unpack_from("<i",d,o+1)[0]&0xffffffff
i=0
while i<n-8:
    if live[i]!=disk[i] or live[i] in (0xe8,0xe9) and live[i+1:i+5]!=disk[i+1:i+5]:
        k=live[i]; print(hex(lo+i), live[i:i+8].hex(), {0xe8:"call",0xe9:"jmp"}.get(k,""), hex(t(live,i)) if k in (0xe8,0xe9) else "", "was", hex(t(disk,i)) if disk[i] in (0xe8,0xe9) else disk[i:i+5].hex()); i+=5
    else: i+=1
