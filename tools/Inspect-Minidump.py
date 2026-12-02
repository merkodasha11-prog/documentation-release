import json, struct, sys
from pathlib import Path

data = Path(sys.argv[1]).read_bytes()
u32 = lambda off: struct.unpack_from('<I', data, off)[0]
u64 = lambda off: struct.unpack_from('<Q', data, off)[0]
assert data[:4] == b'MDMP'
streams = {u32(u32(12) + i * 12): (u32(u32(12) + i * 12 + 8), u32(u32(12) + i * 12 + 4)) for i in range(u32(8))}
modules = []
if 4 in streams:
    base = streams[4][0]
    for i in range(u32(base)):
        off = base + 4 + i * 108
        name = u32(off + 20)
        modules.append((u64(off), u32(off + 8), data[name + 4:name + 4 + u32(name)].decode('utf-16le')))
def module_at(address):
    for base, size, name in modules:
        if base <= address < base + size:
            return {'module': name, 'offset': hex(address - base)}
    return None
report = {}
if 6 in streams:
    off = streams[6][0]
    thread = u32(off)
    report = {'thread': thread, 'exception_code': hex(u32(off + 8)), 'address': hex(u64(off + 24)), 'fault': module_at(u64(off + 24))}
    if 3 in streams:
        base = streams[3][0]
        for i in range(u32(base)):
            t = base + 4 + i * 48
            if u32(t) != thread:
                continue
            stack_rva, stack_size = u32(t + 36), u32(t + 32)
            frames = []
            for p in range(stack_rva, min(len(data) - 8, stack_rva + stack_size), 8):
                hit = module_at(u64(p))
                if hit and (not frames or hit != frames[-1]):
                    frames.append(hit)
                if len(frames) == 35: break
            report['stack_module_candidates'] = frames
print(json.dumps(report, ensure_ascii=False, indent=2))
