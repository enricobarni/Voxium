"""Extrai arquivos de Inno Setup 6.1 (u) sem executar o instalador. Uso: inno_extract.py <setup.exe> <workdir> <outdir>"""
import sys, os, struct, lzma, hashlib, json, zlib
sys.path.insert(0, os.path.dirname(__file__))
from inno_read import lzma1
BS = chr(92)

def rstr(d, p):
    n, = struct.unpack_from('<I', d, p); return d[p+4:p+4+n].decode('utf-16le'), p + 4 + n

def data_entries(b):
    out = []
    for k in range(len(b) // 74):
        fs, ls, start, sub, size, csize = struct.unpack_from('<IIIQQQ', b, k*74)
        sha1 = b[k*74+36:k*74+56]; flags, = struct.unpack_from('<H', b, k*74+72)
        out.append(dict(i=k, start=start, sub=sub, size=size, csize=csize, sha1=sha1.hex(), flags=flags))
    return out

def file_entries(h, n_data):
    res = {}; p = 0
    while True:
        p = h.find(('{app}' + BS).encode('utf-16le'), p)
        if p < 0: break
        q = p - 4
        try:
            dest, r = rstr(h, q)
            for _ in range(8): _, r = rstr(h, r)
            loc, = struct.unpack_from('<i', h, r + 20)
            perm, = struct.unpack_from('<h', h, r + 36)  # PermissionsEntry; -1 em registros de arquivo reais
            if perm == -1 and 0 <= loc < n_data and dest.startswith('{app}' + BS) and loc not in res:
                res[loc] = dest
        except Exception: pass
        p += 2
    return res

def untransform(buf):
    b = bytearray(buf)
    for blk in range(0, len(b), 0x10000):
        size = min(0x10000, len(b) - blk)
        if size < 5: continue
        i = 0; lim = size - 4
        while i < lim:
            c = b[blk+i]
            if c == 0xE8 or c == 0xE9:
                i += 1
                hi = b[blk+i+3]
                if hi == 0 or hi == 0xFF:
                    addr = (blk + i + 4) & 0xFFFFFF
                    rel = b[blk+i] | (b[blk+i+1] << 8) | (b[blk+i+2] << 16)
                    rel = (rel - addr) & 0xFFFFFFFF
                    if rel & 0x800000: b[blk+i+3] = (~hi) & 0xFF
                    b[blk+i] = rel & 0xFF; b[blk+i+1] = (rel >> 8) & 0xFF; b[blk+i+2] = (rel >> 16) & 0xFF
                i += 4
            else: i += 1
    return bytes(b)

if __name__ == '__main__':
    exe, work, out = sys.argv[1:4]
    d = open(exe, 'rb').read()
    off1 = struct.unpack_from('<7I', d, d.find(b'rDlPtS') + 16)[5]
    des = data_entries(open(work + '/setup0_data.bin', 'rb').read())
    names = file_entries(open(work + '/setup0_header.bin', 'rb').read(), len(des))
    print('data entries', len(des), 'named', len(names))
    chunks = {}; manifest = []
    for e in des:
        key = e['start']
        if key not in chunks:
            p = off1 + key; assert d[p:p+4] == b'zlb\x1a', hex(p)
            chunks.clear(); raw_c = d[p+4:p+4+e['csize']]; chunks[key] = zlib.decompress(raw_c) if raw_c[:1] == b'x' else lzma1(raw_c)
        raw = chunks[key][e['sub']:e['sub']+e['size']]
        if e['flags'] & (1 << 4): raw = untransform(raw)
        ok = hashlib.sha1(raw).hexdigest() == e['sha1']
        name = names.get(e['i'], f'_unnamed/{e["i"]}').replace('{app}' + BS, '').replace(BS, '/')
        fp = os.path.join(out, name); os.makedirs(os.path.dirname(fp), exist_ok=True)
        open(fp, 'wb').write(raw)
        manifest.append(dict(name=name, size=e['size'], sha1_ok=ok, flags=e['flags'], sha256=hashlib.sha256(raw).hexdigest()))
    json.dump(manifest, open(work + '/manifest.json', 'w'), indent=1)
    print('sha1 ok', sum(m['sha1_ok'] for m in manifest), '/', len(manifest))
