"""Ajuste fino RVC v2 40 kHz (CPU, fp32) a partir dos pré-treinados oficiais f0G40k/f0D40k (MIT).

Perdas e hiperparâmetros do train.py do RVC: mel L1 x45, KL x1, feature matching x2, LSGAN; AdamW 1e-4
(0.8, 0.99), decaimento 0,999875 por época, lote 4, segmento de 32 frames. Lê <--data>/data.pt de train_prep.py,
grava <--data>/<nome>_s<passo>.pth (formato de inferência do RVC) a cada --save-every passos e o estado completo
em state.pt: rodar de novo o mesmo comando retoma de onde parou.

Custo de referência (i5-13420H, 8 threads): ~6–8 s/passo; 2.400 passos ≈ 4,5 h. Depois, converta e importe:
  .venv\\Scripts\\python export_models.py --convert <data>\\<nome>_s2400.pth --name <nome> --license ... --source ...

Exemplo:  .venv\\Scripts\\python train_rvc.py --data ..\\..\\work\\ana --steps 2400 --save-every 400
"""
import argparse, json, os, random, time
import torch, librosa
import torch.nn.functional as F
from export_models import V2_40K, SRC
from rvc_pack.models import SynthesizerTrnMs768NSFsid, MultiPeriodDiscriminatorV2
from rvc_pack import commons

HOP, SEG, B, CROP = 400, 32, 4, 200  # CROP: até 2 s por item a cada passo (limita o custo do encoder)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--data", required=True, help="pasta com data.pt (saída de train_prep.py)")
    ap.add_argument("--steps", type=int, default=2400)
    ap.add_argument("--save-every", type=int, default=400)
    ap.add_argument("--threads", type=int, default=max(1, (os.cpu_count() or 4) * 2 // 3))
    ap.add_argument("--name", help="prefixo dos checkpoints (padrão: nome da pasta)")
    a = ap.parse_args()
    name = a.name or os.path.basename(os.path.abspath(a.data))
    torch.set_num_threads(a.threads)
    data = torch.load(os.path.join(a.data, "data.pt"), weights_only=True)
    melb = torch.from_numpy(librosa.filters.mel(sr=40000, n_fft=2048, n_mels=125, fmin=0, fmax=None)).float()
    mel_of_spec = lambda s: torch.log(torch.clamp(melb @ s, min=1e-5))

    def mel_of_wav(y):  # mesmo espectrograma do train_prep.py
        y = F.pad(y.unsqueeze(1), ((2048 - HOP) // 2, (2048 - HOP) // 2), mode="reflect").squeeze(1)
        s = torch.stft(y, 2048, HOP, 2048, torch.hann_window(2048), center=False, return_complex=True)
        return mel_of_spec(torch.sqrt(s.real ** 2 + s.imag ** 2 + 1e-6))

    G = SynthesizerTrnMs768NSFsid(**V2_40K, is_half=False); D = MultiPeriodDiscriminatorV2()
    oG = torch.optim.AdamW(G.parameters(), 1e-4, betas=(0.8, 0.99), eps=1e-9)
    oD = torch.optim.AdamW(D.parameters(), 1e-4, betas=(0.8, 0.99), eps=1e-9)
    state, step = os.path.join(a.data, "state.pt"), 0
    if os.path.exists(state):
        st = torch.load(state, weights_only=True)
        G.load_state_dict(st["G"]); D.load_state_dict(st["D"]); oG.load_state_dict(st["oG"]); oD.load_state_dict(st["oD"])
        step = st["step"]; print("retomando do passo", step)
    else:
        pg, pd = os.path.join(SRC, "pretrained_v2", "f0G40k.pth"), os.path.join(SRC, "pretrained_v2", "f0D40k.pth")
        for p in (pg, pd):
            if not os.path.exists(p):
                raise SystemExit(f"{p} ausente: rode fetch_models.py")
        G.load_state_dict(torch.load(pg, map_location="cpu", weights_only=True)["model"], strict=True)
        D.load_state_dict(torch.load(pd, map_location="cpu", weights_only=True)["model"], strict=True)
    torch.manual_seed(1234 + step); random.seed(1234 + step)  # retomada não repete a sequência de lotes já vista
    per_epoch = max(1, len(data) // B)
    for o in (oG, oD):
        for gr in o.param_groups: gr["lr"] = 1e-4 * 0.999875 ** (step // per_epoch)

    def batch():
        out = []
        for it in random.sample(data, B):
            T = it["spec"].shape[1]; s0 = random.randint(0, max(0, T - CROP)); s1 = min(T, s0 + CROP)
            out.append(dict(spec=it["spec"][:, s0:s1], phone=it["phone"][s0:s1], pitch=it["pitch"][s0:s1],
                            pitchf=it["pitchf"][s0:s1], wav=it["wav"][s0 * HOP:s1 * HOP]))
        L = max(o["spec"].shape[1] for o in out)
        last = lambda x, n: F.pad(x, (0, n - x.shape[-1]))
        return (torch.stack([F.pad(o["phone"], (0, 0, 0, L - o["phone"].shape[0])) for o in out]),
                torch.tensor([o["spec"].shape[1] for o in out]),
                torch.stack([last(o["pitch"], L) for o in out]), torch.stack([last(o["pitchf"], L) for o in out]),
                torch.stack([last(o["spec"], L) for o in out]), torch.stack([last(o["wav"], L * HOP) for o in out]).unsqueeze(1))

    def save_small(path):  # formato de inferência do RVC, aceito por export_models.py --convert
        sd = {k: v.clone() for k, v in G.state_dict().items() if not k.startswith("enc_q")}
        torch.save({"weight": sd, "config": list(V2_40K.values()), "sr": "40k", "f0": 1, "version": "v2",
                    "info": f"{name} passo {step}"}, path)

    G.train(); D.train(); t0 = time.time(); acc = []
    while step < a.steps:
        phone, plen, pitch, pitchf, spec, wav = batch()
        sid = torch.zeros(B, dtype=torch.long)
        y_hat, ids, _, z_mask, (_, z_p, m_p, logs_p, _, logs_q) = G(phone, plen, pitch, pitchf, spec, plen, sid)
        y = commons.slice_segments(wav, ids * HOP, SEG * HOP)
        y_mel = commons.slice_segments(mel_of_spec(spec), ids, SEG); y_hat_mel = mel_of_wav(y_hat.squeeze(1))
        rr, rg, _, _ = D(y, y_hat.detach())
        lD = sum(torch.mean((1 - r) ** 2) + torch.mean(g ** 2) for r, g in zip(rr, rg))
        oD.zero_grad(); lD.backward(); oD.step()
        rr, rg, fr, fg = D(y, y_hat)
        l_mel = F.l1_loss(y_mel, y_hat_mel) * 45
        l_kl = torch.sum((logs_p - logs_q - 0.5 + 0.5 * (z_p - m_p) ** 2 * torch.exp(-2 * logs_p)) * z_mask) / torch.sum(z_mask)
        l_fm = 2 * sum(torch.mean(torch.abs(r.detach() - g)) for xr, xg in zip(fr, fg) for r, g in zip(xr, xg))
        l_gen = sum(torch.mean((1 - g) ** 2) for g in rg)
        oG.zero_grad(); (l_gen + l_fm + l_mel + l_kl).backward(); oG.step()
        step += 1; acc.append([float(lD), float(l_gen), float(l_fm), float(l_mel), float(l_kl)])
        if step % per_epoch == 0:
            for o in (oG, oD):
                for gr in o.param_groups: gr["lr"] *= 0.999875
        if step % 25 == 0 or step == a.steps:
            m = [round(sum(c) / len(c), 3) for c in zip(*acc)]; acc = []
            print(json.dumps(dict(step=step, d=m[0], gen=m[1], fm=m[2], mel=m[3], kl=m[4], s=round(time.time() - t0, 1))), flush=True)
            t0 = time.time()
        if step % a.save_every == 0 or step == a.steps:
            save_small(os.path.join(a.data, f"{name}_s{step}.pth"))
            torch.save(dict(G=G.state_dict(), D=D.state_dict(), oG=oG.state_dict(), oD=oD.state_dict(), step=step), state + ".tmp")
            os.replace(state + ".tmp", state)
            print("salvo", step, flush=True)
    print("fim", step)


if __name__ == "__main__":
    main()
