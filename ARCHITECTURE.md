# Arquitetura do Voxium

## 1. Requisitos que orientam o desenho

| Requisito | Origem | Consequência |
|---|---|---|
| Conversão de voz em tempo real, local | objetivo do projeto; original roda local [H] | pipeline em blocos com contexto, sem rede |
| Funcionar sem GPU dedicada | máquina de referência: i5-13420H + Intel UHD, sem CUDA | CPU como alvo de primeira classe; GPU via DirectML (Intel/AMD/NVIDIA) |
| Baixa latência | uso em jogos/Discord | thread de áudio dedicada (MMCSS), decoder só do bloco novo, SOLA |
| Independência do original | ética/legal | nenhum binário, modelo, asset ou endpoint do original |
| Privacidade | original coleta serial da placa-mãe e exige conta | 100% offline, sem conta, sem telemetria |
| Modularidade | manutenção | UI, motor de áudio e motor de IA em assemblies separados com contratos pequenos |

## 2. Visão geral

```
┌──────────────────────────── Voxium.App (WPF, MVVM) ─────────────────────────────┐
│  Vozes · Soundboard · Gravação · Configurações · medidores · atalhos globais     │
└───────────────┬─────────────────────────────────────────────────────────────────┘
                │ VoxiumEngine (fachada: Start/Stop, parâmetros, eventos de métricas)
┌───────────────▼──────────── Voxium.Audio (NAudio/WASAPI) ───────────────────────┐
│ WasapiCapture ─► Ring(48k) ─► [Thread "Voxium DSP" MMCSS Pro Audio]              │
│                                 │ resample 48k→16k                                │
│                                 │ pré: HPF 80 Hz · noise gate · ganho de entrada  │
│                                 │ IVoiceConverter.Process(bloco 16k) ──────────┐  │
│                                 │ pós: EQ shelf · reverb · ganho · mix soundboard│ │
│                                 ▼                                             │  │
│              Ring(saída) ─► WasapiOut "microfone virtual" (cabo virtual)       │  │
│              Ring(monitor) ─► WasapiOut "monitor/earback" (fone)               │  │
│              Recorder (WAV)                                                    │  │
└────────────────────────────────────────────────────────────────────────────────┼──┘
┌──────────────────────────── Voxium.Inference (ONNX Runtime) ────────────────────▼──┐
│ RvcStreamingConverter                                                              │
│   janela = [contexto | bloco | SOLA]  @16 kHz                                      │
│   ContentVec.onnx  → feats 50 fps ×2 → 100 fps                                     │
│   F0: RMVPE.onnx (mel 128) ou YIN (C#, modo leve)  → semitons → pitch/pitchf       │
│   RVC synth.onnx (enc_p+flow sobre contexto; decoder só [skip_head, +len]) → 40 kHz│
│   resample 40k→16k/48k · SOLA (correlação normalizada + crossfade Hann)            │
└────────────────────────────────────────────────────────────────────────────────────┘
┌──────────────────────────── Voxium.Core (net10.0, sem dependência de SO) ──────────┐
│ DSP: FFT, Mel, YIN, Resampler sinc, Biquad, NoiseGate, Reverb, Sola, RingBuffer     │
│ Modelos: VoiceLibrary (voice.json), Settings (JSON), contratos IVoiceConverter      │
└────────────────────────────────────────────────────────────────────────────────────┘
Voxium.Cli: devices | convert (offline/streaming) | bench | selftest   (testes e benchmarks reproduzíveis)
tools/model-prep (Python, offline): baixa pesos MIT e exporta/valida ONNX; converte .pth do usuário.
```

## 3. Decisões (ADRs)

### ADR-001 — Linguagem/runtime: C# .NET 10 (LTS)
- **Alternativas**: Python (PyTorch, como RVC/w-okada); C++ (como o original); Rust (VC-RS-like).
- **Decisão**: .NET 10. Gera `Voxium.exe` nativo self-contained, sem GIL no caminho de áudio, WASAPI maduro via NAudio,
  ONNX Runtime oficial para C#, WPF para UI desktop. O SDK já está disponível na máquina; não há toolchain C++/Rust instalada.
- **Trade-off**: GC — mitigado com buffers pré-alocados e `GCSettings.LatencyMode = SustainedLowLatency`.

### ADR-002 — Modelo de conversão: RVC v2 (ContentVec 768 + F0 + NSF-HiFiGAN)
- **Alternativas** (pesquisa): RVC v2 (MIT, ecossistema enorme de modelos de usuário, qualidade alta);
  w-okada (cliente realtime MIT que roda RVC/so-vits/DDSP — referência de técnica, não dependência);
  LLVC (KoeAI, latência ~20 ms em CPU, mas um alvo por modelo e qualidade menor); so-vits-svc (licença AGPL, foco em canto);
  Seed-VC/OpenVoice (zero-shot, pesados para CPU em tempo real).
- **Decisão**: RVC v2 — equivale ao original (endpoints `/api/rvc`), roda em CPU com RTF≈0,6 medido, e permite importar
  modelos `.pth` de terceiros. Arquitetura `IVoiceConverter` permite adicionar LLVC depois (ROADMAP).
- **Índice FAISS** (retrieval) fora da v1: melhora timbre, mas adiciona dependência nativa; avaliado no ROADMAP.

### ADR-003 — Inferência: ONNX Runtime 1.24.4 com DirectML + CPU
- **Alternativas**: PyTorch/LibTorch (pesado, CUDA-centric); TensorRT (só NVIDIA); OpenVINO (só Intel); ONNX Runtime CUDA (só NVIDIA).
- **Decisão**: `Microsoft.ML.OnnxRuntime.DirectML` — um binário cobre GPUs Intel/AMD/NVIDIA (DirectX 12) e CPU.
  Seleção automática: tenta DirectML; se falhar ou for mais lento no autobenchmark, usa CPU.
- **Risco**: DirectML está em manutenção (último pacote 1.24.4; ORT base em 1.32). Migração prevista para Windows ML
  (mesma API ONNX Runtime) — isolada em `OrtSessionFactory`.

### ADR-004 — F0: RMVPE (padrão) + YIN (modo leve)
- RMVPE: robusto a ruído, padrão do RVC; 19 ms/640 ms em CPU medido. YIN em C#: sem modelo, <1 ms, útil em PCs fracos.

### ADR-005 — Streaming: janela com contexto + decoder parcial + SOLA
- Igual ao modo realtime do RVC: o encoder vê `contexto + bloco`, o decoder gera só o bloco (+ margem SOLA),
  o alinhamento SOLA escolhe o deslocamento de maior correlação normalizada e faz crossfade Hann.
- Silêncio (noise gate fechado) **pula a inferência** → economiza CPU.
- Parâmetros por perfil: *Baixa latência* (bloco 200 ms), *Equilibrado* (300 ms), *Qualidade* (500 ms); autocalibração mede RTF.

### ADR-006 — Microfone virtual: cabo virtual de terceiros (sem driver próprio)
- O original instala um driver kernel PortCls assinado (EV + atestação Microsoft). Um driver próprio exigiria certificado
  EV e assinatura da Microsoft — inviável aqui, e `bcdedit /set testsigning on` reduz a segurança do sistema.
- **Decisão**: o Voxium escreve no endpoint de render de qualquer cabo virtual (VB-CABLE, VoiceMeeter, Virtual Audio
  Driver open source), detecta-o por nome e orienta o usuário. Nenhuma instalação automática de driver.

### ADR-007 — Privacidade e segurança
- Sem rede em tempo de execução, sem conta, sem telemetria, sem leitura de identificadores de hardware.
- Modelos importados: aceitos apenas `.onnx` (dados, não código). Conversão de `.pth` é offline, com `torch.load(weights_only=True)`.
- Configurações em `%APPDATA%\Voxium`; nenhum privilégio de administrador.

### ADR-008 — UI: WPF com tema próprio
- WPF vem no SDK, é estável e de baixo consumo. Identidade visual Voxium: escuro grafite/índigo com acento "aurora" verde-água; tipografia Segoe UI Variable. Nenhum asset do original.

### ADR-009 — Empacotamento
- `dotnet publish` self-contained single-file `Voxium.exe` (win-x64) + `models/`. Distribuição em ZIP portátil e script
  de instalação por usuário (sem admin). Scripts em `build/`.

## 4. Threads e tempo real

| Thread | Prioridade | Trabalho | Regra |
|---|---|---|---|
| Captura WASAPI | do NAudio (evento) | copia PCM para ring de entrada | sem alocação, sem lock bloqueante |
| Voxium DSP | MMCSS "Pro Audio" | resample, DSP, inferência, SOLA | buffers pré-alocados |
| Render WASAPI (×2) | do NAudio | lê rings de saída/monitor | underrun → silêncio + contador |
| UI | normal | lê métricas (10 Hz) | nunca chama inferência |

## 5. Formatos

- `models/voices/<id>/voice.json`: `{name, speaker_id, speakers[], speaker_names[]?, sample_rate, hop, feature_dim, version, f0, streaming, onnx_sha256, license, source}`
- `models/voices/<id>/model.onnx`: entradas `phone[1,T,768] phone_lengths[1] pitch[1,T] i64 pitchf[1,T] sid[1] rnd[1,192,T] skip_head[1] return_length[1]` → `audio[1,1,return_length*hop]`
- `%APPDATA%\Voxium\settings.json`: dispositivos, perfil, efeitos, atalhos, voz atual.

## 6. Diferenças em relação ao original (resumo)

Ver `FEATURES.md` e `README.md#limitações`: sem driver próprio, sem loja/conta/nuvem, sem clonagem em servidor,
sem transcrição (ainda), modelos abertos em vez de vozes proprietárias.
