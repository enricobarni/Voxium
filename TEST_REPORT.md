# Relatório de testes — Voxium 0.1.0

Data: 2026-12-03 · Máquina: i5-13420H, 32 GB, Intel UHD, Windows 11 26200, sem cabo virtual instalado.
Estados: **PASS** (executado, exit observado, resultado coerente) · **FAIL** · **BLOCKED** (impedido por ambiente ou
autorização) · **NOT_RUN** · **INCONCLUSIVE**. Nenhum mock substitui componente real: os testes usam os modelos
ONNX reais e, nos testes de dispositivo, o microfone e a saída reais da máquina.

## 1. Suíte automatizada

Comando (raiz do repositório): `dotnet test --project tests/Voxium.Tests -c Release` (executado por `build\build.ps1`).
Resultado: **60 aprovados, 0 falhas, 0 ignorados, exit 0** (inclui o teste ponta a ponta pelo cabo virtual).

| Grupo | Testes | O que prova |
|---|---|---|
| FFT, Mel, Pitch (`CoreDspTests`) | 7 | FFT = DFT ingênua; mel do RMVPE = referência Python (erro médio < 1e-3); fórmula `coarse` do RVC; decode RMVPE |
| Resampler | 3 | ≈ librosa; atenuação acima de Nyquist; streaming em pedaços aleatórios = offline |
| Filtros/efeitos | 5 | ganhos dos shelves; passa-altas; porta de ruído; reverb; soft-clip limitado |
| SOLA, RingBuffer, WAV | 5 | alinhamento de fase sem descontinuidade; SPSC concorrente preserva ordem; overflow contado; WAV PCM16 ida e volta |
| Configurações e vozes (`CoreModelTests`) | 5 | salvar/carregar; arquivo corrompido não derruba; **nulos e faixas normalizados**; perfis; varredura e importação de vozes |
| Inferência (`InferenceTests`) | 7 + teorias | ContentVec ONNX vs PyTorch (cos > 0,999); F0 RMVPE (< 1 cent); `skip_head`/`return_length`; rejeição de ONNX incompatível; silêncio pula inferência; conversão preserva F0 transposto 0/+5/−4 st (< 50 cents) e conteúdo |
| Tempo real (`RealtimePerformanceTests`) | 1 | processamento de blocos mais rápido que o tempo real na CPU |
| Pipeline (`PipelineTests`) | 4 | bypass com ganho unitário e ordem preservada; conversão em tempo simulado sem cliques na troca; soundboard (cue só no monitor); efeitos |
| Cabo virtual (`VirtualCableEndToEndTests`) | 1 | voz convertida chega por `CABLE Input → CABLE Output`: nível > −40 dBFS, correlação > 0,5, tom < 100 cents, atraso 100–1000 ms medido a partir do primeiro quadro entregue, **≤ 1 corte em regime** (2ª repetição), estimativa do app não subestima > 150 ms (ignorado sem VB-CABLE) |
| Dispositivos reais (`DeviceTests`) | 3 | enumeração com formatos; **motor ao vivo com microfone e saída reais**; **trocar threads recria as sessões ONNX** |
| Saída (`RingWaveProviderTests`) | 2 | descarte de excesso no consumidor, na taxa do dispositivo (96 kHz), preservando ordem; nada descartado dentro do limite |
| Atalhos (`HotkeyTests`) | 8 | gestos válidos; inválidos (`Ctrl+Foo`, só modificadores, vazio) retornam falso **sem exceção** |

Os testes em negrito são regressões dos achados da revisão independente (seção 4).

## 2. Funcionais e de distribuição

| Check | Comando / procedimento | Exit | Estado | Evidência |
|---|---|---|---|---|
| Build reproduzível | `powershell -ExecutionPolicy Bypass -File build\build.ps1` | 0 | PASS | testes 59/59 → publish → smoke → `dist\Voxium-0.1.0-win-x64.zip` (735 MB) + `SHA256SUMS.txt` |
| Smoke do exe publicado | `dist\Voxium\Voxium.exe --selftest` (dentro do build) | 0 | PASS | modelos, vozes, DirectML, inferência (bloco 300 ms), dispositivos: `SELFTEST OK` |
| ZIP independente do repositório | extrair o ZIP numa pasta nova e rodar `Voxium.exe --selftest` | 0 | PASS | usou `…\zipcheck\Voxium\models` |
| Instalar / desinstalar por usuário | `install.ps1 -Destination <tmp> -NoShortcut` → selftest do instalado → `uninstall.ps1` com voz importada (sem e com `-Force`) | 0 / 0 / erro / 0 | PASS | sem administrador; sem `-Force` lista a voz e não apaga; com `-Force` remove |
| Conversão de arquivo | `voxium-cli convert` (fala pt-BR, 0 e −5 st) | 0 | PASS | WAVs gerados e verificados pelos testes de F0/conteúdo |
| Motor ao vivo (microfone real) | `voxium-cli live --mute --nogate --seconds 180` (exe do ZIP) | 0 | PASS | 610 blocos, 0 atrasados, p95 216 ms, buffer estável (ver `BENCHMARKS.md`) |
| Estabilidade 10 min | `voxium-cli live --mute --nogate --seconds 600` | 0 | PASS | 2024 blocos, buffer estável; 5,6 % atrasados sob carga concorrente |
| UI (4 páginas) | abrir `Voxium.exe`, navegar via UI Automation, captura de tela, fechar | 0 | PASS | `docs/voxium-vozes.png`, `docs/voxium-configuracoes.png`; log `content rendered` em ~0,5 s |
| Funcionamento sem GPU | todos os checks acima na CPU | — | PASS | máquina sem GPU dedicada |
| Instalação do VB-CABLE 4.6 (autorizada pelo usuário) | `VBCABLE_Setup_x64.exe -i -h` (elevado, UAC aprovado pelo usuário) | 0 | PASS | pacote oficial `download.vb-audio.com`, SHA-256 `bc44e897…6eb90`; assinaturas Authenticode válidas (VB-Audio/Vincent Burel; catálogo Microsoft WHCP); endpoints OK sem reinício; dispositivos padrão do usuário inalterados |
| Microfone virtual ponta a ponta | `Voxium.Tests.exe -class Voxium.Tests.VirtualCableEndToEndTests` (3×) | 0 | PASS | −17,7 dBFS; tom +3/+4 cents; correlação 0,88–0,90; atraso **710–730 ms** (estimado 644–689); cortes: 2 no aquecimento, 0–1 em regime |
| OBS Studio 32.2.2 | perfil/coleção temporários com Mic/Aux = `CABLE Output`, `--startrecording`, Voxium transmitindo 25 s; análise do MP4 gravado | 0 | PASS | voz encontrada na gravação (correlação 0,88), −17,3 dBFS, tom +3 cents; configuração do OBS restaurada do backup (idêntica) |
| Discord 1.0.9270 | — | — | **NOT_RUN** | sem ferramenta de controle de tela na sessão; o Discord lê o mesmo endpoint WASAPI validado acima; passos manuais no README |
| Latência acústica (boca → app de destino) | — | — | **NOT_RUN** | o microfone da máquina capta ~−100 dB (mudo/bloqueado); medida a latência elétrica pelo cabo |
| Comparação com o aplicativo original | — | — | **NOT_RUN** | original não instalado; não executamos componentes protegidos (Themida, driver de kernel) |
| GPU dedicada (NVIDIA/AMD) | — | — | **NOT_RUN** | indisponível |

## 3. Defeitos encontrados e corrigidos durante a validação

| Defeito | Como apareceu | Causa | Correção | Verificação |
|---|---|---|---|---|
| Crash 0xC0000005 no exe publicado | smoke do build | `onnxruntime.dll` empacotada sem extração → carregada a 1.17 do Windows ML (System32) | `IncludeNativeLibrariesForSelfExtract`; build falha se a DLL ficar solta | smoke PASS |
| Janela branca | captura da UI | renderização WPF por GPU nesta máquina | renderização por software por padrão (`--gpu-ui` opcional) | captura PASS |
| ComboBox mostrando `AudioDeviceInfo { Id = … }` | captura da UI | template não repassava `ItemTemplateSelector` (`DisplayMemberPath`) | template corrigido | captura PASS |
| Microfonia sem cabo virtual | revisão da tela | saída padrão = alto-falantes | saída muda até o usuário escolher | revisão |
| Instalador não abria no PowerShell 5.1 | teste de instalação | `.ps1` UTF-8 sem BOM | scripts com BOM | install PASS |
| ZIP falhava no build | build completo | `tar` do Git no PATH | `System32\tar.exe` | build PASS |
| StopSounds deixava sons enfileirados tocarem | teste de pipeline (M4) | fila não era limpa | fila descartada | teste PASS |
| Latência exibida subestimada (470 vs 900 ms reais) | medição pelo cabo virtual | estimativa ignorava a fila de saída | fila medida (piso por ~1 s) somada à estimativa; teto da fila 1 bloco + 80 ms | E2E PASS (estimativa a ≤ 150 ms) |
| Cortes na volta da fala com a porta de ruído ligada | medição pelo cabo virtual | blocos silenciosos saíam ~200 ms antes dos com voz | atraso constante (p95 da inferência) nos silenciosos | 21 → 4 cortes em 40 s; E2E ≤ 1 em regime |
| Crash ao parar o motor durante inferência | teste de dispositivo (M4) | sessões liberadas antes da thread DSP sair | `Join` antes de liberar | teste PASS |

## 4. Revisão independente

Revisor em contexto separado (somente leitura) sobre a branch `feature/v0.1`. Achados confirmados por leitura de
código antes da correção:

| ID | Achado | Estado |
|---|---|---|
| P1-1 | trocar backend/threads não recriava as sessões ONNX | corrigido + teste `Restart_with_new_threads_recreates_inference_sessions` |
| P1-2 | limite de latência na taxa errada (descarte contínuo em 96 kHz) | corrigido + `RingWaveProviderTests` |
| P1-3 | atalho inválido lançava exceção (PTT a cada 100 ms) | corrigido + `HotkeyTests` |
| P2-4 | pedidos de reinício descartados durante carga | corrigido (reexecução pendente) |
| P2-5 | monitor indisponível impedia o início | corrigido (monitor opcional) |
| P2-6 | violação SPSC no descarte de latência | corrigido (descarte no consumidor) |
| P2-7 | exceção no loop DSP derrubaria o processo | corrigido (captura + status) |
| P2-8 | fechar durante carga podia liberar sessões em uso | corrigido (espera cargas pendentes; lock de ciclo de vida) |
| P2-9 | desinstalar apagava vozes importadas | mitigado (lista e exige `-Force`) |
| P2-10 | corrida na troca de F0 | corrigido (só a thread DSP grava `Params`) |
| P2-11 | erros de E/S e nulos nas configurações | corrigido + teste |
| P2-12 | docs citam o aplicativo original | decisão: mantidos — documentar a engenharia reversa é entregável pedido; nenhum código, modelo, marca ou asset do original é usado no produto |
| P3 | cue no microfone virtual; atalhos duplicados; atalho da Área de Trabalho alheio | corrigidos |
| P3 | PTT com granularidade de bloco; import assume 40 kHz | documentados no README |

Segunda rodada (ciclo 2/2, sobre o commit de correções): P1-1, P1-2/P2-6, P1-3, P2-4, P2-5, P2-7, P2-10 e P2-11
confirmados como resolvidos; nenhum P0/P1 aberto. Três P2 novos, todos corrigidos:

| ID | Achado | Estado |
|---|---|---|
| R2-1 | trocar de voz restaurava o F0 do último início, ignorando a escolha feita na UI | corrigido (`pipeline.F0 ?? opções`) |
| R2-2 | duas seleções de voz seguidas: Start/Dispose esperava só a última criação de conversor | corrigido (todas as criações pendentes são esperadas) |
| R2-3 | enum fora da faixa no settings.json derrubava a UI | corrigido + teste (`Load_normalizes_nulls_and_out_of_range_values`) |
| R2-P2-8 | lock de ciclo de vida pode congelar a UI até ~90 s no pior caso (Join 30 s + espera 60 s) ao fechar durante uma carga | aceito como limitação: sem deadlock; só ocorre com inferência travada |

Revisão da etapa do cabo virtual (branch `feature/virtual-cable-e2e`): sem P0. Corrigidos: P1 — `Join` em
thread de entrada nunca iniciada se `Start` falhasse; P2 — t0 do teste incluía a abertura de dispositivos (~80 ms);
P2 — `HoldMs` caía no máximo da janela e não era limpo ao trocar de voz. Não corrigidos (registrados):

| ID | Achado | Decisão |
|---|---|---|
| P2 | após uma inferência muito atrasada (~600 ms), 2 blocos saem de uma vez e o teto de 1 bloco + 80 ms descarta ~220 ms de fala antiga | aceito: troca deliberada de latência por descarte só em picos raros (0–1 bloco atrasado por execução); melhoria futura: `Pump` entre blocos |
| P2 | a estimativa ainda fica 40–70 ms abaixo do real (lado do receptor) | documentado no BENCHMARKS |
| P3 | piso da fila subestima por ~1 s logo após início/underrun; `InferenceMs` passa a incluir a espera dos blocos silenciosos | aceito; só afeta o número exibido por 1 s |

## 5. Verificação independente

Agente verificador em contexto separado, comandos literais a partir de `C:\Voxium`, HEAD `9009ff9`:

| Critério | Exit | Estado | Linha-chave |
|---|---|---|---|
| árvore limpa | — | PASS | 0 arquivos alterados |
| `dotnet build Voxium.slnx -c Release` | 0 | PASS | 0 avisos, 0 erros |
| `dotnet test --project tests/Voxium.Tests -c Release` | 0 | PASS | 59 aprovados, 0 falhas |
| `dist\Voxium\Voxium.exe --selftest` | 0 | PASS | `SELFTEST OK` |
| `voxium-cli bench --in tests\fixtures\speech16k.wav` | 0 | PASS | RTF p50 0,679 |
| hash do exe = `SHA256SUMS.txt` | — | PASS | iguais |

Após as correções da segunda rodada: `dotnet test` 59/59 exit 0 e `build\build.ps1 -SkipTests` exit 0
(`SELFTEST OK`, ZIP regenerado; `Voxium.exe` SHA-256 `e0754bd4…3884004`).

## 6. Vozes femininas de terceiros (avaliação objetiva, 2026-12-03)

Entrada masculina sintetizada (SAPI "David", F0 ~87 Hz) convertida com `voxium-cli convert` (mesmo motor do app).
Referências: David (masculina) e Zira (feminina) falando o mesmo texto. Métricas: P(feminino) de dois
classificadores wav2vec2 independentes (A = `alefiury/wav2vec2-large-xlsr-53-gender-recognition-librispeech`,
B = `prithivMLmods/Common-Voice-Gender-Detection`, ambos Apache-2.0), F0 pelo RMVPE, formantes F2/F3 por LPC e
WER do reconhecedor en-US do Windows em dois textos (o reconhecedor erra 11–22% até nas vozes TTS originais).

| Voz | P(fem) A / B | F0 (Hz) | F2 / F3 (Hz) | WER texto 1 / 2 |
|---|---|---|---|---|
| David (entrada) | 0,001 / 0,001 | 87 | 1430–1553 / 2431–2451 | 5% / 11% |
| Zira (referência feminina) | 0,999 / 0,99 | 174–176 | 1811–1936 / 3106–3116 | 16% / 22% |
| feminina-narradora, +8…+12 st | 0,999 / 0,996 | 136–176 | 1853–2075 / 3003–3066 | 11–27% / 43–46% |
| feminina-us-1, +8 st | 0,999 / 0,996 | 138–141 | 1676–1897 / 2930–2938 | 16% / 35% |
| Voxium Base timbres 4 e 31, +12 st | 0,999 / 0,988 | 172–176 | 1652–1851 / 2837–2916 | 3% / 11–14% |

Leitura: as duas vozes de terceiros tornam o timbre feminino (formantes no nível da referência, classificadas
como femininas até com tom 0), ao custo de inteligibilidade menor. O caminho 48 kHz do motor foi conferido:
duração da saída igual à da entrada e F0 de saída = entrada + transposição (88,7 Hz com 0 st; 176 Hz com +12 st).
Custo: síntese 48 kHz ~20% mais lenta (total por bloco +12–16%) medido alternando as vozes na mesma condição.
Qualidade perceptual não foi avaliada por ouvintes.

## 7. Naturalidade e cortes (2026-12-03)

**Método.** Entrada de fala humana masculina (LibriSpeech dev-clean, locutor 1272, CC-BY 4.0; conjuntos de 6 e 20
frases com transcrição). Voz `feminina-narradora`, +10 semitons. Métricas: UTMOS22 strong (preditor de MOS de
naturalidade, `prj-beatrice/utmos22-torch-native`, MIT; código remoto lido antes de executar), WER pelo Whisper
base.en contra a transcrição, P(feminino) por dois classificadores. **Referência ("outro software")**: o pipeline
oficial de inferência do RVC (WebUI/Applio) reimplementado em Python sobre os mesmos ONNX de ContentVec/RMVPE —
frase inteira de uma vez, opcionalmente com índice FAISS (`index_rate` 0,75, `protect` 0,33).

| Sistema (20 frases) | UTMOS ↑ | WER ↓ |
|---|---|---|
| Fala humana original | — (3,83 no conjunto de 6) | 5,3% (6 frases) |
| Referência RVC, frase inteira | 4,18 | 7,6% |
| Referência + índice | 4,22 | 7,0% |
| Voxium antes (Equilibrado) | 3,61 | 12,8% |
| + lookahead 80 ms | 3,67 | 10,5% |
| **+ lookahead 120 ms + fonte/ruído coerentes (Equilibrado atual)** | **3,76** | 10,8% |
| **Qualidade atual (bloco 500 + lookahead 120)** | **3,93** | 11,4% |
| Equilibrado com contexto 250 ms (descartado) | 3,70 | 13,4% |

**Diagnóstico** (emulação em Python, 6 frases): features ContentVec/F0 calculadas na janela de streaming têm
cosseno 0,12 / 0,47 / 0,66 com as da frase inteira a 0 / 20 / 40 ms da borda direita (0,8 a partir de ~140 ms;
F0 erra 28 cents na borda). Features por janela sem lookahead: UTMOS 3,06; com 120 ms: 4,12. Síntese por blocos
com features ideais: 3,73; com fase da fonte harmônica contínua: 3,98 (o NSF recomeçava a fase e sorteava a fase
dos harmônicos a cada chamada). No motor C# o SOLA já compensa parte da defasagem, então a fase coerente rende pouco
isoladamente (+0,04 UTMOS, −0,6 ponto de WER no conjunto de 20); o lookahead é o ganho principal. Custo de CPU do
lookahead 120 ms: +3% por bloco (232 → 239 ms). Contexto passado de 2,5 s não mudou o UTMOS.

**Supressor de ruído** (RNNoise como proxy aberto da supressão do Discord; % de quadros de fala atenuados > 10 dB):
fala humana 10,8%, referência offline 11,7%, Voxium 13–15%. O excesso está nas consoantes surdas (327 quadros contra
201 na referência), não nas fronteiras de bloco (distribuição uniforme ao longo do bloco). Krisp não foi testado.

**Cortes** (60 s de fala pelo VB-CABLE, `voxium-cli live`): antes 2–4 underruns em regime sem blocos atrasados
(fila de saída ~0 ms: pré-buffer por contagem satisfeito por um bloco inteiro); depois 0 em 4 execuções. Teste
`VirtualCableEndToEndTests` (3 execuções; agora fixado na voz base para não depender das vozes instaladas):
atraso 880–890 ms, estimativa do app 822–836 ms, 0 cortes em regime (com a voz 48 kHz: 900–930 ms). **Expectativa
alterada:** o limite de atraso do teste subiu de 1000 para 1100 ms por causa da troca deliberada de latência; o
controle fino continua sendo estimado × medido ≤ 150 ms. O `DeviceTests` também passou a fixar a voz base (com a voz
48 kHz como primeira da lista e duas suítes em paralelo, o p95 passou do limite de 300 ms numa verificação).

Testes novos: pré-buffer por tempo e nova espera após underrun, ruído do prior determinístico por frame absoluto,
modelos atuais com entrada `phase0`, alinhamento do `ConvertAll` com lookahead 120 ms. Exportação valida a
continuidade da fase (trecho gerado isolado × geração inteira: correlação 1,000).

## 8. Timbres femininos do modelo base (2026-12-03)

O `f0G40k.pth` (MIT) tem 109 timbres (`emb_g`); a versão anterior expunha 6. Cada timbre converteu as mesmas 3
falas humanas (LibriSpeech 1272, masculina, tom +10) com `voxium-cli convert` no perfil Equilibrado e foi medido com
UTMOS22, dois classificadores de gênero e WER (Whisper base.en), como no §7. 62 dos 109 saem femininos nos dois
classificadores (P > 0,9). Entre os 23 com UTMOS ≥ 3,74 e WER ≤ 7,5%, seis foram escolhidos por qualidade e
distância acústica entre si (MFCC médio dos trechos vozeados, normalizado):

| Timbre | UTMOS | WER |
|---|---|---|
| feminina-narradora (comparação, mesmas falas) | 3,72 | 3,8% |
| 95 | 3,83 | 3,8% |
| 88 | 3,80 | 5,7% |
| 15 | 3,80 | 5,7% |
| 14 | 3,76 | 3,8% |
| 5 | 3,76 | 3,8% |
| 86 | 3,75 | 5,7% |

Entram no fim da lista `speakers` (chaves salvas nas configurações não mudam) com nomes em `speaker_names`.
Limites: 3 falas por timbre (diferenças de centésimos no UTMOS não são significativas); os classificadores saturam
(0,999) e não ordenam "quão feminina" é a voz; a escolha final é do ouvinte.

### 8.1 Voz treinada localmente (`feminina-hifi92`, local, não versionada)

Ajuste fino de `f0G40k`/`f0D40k` (MIT) com 8,6 min da locutora 92 do Hi-Fi TTS (CC-BY-4.0, audiolivros LibriVox),
features extraídas com os mesmos `contentvec.onnx`/`rmvpe.onnx` do app, perdas do RVC oficial, 2.400 passos em CPU
(~6–8 s/passo, ~4,5 h). Avaliação nas 20 falas do §7 (tom +10) e distância acústica (MFCC) até 100 falas reais da
locutora:

| Voz | UTMOS | WER | Distância até a locutora |
|---|---|---|---|
| feminina-narradora | 3,76 | 10,8% | 6,46 |
| Voxium Base 95 | 3,87 | 11,4% | 7,15 |
| treinada, 800 passos | 4,06 | 14,0% | 1,66 |
| treinada, 1.600 passos | 3,95 | 12,5% | 1,90 |
| **treinada, 2.400 passos (escolhida)** | 3,97 | 13,1% | 1,49 |

Escolhido o passo 2.400 (mais próximo da locutora; UTMOS empatado com o de 800 dentro da variação). WER ~2 pontos
acima da narradora: 8,6 min de dados cobrem pouco de alguns fonemas. A licença CC-BY-4.0 exige atribuição ao
Hi-Fi TTS (Bakhturina et al., 2021), registrada no `voice.json`. Scripts de preparo/treino ficaram fora do repositório.

## 9. Limitações dos testes

- Não há testes automatizados de UI (somente captura + navegação scriptada); a lógica de view-model é coberta
  indiretamente.
- Qualidade perceptual (MOS) não avaliada; as métricas são objetivas (F0, conteúdo, ausência de cliques).
- O microfone da máquina de teste captou essencialmente silêncio/ruído (~ −100 dB) durante os testes ao vivo;
  a conversão de fala foi validada com arquivo (`speech16k.wav`), não com fala ao vivo.
