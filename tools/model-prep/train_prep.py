"""Prepara um conjunto de treino RVC v2 40 kHz de UM locutor para train_rvc.py.

Fontes aceitas (use só vozes que você tem direito de usar):
  --audio PASTA              arquivos .wav/.flac/.ogg (busca recursiva), um único locutor
  --hifi-tts ARQ.parquet...  Hi-Fi TTS (CC-BY-4.0) em parquet, com --speaker ID

Saída: <--out>/data.pt com, por trecho de até 3 s: wav 40 kHz, espectrograma linear, ContentVec (100 fps),
F0 (RMVPE) e F0 quantizada. Usa os MESMOS models/contentvec.onnx e models/rmvpe.onnx do app, para o treino ver
as features que o app gera ao vivo. Recomendado: 8–15 min de fala limpa, sem música nem eco.

Exemplo:  .venv\\Scripts\\python train_prep.py --audio C:\\gravacoes\\ana --out ..\\..\\work\\ana
"""
import argparse, glob, io, os, sys
import numpy as np, soundfile as sf, torch, onnxruntime as ort, librosa
from scipy.signal import resample_poly

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
MODELS = os.path.join(ROOT, "models")
SR, HOP, NFFT, SEG = 40000, 400, 2048, 3.0
MEL_MIN, MEL_MAX = 1127 * np.log(1 + 50 / 700), 1127 * np.log(1 + 1100 / 700)  # = PitchUtils.cs


def rmvpe_f0(rmvpe, x16):
    """F0 por frame de 10 ms (0 = não vozeado), mesmo mel e decodificação do app (PitchUtils.DecodeRmvpe)."""
    spec = np.abs(librosa.stft(x16, n_fft=1024, hop_length=160, win_length=1024, window="hann", center=True, pad_mode="reflect"))
    mel = np.log(np.clip(librosa.filters.mel(sr=16000, n_fft=1024, n_mels=128, fmin=30, fmax=8000, htk=True) @ spec, 1e-5, None))
    n = mel.shape[1]; pad = 32 * ((n - 1) // 32 + 1) - n
    h = rmvpe.run(None, {"input": np.pad(mel, ((0, 0), (0, pad)))[None].astype(np.float32)})[0][0, :n]
    cm = np.pad(20 * np.arange(360) + 1997.3794084376191, (4, 4)); c = np.argmax(h, 1) + 4; sal = np.pad(h, ((0, 0), (4, 4)))
    cents = np.array([np.sum(sal[i, c[i] - 4:c[i] + 5] * cm[c[i] - 4:c[i] + 5]) / np.sum(sal[i, c[i] - 4:c[i] + 5]) for i in range(n)])
    f0 = 10 * 2 ** (cents / 1200); f0[np.max(sal, 1) <= 0.03] = 0
    return f0.astype(np.float32)


def coarse(f0):
    m = 1127 * np.log(1 + f0 / 700)
    m[m > 0] = (m[m > 0] - MEL_MIN) * 254 / (MEL_MAX - MEL_MIN) + 1
    return np.clip(np.rint(m), 1, 255).astype(np.int64)


def linear_spec(y):  # = mel_processing.spectrogram_torch do RVC (center=False, padding reflect)
    y = torch.nn.functional.pad(y[None, None], ((NFFT - HOP) // 2, (NFFT - HOP) // 2), mode="reflect")[0, 0]
    s = torch.stft(y, NFFT, HOP, NFFT, torch.hann_window(NFFT), center=False, return_complex=True)
    return torch.sqrt(s.real ** 2 + s.imag ** 2 + 1e-6)


def sources(a):
    if a.audio:
        files = sorted(f for ext in ("wav", "flac", "ogg") for f in glob.glob(os.path.join(glob.escape(a.audio), "**", f"*.{ext}"), recursive=True))
        if not files:
            raise SystemExit(f"nenhum .wav/.flac/.ogg em {a.audio}")
        for f in files:
            try:
                yield sf.read(f, dtype="float32")
            except Exception as e:  # arquivo corrompido não derruba o preparo inteiro
                print(f"aviso: ignorado {f}: {e}", file=sys.stderr)
    else:
        import pyarrow.parquet as pq  # opcional: só para o Hi-Fi TTS
        if not a.speaker:
            raise SystemExit("--hifi-tts exige --speaker")
        for f in a.hifi_tts:  # em lotes: a partição inteira de todos os locutores não cabe sempre na memória
            for b in pq.ParquetFile(f).iter_batches(batch_size=64, columns=["speaker", "audio"]):
                for r in b.to_pylist():
                    if str(r["speaker"]) == a.speaker:
                        yield sf.read(io.BytesIO(r["audio"]["bytes"]), dtype="float32")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    src = ap.add_mutually_exclusive_group(required=True)
    src.add_argument("--audio", help="pasta com gravações de um locutor")
    src.add_argument("--hifi-tts", nargs="+", help="arquivos parquet do Hi-Fi TTS")
    ap.add_argument("--speaker", help="id do locutor no Hi-Fi TTS (ex.: 92)")
    ap.add_argument("--out", required=True, help="pasta de trabalho (recebe data.pt)")
    a = ap.parse_args()
    for m in ("contentvec.onnx", "rmvpe.onnx"):
        if not os.path.exists(os.path.join(MODELS, m)):
            raise SystemExit(f"models/{m} ausente: rode fetch_models.py e export_models.py antes")
    cv = ort.InferenceSession(os.path.join(MODELS, "contentvec.onnx"), providers=["CPUExecutionProvider"])
    rmvpe = ort.InferenceSession(os.path.join(MODELS, "rmvpe.onnx"), providers=["CPUExecutionProvider"])
    items, total = [], 0.0
    for x, sr in sources(a):
        if x.ndim > 1: x = x.mean(1)
        if x.size == 0 or np.abs(x).max() < 1e-3: continue  # vazio ou silêncio
        x = x / np.abs(x).max() * 0.9  # normalização de pico, como o preprocess do RVC
        g = np.gcd(sr, SR); y40 = resample_poly(x, SR // g, sr // g).astype(np.float32)
        n = int(SEG * SR)
        for s0 in range(0, len(y40), n):  # trechos de até 3 s (o encoder roda no trecho inteiro)
            seg = y40[s0:s0 + n]
            if len(seg) < SR: continue  # descarta resto < 1 s
            s16 = resample_poly(seg, 2, 5).astype(np.float32)
            ph = np.repeat(cv.run(["feats"], {"audio": s16[None]})[0][0], 2, axis=0)  # 50 → 100 fps, como o RVC
            f0 = rmvpe_f0(rmvpe, s16); sp = linear_spec(torch.from_numpy(seg))
            T = min(sp.shape[1], len(ph), len(f0))
            items.append(dict(wav=torch.from_numpy(seg[:T * HOP]), spec=sp[:, :T].clone(), phone=torch.from_numpy(ph[:T].copy()),
                              pitchf=torch.from_numpy(f0[:T].copy()), pitch=torch.from_numpy(coarse(f0[:T]))))
            total += T / 100
    if len(items) < 4:
        raise SystemExit(f"áudio insuficiente: {len(items)} trechos (mínimo 4; recomendado 8–15 min)")
    os.makedirs(a.out, exist_ok=True)
    torch.save(items, os.path.join(a.out, "data.pt"))
    v = torch.cat([i["pitchf"] for i in items]); v = v[v > 0]
    print(f"{a.out}: {len(items)} trechos, {total / 60:.1f} min, F0 mediana {float(v.median()) if len(v) else 0:.0f} Hz")
    if total < 300:
        print("aviso: menos de 5 min de fala; espere mais artefatos", file=sys.stderr)


if __name__ == "__main__":
    main()
