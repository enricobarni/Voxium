"""Exporta os modelos abertos usados pelo Voxium para ONNX e valida numericamente contra o PyTorch.

Entradas (baixadas por fetch_models.py, licença MIT, repositório lj1995/VoiceConversionWebUI):
  models/_src/hubert_base/       ContentVec (formato Transformers)
  models/_src/pretrained_v2/f0G40k.pth   gerador RVC v2 40 kHz pré-treinado
  models/_src/rmvpe.onnx         extrator de F0 (já em ONNX; apenas copiado)
Saídas em models/:
  contentvec.onnx   audio16k [1,T] -> feats [1,T/320,768]
  rmvpe.onnx        (cópia)
  voices/<nome>/model.onnx + voice.json   sintetizadores RVC

Uso:  python export_models.py [--skip-contentvec] [--speakers 0,5,12] [--speaker-names ",Grave,"]
Também converte um modelo RVC v2 de usuário:  python export_models.py --convert <arquivo.pth> --name <voz>
"""
import argparse
import hashlib
import json
import os
import shutil
import sys

import numpy as np
import onnx
import onnxruntime as ort
import torch
import torch.nn.functional as F

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
SRC = os.path.join(ROOT, "models", "_src")
OUT = os.path.join(ROOT, "models")
sys.path.insert(0, HERE)

from rvc_pack.models import SynthesizerTrnMs768NSFsid  # noqa: E402

# Configuração oficial do RVC v2 40k (configs/v1/40k.json no repositório RVC).
V2_40K = dict(
    spec_channels=1025, segment_size=32, inter_channels=192, hidden_channels=192, filter_channels=768,
    n_heads=2, n_layers=6, kernel_size=3, p_dropout=0, resblock="1",
    resblock_kernel_sizes=[3, 7, 11], resblock_dilation_sizes=[[1, 3, 5], [1, 3, 5], [1, 3, 5]],
    upsample_rates=[10, 10, 2, 2], upsample_initial_channel=512, upsample_kernel_sizes=[16, 16, 4, 4],
    spk_embed_dim=109, gin_channels=256, sr=40000,
)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


class RvcInfer(torch.nn.Module):
    """Caminho de inferência do RVC com o ruído do prior como entrada explícita (determinístico e testável)."""

    def __init__(self, net_g):
        super().__init__()
        self.net = net_g
        # Fonte harmônica coerente entre chamadas (streaming): no RVC original cada chamada recomeça a fase em 0 e
        # sorteia a fase inicial dos harmônicos, então blocos vizinhos têm harmônicos defasados e o crossfade os cancela
        # parcialmente (som "metálico"). Aqui a fase inicial é uma entrada (ciclos da fundamental no 1º frame gerado)
        # e as fases dos harmônicos são fixas. Medido: UTMOS da síntese em blocos 3,73 -> 3,98 (TEST_REPORT).
        sg = net_g.dec.m_source.l_sin_gen
        rini = torch.rand(1, 1, sg.dim, generator=torch.Generator().manual_seed(0))
        rini[..., 0] = 0
        sg.register_buffer("rini_fixed", rini)
        sg._phase0 = torch.zeros(1, 1, 1)

        def f02sine(f0, upp, self=sg):
            rad = f0 / self.sampling_rate * torch.arange(1, upp + 1, device=f0.device)
            rad2 = torch.fmod(rad[..., -1:].float() + 0.5, 1.0) - 0.5
            rad_acc = rad2.cumsum(dim=1).fmod(1.0).to(f0)
            rad += F.pad(rad_acc, (0, 0, 1, -1))
            rad = rad.reshape(f0.shape[0], -1, 1) + self._phase0
            rad = rad * torch.arange(1, self.dim + 1, device=f0.device).reshape(1, 1, -1)
            return torch.sin(2 * np.pi * (rad + self.rini_fixed))

        sg._f02sine = f02sine

    def forward(self, phone, phone_lengths, pitch, nsff0, sid, rnd, skip_head, return_length, phase0):
        self.net.dec.m_source.l_sin_gen._phase0 = phase0.reshape(1, 1, 1)
        # Streaming: encoder+flow veem todo o contexto; o decoder (parte cara) só gera
        # os frames [skip_head, skip_head+return_length). Mesma técnica do modo realtime do RVC.
        g = self.net.emb_g(sid).unsqueeze(-1)
        m_p, logs_p, x_mask = self.net.enc_p(phone, pitch, phone_lengths)
        z_p = (m_p + torch.exp(logs_p) * rnd * 0.66666) * x_mask
        z = self.net.flow(z_p, x_mask, g=g, reverse=True)
        end = skip_head + return_length
        z = (z * x_mask)[:, :, skip_head[0]:end[0]]
        f0 = nsff0[:, skip_head[0]:end[0]]
        return self.net.dec(z, f0, g=g)


def load_synth(state, cfg):
    net = SynthesizerTrnMs768NSFsid(**cfg, is_half=False)
    missing, unexpected = net.load_state_dict(state, strict=False)
    missing = [k for k in missing if not k.startswith("enc_q")]
    unexpected = [k for k in unexpected if not k.startswith("enc_q")]
    if missing or unexpected:
        raise RuntimeError(f"pesos incompatíveis: missing={missing[:5]} unexpected={unexpected[:5]}")
    del net.enc_q
    net.dec.remove_weight_norm()
    net.flow.remove_weight_norm()
    return net.eval()


def export_synth(net, path, sid_default, meta, sr=40000, hop=400):
    """hop = produto de upsample_rates (amostras por frame de 10 ms): 400 em 40 kHz, 480 em 48 kHz."""
    if sr != hop * 100:
        raise SystemExit(f"taxa {sr} Hz incompatível com hop {hop} (esperado frames de 10 ms)")
    model = RvcInfer(net).eval()
    T = 200
    phone = torch.randn(1, T, 768)
    lengths = torch.tensor([T], dtype=torch.int64)
    pitch = torch.randint(1, 255, (1, T), dtype=torch.int64)
    nsff0 = torch.full((1, T), 180.0)  # tudo vozeado: ruído interno do SineGen fica mínimo
    sid = torch.tensor([sid_default], dtype=torch.int64)
    rnd = torch.randn(1, 192, T)
    skip = torch.tensor([0], dtype=torch.int64)
    ret = torch.tensor([T], dtype=torch.int64)
    ph0 = torch.zeros(1)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    torch.onnx.export(
        model, (phone, lengths, pitch, nsff0, sid, rnd, skip, ret, ph0), path, dynamo=False, opset_version=17,
        input_names=["phone", "phone_lengths", "pitch", "pitchf", "sid", "rnd", "skip_head", "return_length", "phase0"],
        output_names=["audio"],
        dynamic_axes={"phone": {1: "T"}, "pitch": {1: "T"}, "pitchf": {1: "T"}, "rnd": {2: "T"}, "audio": {2: "S"}},
    )
    # formato declarado no próprio grafo: a importação pelo app lê daqui (o voice.json não acompanha o .onnx)
    proto = onnx.load(path)
    for k, v in (("voxium.sample_rate", sr), ("voxium.hop", hop)):
        proto.metadata_props.add(key=k, value=str(v))
    onnx.save(proto, path)
    with torch.no_grad():
        ref = model(phone, lengths, pitch, nsff0, sid, rnd, skip, ret, ph0).numpy().ravel()
    sess = ort.InferenceSession(path, providers=["CPUExecutionProvider"])
    base = {"phone": phone.numpy(), "phone_lengths": lengths.numpy(), "pitch": pitch.numpy(),
            "pitchf": nsff0.numpy(), "sid": sid.numpy(), "rnd": rnd.numpy()}
    got = sess.run(None, dict(base, skip_head=skip.numpy(), return_length=ret.numpy(), phase0=ph0.numpy()))[0].ravel()
    # trecho [150,180) gerado sozinho com a fase absoluta do frame 150 deve coincidir com o mesmo trecho da geração
    # inteira (fonte harmônica contínua); o miolo evita as bordas do decoder
    ph150 = np.array([(150 * 180.0 / 100) % 1.0], dtype=np.float32)
    part = sess.run(None, dict(base, skip_head=np.array([150]), return_length=np.array([30]), phase0=ph150))[0].ravel()
    if part.size != 30 * hop:
        raise RuntimeError(f"skip_head/return_length incorreto: {part.size}")
    mid = slice(10 * hop, 20 * hop)
    pc = float(np.corrcoef(part[mid], got[150 * hop:180 * hop][mid])[0, 1])
    print(f"  continuidade de fase (trecho isolado x geração inteira): corr={pc:.3f}")
    if pc < 0.9:
        raise RuntimeError("fase da fonte harmônica não é contínua entre chamadas")
    corr = float(np.corrcoef(ref, got)[0, 1])
    print(f"  {os.path.basename(os.path.dirname(path))}: samples={got.size} (esperado {T * hop}) corr(torch,onnx)={corr:.5f}")
    if got.size != T * hop or corr < 0.99:
        raise RuntimeError("validação ONNX falhou")
    meta = dict(meta, streaming=True, sample_rate=sr, hop=hop, feature_dim=768, version="v2", f0=True,
                onnx_sha256=sha256(path), validation_corr=round(corr, 5))
    with open(os.path.join(os.path.dirname(path), "voice.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, indent=2, ensure_ascii=False)


def export_contentvec():
    from transformers import HubertModel

    class CV(torch.nn.Module):
        def __init__(self):
            super().__init__()
            self.m = HubertModel.from_pretrained(os.path.join(SRC, "hubert_base"), attn_implementation="eager").float().eval()

        def forward(self, audio):
            return self.m(input_values=audio).last_hidden_state

    model = CV().eval()
    x = torch.randn(1, 16000) * 0.1
    path = os.path.join(OUT, "contentvec.onnx")
    torch.onnx.export(model, (x,), path, dynamo=False, opset_version=17, input_names=["audio"], output_names=["feats"],
                      dynamic_axes={"audio": {1: "T"}, "feats": {1: "F"}})
    with torch.no_grad():
        ref = model(x).numpy()
    sess = ort.InferenceSession(path, providers=["CPUExecutionProvider"])
    x2 = torch.randn(1, 24000) * 0.1  # outro comprimento: confirma eixo dinâmico
    got = sess.run(None, {"audio": x.numpy()})[0]
    got2 = sess.run(None, {"audio": x2.numpy()})[0]
    err = float(np.abs(ref - got).max())
    print(f"  contentvec: shape={got.shape} shape(1.5s)={got2.shape} max|torch-onnx|={err:.2e}")
    if got.shape != (1, 49, 768) or got2.shape[1] != 74 or err > 1e-3:
        raise RuntimeError("validação ContentVec falhou")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skip-contentvec", action="store_true")
    # 0–31: timbres originais (chaves salvas nas configurações). 95…15: femininos escolhidos entre os 109 por UTMOS,
    # WER e diversidade acústica (TEST_REPORT §8); entram no fim para não mudar as chaves existentes.
    ap.add_argument("--speakers", default="0,4,9,13,20,31,95,88,86,5,14,15")
    ap.add_argument("--speaker-names", default=",,,,,,Feminina 95,Feminina 88,Feminina 86,Feminina 5,Feminina 14,Feminina 15",
                    help="nomes exibidos na ordem de --speakers; vazio = nome numerado")
    ap.add_argument("--convert", help="modelo RVC v2 (.pth) do usuário a converter")
    ap.add_argument("--name", help="nome da voz convertida")
    ap.add_argument("--license", help="licença do modelo convertido (vai para voice.json)")
    ap.add_argument("--source", help="origem do modelo convertido (vai para voice.json)")
    a = ap.parse_args()
    torch.manual_seed(0)

    if a.convert:
        ck = torch.load(a.convert, map_location="cpu", weights_only=True)  # carregador seguro: sem execução de código
        cfg_list = ck["config"]
        keys = list(V2_40K.keys())
        cfg = dict(zip(keys, cfg_list[:17] + [cfg_list[-1]]))
        if ck.get("version", "v1") != "v2" or not ck.get("f0", 1):
            raise SystemExit("apenas modelos RVC v2 com F0 são suportados nesta versão")
        net = load_synth(ck["weight"], cfg)
        name = a.name or os.path.splitext(os.path.basename(a.convert))[0]
        sr = cfg["sr"]  # o RVC grava ora número (48000), ora rótulo ("48k")
        sr = {"32k": 32000, "40k": 40000, "48k": 48000}.get(sr, sr) if isinstance(sr, str) else sr
        try:
            sr = int(sr)
        except ValueError:
            raise SystemExit(f"taxa de amostragem desconhecida no checkpoint: {cfg['sr']!r}")
        hop = int(np.prod(cfg["upsample_rates"]))
        export_synth(net, os.path.join(OUT, "voices", name, "model.onnx"), 0,
                     dict(name=name, speaker_id=0, source=a.source or os.path.basename(a.convert),
                          license=a.license or "ver origem do modelo"), sr=sr, hop=hop)
        return

    if not a.skip_contentvec:
        export_contentvec()
    shutil.copyfile(os.path.join(SRC, "rmvpe.onnx"), os.path.join(OUT, "rmvpe.onnx"))
    print("  rmvpe.onnx copiado")

    ck = torch.load(os.path.join(SRC, "pretrained_v2", "f0G40k.pth"), map_location="cpu", weights_only=True)
    net = load_synth(ck["model"], V2_40K)
    path = os.path.join(OUT, "voices", "voxium-base", "model.onnx")
    spk = [int(s) for s in a.speakers.split(",")]
    names = a.speaker_names.split(",")
    if len(names) != len(spk):
        raise SystemExit("--speaker-names precisa ter um item por timbre de --speakers")
    export_synth(net, path, spk[0], dict(
        name="Voxium Base", speaker_id=spk[0], speakers=spk, speaker_names=names,
        source="RVC-Project pretrained_v2/f0G40k.pth (lj1995/VoiceConversionWebUI)", license="MIT"))


if __name__ == "__main__":
    main()
