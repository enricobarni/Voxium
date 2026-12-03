# Benchmarks — Voxium 0.1.0

Máquina: Intel Core i5-13420H (8 núcleos / 12 threads), 32 GB RAM, Intel UHD Graphics (integrada), Windows 11
26200, sem GPU dedicada. Microfone Intel Smart Sound (48 kHz), saída Senary Audio (48 kHz). Sem cabo virtual.
Medido em 2026-12-03 com o executável **publicado** (`dist\Voxium\voxium-cli.exe`, Release, win-x64 autocontido).

Entrada: `tests/fixtures/speech16k.wav` (fala pt-BR sintetizada, 9,9 s), processada bloco a bloco como no
streaming real. Voz `voxium-base`, speaker 0. Threads de CPU: 6 (padrão = núcleos lógicos / 2).
Comando: `voxium-cli bench --in tests\fixtures\speech16k.wav <opções>`. O primeiro bloco (aquecimento) é descartado.

## Inferência por bloco

| Configuração | Bloco | Conteúdo | F0 | Síntese | Total p50 | Total p95 | RTF p50 | CPU do processo | RAM (WS) |
|---|---|---|---|---|---|---|---|---|---|
| CPU · Equilibrado · RMVPE | 300 ms | 42,2 ms | 25,9 ms | 117,1 ms | **186,7 ms** | 199,5 ms | 0,62 | 37 % | 956 MB |
| CPU · Baixa latência · RMVPE | 200 ms | 37,2 ms | 26,6 ms | 94,5 ms | 159,6 ms | 182,6 ms | 0,80 | 37 % | 945 MB |
| CPU · Qualidade · RMVPE | 500 ms | 63,4 ms | 41,8 ms | 205,6 ms | 316,9 ms | 386,7 ms | 0,63 | 36 % | 1001 MB |
| CPU · Baixa latência · YIN | 200 ms | 37,7 ms | 2,5 ms | 96,5 ms | **137,4 ms** | 154,1 ms | 0,69 | 36 % | 940 MB |
| DirectML (Intel UHD) · Equilibrado | 300 ms | 66,3 ms | 97,9 ms | 234,2 ms | 403,1 ms | 414,1 ms | **1,34** ✗ | 1 % | 1311 MB |

RTF = tempo de inferência ÷ duração do bloco; < 1 significa que acompanha o tempo real. Na GPU integrada o DirectML
**não** acompanha o tempo real (RTF 1,34), por isso "Automático" usa CPU e o botão **Calibrar** mede os dois
backends na máquina do usuário. GPUs dedicadas não foram medidas (indisponíveis).

### Otimização decisiva: spin-wait do ONNX Runtime

Com o padrão do ORT (threads ociosas em espera ativa), três sessões em sequência disputavam núcleos:
p95 **778 ms**, CPU 94 %. Com `session.intra_op.allow_spinning = 0` e `inter_op.allow_spinning = 0`
(`OrtSessionFactory.cs`): p95 **208 ms**, CPU 36 % — medido no mesmo bloco de 300 ms.

## Latência ponta a ponta — medida pelo microfone virtual

Medição real com VB-CABLE 4.6 (instalado em 2026-12-03): o Voxium toca a fala de referência convertida em
`CABLE Input`; um gravador captura `CABLE Output` (o mesmo endpoint WASAPI que Discord/OBS leem). O atraso é o pico
da correlação cruzada entre os envelopes de energia da entrada e do sinal recebido (teste
`VirtualCableEndToEndTests`, perfil Equilibrado, CPU 6 threads, porta de ruído ligada).

| Versão | Atraso medido | Estimativa exibida no app | Cortes (underruns) em ~24 s | Tom recebido |
|---|---|---|---|---|
| v0.1.0 (fila até 1,5 bloco; silêncio entregue na hora) | **900 ms** | 470 ms (subestimava: ignorava a fila) | 12 | +2 cents |
| + fila até 1 bloco + 80 ms | 750–760 ms | 641–644 ms | 11–15 | +6 a +9 cents |
| + atraso constante nos blocos silenciosos | 790–800 ms¹ | 665–690 ms | 1–2 | 0 a +3 cents |
| + t0 da medição corrigido (3 execuções) | 710–730 ms | 644–689 ms | 2 no aquecimento, 0–1 em regime | +3 a +4 cents |
| + lookahead 120 ms, folga de 80 ms contra jitter, aquecimento do modelo (atual; 3 execuções cada) | **880–890 ms** (voz base 40 kHz); 900–930 ms (voz 48 kHz) | 822–853 ms | 1 no aquecimento, **0 em regime** | — |

Composição atual: bloco 300 + janelas 60 + lookahead 120 (algorítmica 480) + inferência ~260 + fila de saída
40–60 + buffers WASAPI 60 ≈ 840–860 ms estimados; os ~60 ms restantes são do lado de quem recebe (buffer do cabo e
da captura) e não são visíveis ao Voxium. A troca (+~190 ms) compra voz mais natural (lookahead) e o fim dos
cortes por jitter (folga); ver `TEST_REPORT.md` §7.

**Cortes com a voz feminina 48 kHz** (60 s de fala humana pelo cabo, `voxium-cli live`): antes, 2–4 cortes em
regime por minuto sem nenhum bloco atrasado — a fila de saída ficava em ~0 ms porque o pré-buffer era por contagem e
um bloco inteiro de 300 ms já o satisfazia; qualquer inferência 20–40 ms mais lenta que a anterior virava buraco.
Depois (entrega em fase constante + pré-buffer por tempo + aquecimento): 0 cortes em regime em 4 execuções.

¹ As linhas anteriores mediam o atraso a partir da chamada `Start` (que inclui abrir os dispositivos, ~80 ms);
a revisão independente apontou o viés e o teste passou a usar o instante do primeiro quadro entregue. As diferenças
entre versões continuam válidas (mesmo viés em todas), os valores absolutos corretos são os da última linha. Perfil Baixa latência + YIN reduz ~150 ms.

Descoberta da medição: com a porta de ruído ligada, blocos silenciosos (sem inferência) saíam ~200 ms antes dos
blocos com voz; na volta da fala a fila esvaziava e o áudio cortava (21 cortes em 40 s com fala intercalada).
Correção: blocos silenciosos são entregues com o mesmo atraso (p95 recente da inferência) — 21 → 4 cortes em 40 s,
todos no aquecimento.

## Inicialização

| Etapa | Tempo |
|---|---|
| Janela renderizada (`content rendered`, log do app) | ~0,5 s após o início do processo |
| Carga dos 3 modelos ONNX na CPU | 1,5–1,8 s |
| Carga em DirectML | ~1,5–3,4 s |
| `Voxium.exe --selftest` completo (inclui 1 inferência) | ~2,5 s |
| Distribuição | ZIP 735 MB (`Voxium.exe` 171 MB autocontido + modelos ~850 MB) |

## Qualidade

Medida por testes automatizados (ver `TEST_REPORT.md`), não por avaliação subjetiva:

- Mel do RMVPE vs referência Python: erro absoluto médio < 1e-3.
- ContentVec ONNX vs PyTorch: similaridade de cosseno > 0,999 por quadro.
- F0 RMVPE vs referência: mediana dentro de 1 cent.
- Conversão em streaming preserva a melodia: F0 da saída segue a entrada transposta em 0, +5 e −4 semitons
  (erro mediano < 50 cents) e o conteúdo (correlação de envelope) é preservado.
- Sem cliques na troca bypass ↔ conversão (crossfade; teste de descontinuidade).

## Estabilidade

Motor ao vivo com microfone real (`voxium-cli live --mute --nogate`): porta de ruído desligada para forçar
inferência em **todos** os blocos (pior caso), perfil Equilibrado, CPU 6 threads, saída muda.

| Execução | Duração | Blocos | Atrasados | Inferência p95 | Buffer de saída | Underruns | Exit |
|---|---|---|---|---|---|---|---|
| Limpa (exe do ZIP extraído, máquina ociosa) | 180 s | 610 | **0** | 216 ms | 300 ms estável | 4 (todos no aquecimento) | 0 |
| Com carga concorrente (builds .NET + revisão rodando ao mesmo tempo) | 600 s | 2024 | 113 (5,6 %) | 219–290 ms | 300 ms estável | 22 | 0 |

Leitura: sem disputa de CPU o motor sustenta o tempo real sem atrasos; o controle de deriva mantém a fila de
saída constante (sem latência crescente ao longo de 10 min). Sob carga pesada de CPU de outros processos aparecem
blocos atrasados e underruns — use o perfil Baixa latência + YIN em máquinas mais fracas ou ocupadas.
Logs: saída integral do CLI, um registro por segundo (não versionados).

## Sem GPU

Todos os números de CPU acima já são de uma máquina sem GPU dedicada; o Voxium funciona sem GPU.

## Não medido

- Comparação com o aplicativo original (não instalado; não executamos componentes protegidos).
- Discord (verificação manual pelo usuário: sem ferramenta de controle de tela na sessão; ver README).
- GPUs NVIDIA/AMD dedicadas.
