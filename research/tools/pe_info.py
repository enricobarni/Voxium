"""Parser PE mínimo (somente leitura): máquina, subsistema, imports, exports e version info.
Uso: python -I pe_info.py <arquivo...>"""
import sys, struct, json


def parse(path):
    d = open(path, 'rb').read()
    if d[:2] != b'MZ':
        return {'file': path, 'error': 'not PE'}
    pe = struct.unpack_from('<I', d, 0x3C)[0]
    if d[pe:pe + 4] != b'PE\0\0':
        return {'file': path, 'error': 'bad PE sig'}
    machine, nsec, ts, _, _, optsz, chars = struct.unpack_from('<HHIIIHH', d, pe + 4)
    opt = pe + 24
    magic = struct.unpack_from('<H', d, opt)[0]
    is64 = magic == 0x20B
    subsystem = struct.unpack_from('<H', d, opt + 68)[0]
    dd_off = opt + (112 if is64 else 96)
    dirs = [struct.unpack_from('<II', d, dd_off + 8 * i) for i in range(16)]
    secs = []
    so = opt + optsz
    for i in range(nsec):
        name, vsz, va, rsz, rptr = struct.unpack_from('<8sIIII', d, so + 40 * i)
        secs.append((name.rstrip(b'\0').decode('latin1'), va, max(vsz, rsz), rptr, rsz))

    def r2o(rva):
        for _, va, sz, rp, rs in secs:
            if va <= rva < va + sz:
                return rva - va + rp
        return None

    def cstr(off):
        e = d.find(b'\0', off)
        return d[off:e].decode('latin1')

    imports = {}
    irva = dirs[1][0]
    if irva and r2o(irva) is not None:
        o = r2o(irva)
        while True:
            ilt, _, _, name_rva, iat = struct.unpack_from('<IIIII', d, o)
            if name_rva == 0:
                break
            dll = cstr(r2o(name_rva))
            fn = []
            t = r2o(ilt or iat)
            step = 8 if is64 else 4
            while t is not None:
                v = struct.unpack_from('<Q' if is64 else '<I', d, t)[0]
                if v == 0:
                    break
                if v >> (63 if is64 else 31):
                    fn.append('#%d' % (v & 0xFFFF))
                else:
                    ho = r2o(v & 0x7FFFFFFF)
                    fn.append(cstr(ho + 2) if ho else '?')
                t += step
            imports[dll] = fn
            o += 20
    exports = []
    erva = dirs[0][0]
    if erva and r2o(erva) is not None:
        o = r2o(erva)
        nnames, _, names_rva = struct.unpack_from('<III', d, o + 24)[0], 0, struct.unpack_from('<I', d, o + 32)[0]
        no = r2o(names_rva)
        for i in range(nnames):
            exports.append(cstr(r2o(struct.unpack_from('<I', d, no + 4 * i)[0])))
    # Version info strings (UTF-16 key/value pairs)
    ver = {}
    for key in ['CompanyName', 'FileDescription', 'FileVersion', 'ProductName', 'OriginalFilename', 'LegalCopyright']:
        k = key.encode('utf-16le') + b'\0\0'
        p = d.find(k)
        if p > 0:
            p += len(k)
            while p % 4:
                p += 1
            e = d.find(b'\0\0', p)
            while e > 0 and (e - p) % 2:
                e = d.find(b'\0\0', e + 1)
            ver[key] = d[p:e].decode('utf-16le', 'replace')
    return {'file': path, 'machine': hex(machine), 'pe64': is64, 'subsystem': subsystem,
            'timestamp': ts, 'has_cert': bool(dirs[4][0]), 'sections': [s[0] for s in secs],
            'version': ver, 'imports': imports, 'exports': exports}


if __name__ == '__main__':
    print(json.dumps([parse(p) for p in sys.argv[1:]], indent=1))
