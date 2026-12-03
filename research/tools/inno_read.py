"""Leitor mínimo, somente leitura, de instaladores Inno Setup 6.x (não executa o alvo)."""
import sys, struct, zlib, lzma

def lzma1(raw, props_first=True):
    props = raw[:5]
    lc = props[0] % 9; r = props[0] // 9; lp = r % 5; pb = r // 5
    dict_size = struct.unpack('<I', props[1:5])[0]
    flt = [{'id': lzma.FILTER_LZMA1, 'lc': lc, 'lp': lp, 'pb': pb, 'dict_size': dict_size}]
    dec = lzma.LZMADecompressor(lzma.FORMAT_RAW, filters=flt)
    return dec.decompress(raw[5:])

def read_block(d, pos):
    crc, stored, comp = struct.unpack_from('<IIB', d, pos)
    assert zlib.crc32(d[pos+4:pos+9]) == crc, 'header crc'
    pos += 9; out = bytearray(); end = pos + stored
    while pos < end:
        c, = struct.unpack_from('<I', d, pos); n = min(4096, end - pos - 4)
        chunk = d[pos+4:pos+4+n]; assert zlib.crc32(chunk) == c, 'chunk crc'
        out += chunk; pos += 4 + n
    return (lzma1(bytes(out)) if comp else bytes(out)), pos

if __name__ == '__main__':
    d = open(sys.argv[1], 'rb').read()
    i = d.find(b'rDlPtS')
    tot, oexe, uexe, crcexe, off0, off1, tcrc = struct.unpack_from('<7I', d, i + 16)
    print('ID', d[off0:off0+64].rstrip(b'\0'))
    b1, p = read_block(d, off0 + 64)
    b2, p = read_block(d, p)
    open(sys.argv[2] + '/setup0_header.bin', 'wb').write(b1)
    open(sys.argv[2] + '/setup0_data.bin', 'wb').write(b2)
    print('header', len(b1), 'dataentries', len(b2), 'off1', off1)
