"""Baixa os pesos MIT usados pelo Voxium de uma revisão fixa do HF e confere SHA-256."""
import hashlib, os
from huggingface_hub import hf_hub_download
REPO, REV = "lj1995/VoiceConversionWebUI", "e6d0c1a17da07c33557852f9dfa2bd44cc75737d"
FILES = {
    "hubert_base/config.json": None, "hubert_base/preprocessor_config.json": None,
    "hubert_base/pytorch_model.bin": "cc8c20f4b90a520757260197a3ff2505705a7adbd20ad9eeaa4e1a9b38442ef5",
    "rmvpe.onnx": "5370e71ac80af8b4b7c793d27efd51fd8bf962de3a7ede0766dac0befa3660fd",
    "pretrained_v2/f0G40k.pth": "3b2c44035e782c4b14ddc0bede9e2f4a724d025cd073f736d4f43708453adfcb",
    # discriminador: só o treino (train_rvc.py) usa
    "pretrained_v2/f0D40k.pth": "6b6ab091e70801b28e3f41f335f2fc5f3f35c75b39ae2628d419644ec2b0fa09",
}
dst = os.path.join(os.path.dirname(__file__), "..", "..", "models", "_src")
for f, want in FILES.items():
    p = hf_hub_download(REPO, f, revision=REV, local_dir=dst)
    if want:
        h = hashlib.sha256(open(p, "rb").read()).hexdigest()
        assert h == want, f"hash divergente em {f}"
    print("ok", f)
