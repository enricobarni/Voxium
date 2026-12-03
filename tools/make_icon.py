"""Gera src/Voxium.App/Assets/voxium.ico (identidade visual própria) só com a biblioteca padrão.
Desenho: quadrado arredondado grafite com um "V" formado por barras de forma de onda em degradê verde-água → violeta."""
import math
import os
import struct
import zlib

OUT = os.path.join(os.path.dirname(__file__), "..", "src", "Voxium.App", "Assets", "voxium.ico")
TEAL, VIOLET, BG = (46, 230, 197), (124, 92, 255), (21, 24, 31)


def render(size):
    ss = 4  # supersampling
    n = size * ss
    px = [[(0, 0, 0, 0)] * size for _ in range(size)]
    r = n * 0.22
    bars = 9
    for y in range(size):
        for x in range(size):
            acc = [0.0, 0.0, 0.0, 0.0]
            for sy in range(ss):
                for sx in range(ss):
                    X, Y = x * ss + sx + 0.5, y * ss + sy + 0.5
                    # quadrado arredondado
                    dx = max(r - X, X - (n - r), 0)
                    dy = max(r - Y, Y - (n - r), 0)
                    if dx * dx + dy * dy > r * r:
                        continue
                    col = BG
                    # barras: alturas formam um "V" (altas nas bordas, baixas no centro)
                    margin = n * 0.16
                    w = (n - 2 * margin) / bars
                    i = int((X - margin) // w)
                    if 0 <= i < bars and (X - margin) % w < w * 0.62:
                        c = abs(i - (bars - 1) / 2) / ((bars - 1) / 2)  # 0 no centro, 1 nas bordas
                        top = n * (0.20 + 0.42 * (1 - c))
                        bottom = n * 0.80 - n * 0.10 * c
                        if top <= Y <= bottom:
                            t = i / (bars - 1)
                            col = tuple(int(TEAL[k] * (1 - t) + VIOLET[k] * t) for k in range(3))
                    acc[0] += col[0]; acc[1] += col[1]; acc[2] += col[2]; acc[3] += 255
            k = ss * ss
            if acc[3]:
                a = acc[3] / k
                px[y][x] = (int(acc[0] / (acc[3] / 255)), int(acc[1] / (acc[3] / 255)), int(acc[2] / (acc[3] / 255)), int(a))
    return px


def png(px):
    h, w = len(px), len(px[0])
    raw = b"".join(b"\x00" + bytes(c for p in row for c in p) for row in px)
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def main():
    sizes = [16, 24, 32, 48, 64, 128, 256]
    images = [png(render(s)) for s in sizes]
    header = struct.pack("<HHH", 0, 1, len(sizes))
    offset = 6 + 16 * len(sizes)
    entries = b""
    for s, data in zip(sizes, images):
        entries += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "wb") as f:
        f.write(header + entries + b"".join(images))
    with open(OUT.replace(".ico", "-256.png"), "wb") as f:
        f.write(images[-1])
    print("ok", os.path.abspath(OUT))


if __name__ == "__main__":
    main()
