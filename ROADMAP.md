# Roadmap de implementação

Cada marco termina com testes executados e evidências em `TEST_REPORT.md`/`BENCHMARKS.md`.

## M0 — Investigação e planejamento ✔
- Extração estática do instalador e documentação (`REVERSE_ENGINEERING.md`, `FEATURES.md`).
- Viabilidade medida: RTF≈0,6 em CPU para RVC v2 em blocos de 300 ms.

## M1 — Pipeline de modelos (tools/model-prep) ✔
- Baixar pesos MIT oficiais; exportar ContentVec e sintetizador RVC para ONNX com eixo dinâmico e decoder parcial.
- Validação numérica PyTorch × ONNX (ContentVec erro máx. 3e-5; sintetizador correlação > 0,999).
- Conversor de modelos `.pth` RVC v2 de usuário (carregamento seguro).

## M2 — Voxium.Core (DSP puro, testado)
- FFT radix-2, STFT/Mel (paridade com librosa htk), YIN, resampler sinc com estado, biquads RBJ, noise gate, reverb, SOLA, ring buffer SPSC.
- Testes unitários com sinais sintéticos (seno, chirp, ruído) e tolerâncias numéricas.

## M3 — Voxium.Inference
- `OrtSessionFactory` (DirectML → CPU), `ContentVecExtractor`, `RmvpeF0`, `RvcSynthesizer`, `RvcStreamingConverter`.
- Testes de integração com os modelos reais: paridade com o pipeline Python de referência; conversão offline de arquivo.

## M4 — Voxium.Audio + motor
- Enumeração WASAPI, captura, duas saídas (virtual + monitor), thread DSP com MMCSS, métricas (latência, RTF, underruns).
- Soundboard (mixagem), gravação WAV, bypass com crossfade, sons de liga/desliga próprios.
- Teste de streaming em tempo real simulado (relógio real, arquivo como entrada) com medição de latência por correlação.

## M5 — CLI e benchmarks
- `voxium-cli devices | convert | bench | selftest`; `BENCHMARKS.md` com CPU vs DirectML, perfis de latência, RAM, inicialização, estabilidade (execução prolongada).

## M6 — Voxium.App (WPF)
- Telas: Vozes (cartões, busca, importar), Soundboard, Gravação, Configurações (dispositivos, perfil, efeitos, F0, backend), barra inferior (liga/desliga, medidores, latência).
- Atalhos globais (liga/desliga, push-to-talk, vozes, sons); persistência; assistente de cabo virtual.

## M7 — Build e distribuição
- `build/build.ps1`: restore, testes, publish single-file, cópia de modelos, ZIP; `install.ps1` por usuário.
- Smoke test do `Voxium.exe` publicado (`--selftest`).

## Pós-v1 (priorizado)
1. Índice FAISS/retrieval (timbre mais fiel).
2. LLVC como conversor de ultra-baixa latência (`IVoiceConverter`).
3. Treino local de vozes (substitui a clonagem em nuvem do original).
4. Transcrição local (whisper) — equivalente a `IVoiceTranscribe`.
5. Migração DirectML → Windows ML; quantização INT8/FP16 com medição de qualidade.
6. Janela flutuante, mais idiomas, tema claro, iniciar com o Windows, filtro por tag, atalhos para trocar de voz.
7. Migrar `WasapiCapture`/`WasapiOut` (obsoletos no NAudio 3) para `WasapiRecorder`/`WasapiPlayer`.
8. AGC e supressão de ruído espectral; assistente de primeira execução para o cabo virtual.
9. Investigar a janela branca no modo de renderização por GPU do WPF (Intel UHD) para reativar a aceleração.

## Estado em 2026-12-03 (v0.1)
M0–M7 concluídos, salvo o teste com cabo virtual/Discord/OBS (sem driver instalado nesta máquina) — ver `TEST_REPORT.md`.
