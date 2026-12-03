"""Gera fixtures de referência (pipeline Python/PyTorch) para os testes de paridade do Voxium em C#.

Saída em tests/fixtures/: <nome>.bin (float32 little-endian) + fixtures.json (formas e metadados).
- mel_rmvpe:   log-mel do RMVPE (torch.stft center/reflect + librosa mel htk/slaney), [128, T]
- f0_rmvpe:    F0 (Hz) do RMVPE com decodificação de referência (to_local_average_cents, thred 0.03), [T]
- cv_torch:    ContentVec (transformers, PyTorch fp32) last_hidden_state, [F, 768]
- resample_*:  librosa.resample (soxr_hq) usado só como referência de qualidade
"""
import json
import os

import librosa
import numpy as np
import onnxruntime as ort
import soundfile as sf
import torch
from transformers import HubertModel

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
FIX = os.path.join(ROOT, "tests", "fixtures")
SRC = os.path.join(ROOT, "models", "_src")


def mel_rmvpe(audio):
    x = torch.from_numpy(audio).float().unsqueeze(0)
    win = torch.hann_window(1024)
    spec = torch.stft(x, n_fft=1024, hop_length=160, win_length=1024, window=win, center=True, return_complex=True)
    mag = torch.sqrt(spec.real ** 2 + spec.imag ** 2)
    basis = torch.from_numpy(librosa.filters.mel(sr=16000, n_fft=1024, n_mels=128, fmin=30, fmax=8000, htk=True)).float()
    return torch.log(torch.clamp(basis @ mag, min=1e-5))[0].numpy()


def rmvpe_decode(hidden, thred=0.03):
    cents_mapping = np.pad(20 * np.arange(360) + 1997.3794084376191, (4, 4))
    center = np.argmax(hidden, axis=1)
    sal = np.pad(hidden, ((0, 0), (4, 4)))
    center += 4
    out = np.zeros(hidden.shape[0])
    for i in range(hidden.shape[0]):
        s = sal[i, center[i] - 4:center[i] + 5]
        c = cents_mapping[center[i] - 4:center[i] + 5]
        out[i] = np.sum(s * c) / np.sum(s)
    out[np.max(sal, axis=1) <= thred] = 0
    f0 = 10 * 2 ** (out / 1200)
    f0[f0 == 10] = 0
    return f0


def main():
    audio, sr = sf.read(os.path.join(FIX, "speech16k.wav"), dtype="float32")
    assert sr == 16000
    meta = {"source": "speech16k.wav", "samples": int(audio.size)}
    out = {}

    mel = mel_rmvpe(audio)
    out["mel_rmvpe"] = mel
    n = mel.shape[1]
    pad = 32 * ((n - 1) // 32 + 1) - n
    melp = np.pad(mel, ((0, 0), (0, pad)))[None].astype(np.float32)
    sess = ort.InferenceSession(os.path.join(ROOT, "models", "rmvpe.onnx"), providers=["CPUExecutionProvider"])
    hidden = sess.run(None, {"input": melp})[0][0, :n]
    out["f0_rmvpe"] = rmvpe_decode(hidden).astype(np.float32)

    m = HubertModel.from_pretrained(os.path.join(SRC, "hubert_base"), attn_implementation="eager").float().eval()
    with torch.no_grad():
        out["cv_torch"] = m(input_values=torch.from_numpy(audio)[None]).last_hidden_state[0].numpy()

    sine = np.sin(2 * np.pi * 440 * np.arange(48000) / 48000).astype(np.float32)
    out["resample_sine48_to_16"] = librosa.resample(sine, orig_sr=48000, target_sr=16000).astype(np.float32)

    for k, v in out.items():
        v = np.ascontiguousarray(v, dtype="<f4")
        v.tofile(os.path.join(FIX, k + ".bin"))
        meta[k] = list(v.shape)
        print(k, v.shape)
    voiced = out["f0_rmvpe"][out["f0_rmvpe"] > 0]
    meta["f0_voiced_frames"] = int(voiced.size)
    meta["f0_median_hz"] = float(np.median(voiced))
    with open(os.path.join(FIX, "fixtures.json"), "w") as f:
        json.dump(meta, f, indent=1)
    print(meta)


if __name__ == "__main__":
    main()
