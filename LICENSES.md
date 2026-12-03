# Licenças e dependências

O código-fonte do Voxium é licenciado sob **MIT** (`LICENSE`). Nenhum código, modelo, asset ou marca da aplicação
original (Dubbing AI / HALO INTERACTIVE PTE. LTD.) é incluído ou redistribuído.

## Dependências de execução (distribuídas com Voxium.exe)

| Componente | Versão | Licença | Uso |
|---|---|---|---|
| .NET Runtime / WPF | 10.0 | MIT | runtime e UI (self-contained) |
| Microsoft.ML.OnnxRuntime.DirectML | 1.24.4 | MIT | inferência CPU/GPU |
| DirectML.dll (redistribuível) | via pacote acima | Microsoft DirectML redistributable license | aceleração GPU |
| NAudio (NAudio.Wasapi, NAudio.Core) | 3.3.0 | MIT | WASAPI captura/render, leitura de MP3/WAV |

## Modelos (distribuídos em `models/`)

| Modelo | Origem | Licença |
|---|---|---|
| `contentvec.onnx` | exportado de `hubert_base` do repositório HF `lj1995/VoiceConversionWebUI` (rev. `e6d0c1a1`), ContentVec (auspicious3000/contentvec) | MIT |
| `rmvpe.onnx` | `lj1995/VoiceConversionWebUI` (rev. `e6d0c1a1`), RMVPE (Dream-High/RMVPE) | MIT (conforme cartão do repositório HF) |
| `voices/voxium-base/model.onnx` | exportado de `pretrained_v2/f0G40k.pth` do mesmo repositório (RVC-Project) | MIT |

Modelos de voz importados pelo usuário são de responsabilidade do usuário; o Voxium não baixa modelos de terceiros.

Vozes de terceiros avaliadas (não versionadas; entram num build local apenas se estiverem em `models/voices`,
e o `voice.json` de cada uma registra origem e licença):

| Voz | Origem | Licença |
|---|---|---|
| `feminina-narradora` | HF `7TearZZZ/RVC2_Female_Storytelling_Narrating_700_Epoch_RVC2` (rev. `20635b8`), RVC v2 48 kHz | MIT (cartão do repositório) |
| `feminina-us-1` | HF `Wismut/RVC_US_Female_1` (rev. `e75d780`), RVC v2 48 kHz | Apache-2.0 (cartão do repositório) |

## Ferramentas de desenvolvimento (não distribuídas)

| Componente | Licença | Uso |
|---|---|---|
| Código `infer/module/*` do RVC-Project (commit `81eed5e8`), em `tools/model-prep/rvc_pack` | MIT | definição da rede para exportação ONNX (modificações marcadas `[Voxium]`) |
| PyTorch, transformers, onnx, onnxruntime (Python) | BSD-3 / Apache-2.0 / MIT | exportação e validação |
| xUnit | Apache-2.0 | testes |

## Algoritmos implementados do zero (sem cópia de código)

FFT radix-2, banco Mel (fórmula HTK), YIN (de Cheveigné & Kawahara, 2002), resampler sinc janelado, biquads
(Robert Bristow-Johnson, Audio EQ Cookbook), reverb no estilo Freeverb (Jezar, domínio público), SOLA.

## Componentes do original observados e NÃO reutilizados

DuiLib, SDK proprietário Dubbing (Themida), Agora APM, SpeexDSP, STK, LAME, fdk-aac, libcurl, IXWebSocket, driver
DubbingAudio.sys, assets.pak, vc_model/*. Listados apenas como resultado da investigação.
