# Engenharia reversa — Dubbing AI v1.8.2 (Windows)

> Objetivo: entender **o que** a aplicação original faz e **como** está organizada, para construir o Voxium de forma
> independente. Nenhum código, modelo, recurso visual, credencial ou mecanismo de autenticação do original é reutilizado.

## 0. Escopo, método e limites

| Item | Valor |
|---|---|
| Artefato analisado | `C:\dubbingAI\DubbingAI_v1.8.2_10151936_Release_C_Setup.exe` (único arquivo do diretório) |
| SHA-256 | `af7ea3aa9c743473d0cb927e9d388da192af64681870b3c2aedc11a7e987f231` |
| Tamanho | 121 461 536 bytes |
| Fabricante (certificado e instalador) | HALO INTERACTIVE PTE. LTD. — https://www.dubbingai.io |
| Data da análise | 2026-12-02 |

**Método: somente análise estática.** O instalador **não foi executado**. Ele instala um driver de kernel
(`DubbingAudio.sys`), exige privilégio de administrador e depende de conta online, e não houve autorização para
isso. Portanto **não há análise dinâmica** (consumo de CPU/GPU/RAM em execução, tráfego de rede real, latência
medida). Tudo o que depende de execução está marcado como **não verificado**.

**Ferramentas** (todas próprias, em `research/tools/`, apenas com a biblioteca padrão do Python):

| Ferramenta | Função |
|---|---|
| `inno_read.py` | lê a tabela do loader Inno Setup e descomprime o cabeçalho `setup-0` |
| `inno_extract.py` | interpreta as entradas de arquivo e de dados, descomprime o chunk zlib e reverte o filtro de CALL/JMP x86 do Inno |
| `pe_info.py` | parser PE: arquitetura, seções, imports, exports e version info |
| `grep_strings.py` | busca strings ASCII/UTF-16 por expressão regular |

**Uso do REA (limitado).** O CLI `rea-agents@7.0.0` recusou executar (exige Node ≥ 24.22.1; o ambiente tem
24.18.0, e atualizar o Node seria instalação no sistema). Das ferramentas MCP do REA, apenas `inspect_byte_entropy`
ficou disponível; foi usada para corroborar o §5 (evidência `ev_d16aa29da3a4ce97…`: `vc_model/6f5103…`,
14 508 608 bytes, entropia 7,483, 222/222 blocos de 64 KiB acima de 7,2 — consistente com cifragem ou compressão,
que a entropia não distingue). Desmontagem/decompilação via REA **não** foi realizada.
O download do `innoextract` foi negado pela política de permissões; por isso o extrator foi escrito do zero.

**Integridade da extração:** **1302/1302** arquivos extraídos têm SHA-1 idêntico ao registrado no próprio
cabeçalho do instalador (prova de que o parser está correto). Nenhuma entrada usa a flag de criptografia de chunk do Inno.

**Fronteira ética/legal:** arquivos cifrados (`assets.pak`, `vc_model/*`) **não foram decifrados**; binários protegidos
por Themida **não foram desempacotados**. Isso caracterizaria contorno de proteção e não é necessário para a
reimplementação.

Legenda: **[F]** fato confirmado por evidência · **[H]** hipótese/inferência · **[NV]** não verificado.

---

## 1. Instalador

- [F] Inno Setup 6.1.0 (Unicode); cabeçalho `setup-0` em 120 490 617; dados `setup-1` em 928 768; um único chunk sólido zlib de 119,5 MB.
- [F] Destino padrão `C:\Program Files\DubbingAI`; AppId `{C28AF184-0180-4766-A0C0-C3DE5A5624D8}`.
- [F] Mata `DubbingAI.exe` com `taskkill /IM` antes de instalar; abre um formulário `https://app.youform...` (pesquisa) na desinstalação.
- [F] Executáveis/DLLs gravados com filtro de otimização de CALL do Inno (flag `0x10`).

## 2. Estrutura de diretórios instalada  [F]

```
{app}\
  DubbingAI.exe                  UI + lógica de produto (C++/DuiLib, x64)            5,5 MB
  assets.pak                     ZIP cifrado: 1514 imagens, 175 layouts XML, 11 idiomas  31 MB
  dubbing-sdk-windows.dll        SDK de conversão de voz (Themida)  "DUBBING SDK 3.0.0.250321"
  dubbing-base.dll               núcleo do SDK (Themida), depende de libspeexdsp
  dubbing_sdk_device.dll         camada de dispositivos de áudio (miniaudio)
  dubbing_utils.dll              log, FS, Base64, AES-CBC, MD5, "encodeDubbing"
  dsp\dubbing-sdk-dsp.dll        DSP de efeitos "DUBBING SDK 1.0.0.250225" (AudioPitch)
  stk.dll                        Synthesis ToolKit (efeitos: reverb, pitch shift)
  libagora_audio_processing.dll  Agora Audio Processing 2.7.0 (AEC/NS/AGC)
  libspeexdsp.dll, libsamplerate-0.dll, fdk-aac.dll, (LAME estático), zlibwapi.dll
  libcurl.dll, cacert.pem, ixwebsocketex.dll
  SetAudioDevice.exe             utilitário de console p/ definir dispositivo padrão
  csorigin.config                na verdade um WAV PCM 48 kHz mono 16-bit (~6,3 s)
  res\audio\audio_open_vc.WAV / audio_close_vc.WAV   sons de liga/desliga
  vc_model\  (1244 arquivos)     modelos/presets de voz cifrados (ver §5)
  DubbingAudio\                  driver de microfone virtual (kernel)
  AudioMirror\                   apenas scripts de remoção de driver legado
  updater\DubbingLauncher.exe    atualizador (DuiLib + libcurl)
  VC++ runtimes (msvcp/vcruntime 120 e 140, api-ms-win-crt-*)
```

## 3. Linguagens, frameworks e binários

| Binário | Fatos [F] | Observações |
|---|---|---|
| `DubbingAI.exe` | PE64, GUI, MSVC, **sem packer**, assinado; compilado 2026-10-15 | exporta 3719 símbolos de **DuiLib** (UI DirectUI em C++/GDI+). Importa `dubbing-sdk-windows`, `dubbing_sdk_device`, `dubbing_utils`, `libcurl`, `fdk-aac`, `ixwebsocketex`, `SETUPAPI`, `IPHLPAPI`, `WS2_32`. LAME 3.99.5 linkado estaticamente (strings `psymodel.c`). |
| `dubbing-sdk-windows.dll` | seções `.themida`, `.boot`, nomes vazios; **1 import por DLL** | protegido por **Themida/WinLicense**. Interfaces exportadas: `IDubbingClient`, `IAudioDeviceManager`, `IAudioDeviceObserver`, `IAudioFrameObserver`, `IVoiceTranscribe`, `IAAA`, `IMiniAudioMultPlayer(Observer)`. |
| `dubbing-base.dll` | idem Themida | exporta `IDubbingClient` + 2 símbolos ofuscados (`____________`). Importa `libspeexdsp`. |
| `dubbing_sdk_device.dll` | sem packer | wrapper de **miniaudio** (`ma_device`, backends WASAPI/DirectSound/WinMM). Classes `DubbingSdkDevice`, `AudioFrameQueue`, `MiniAudioPlayer`; callbacks de captura, playback **e loopback**. |
| `dubbing_utils.dll` | sem packer | `EncodeUtils::{encode,decode}AesCBC`, `{encode,decode}Base64`, `{encode,decode}Dubbing`, `encodeMd5`, `encodeFileMd5`; `Log`, `FileSystemUtils`. |
| `dsp/dubbing-sdk-dsp.dll` | seção `.nep`, import `mscoree` | `CreateDubbingDsp/DestroyDubbingDsp/GetDubbingDspVer`, classe `AudioPitch`. |
| `ixwebsocketex.dll` | IXWebSocket (BSD-3) | `createWebSocketServer`, `IWebSocketServer`, `WebSocketMessageObserver` → **servidor WebSocket local**. |
| `libagora_audio_processing.dll` | "Agora SDK 2.7.0", sem assinatura | `CreateAgoraAudioProcessing`, `GetAgoraDeviceUUID`. |
| `DubbingAudio.sys` | driver kernel x64, importa `portcls.sys`, `ks`, `WDFLDR` | assinado; DriverVer 04/18/2025. |

## 4. Arquitetura inferida

```
 ┌──────────────── DubbingAI.exe (DuiLib UI, conta, loja, soundboard, hotkeys) ──────────────┐
 │  libcurl → https://*.dubbingai.io/api/...      ixwebsocket server (127.0.0.1)            │
 └───────┬──────────────────────────────┬───────────────────────────────┬──────────────────┘
         │ IDubbingClient               │ DubbingSdkDevice (miniaudio)  │ IMiniAudioMultPlayer
 ┌───────▼──────────────┐    ┌──────────▼──────────┐          (soundboard/mixagem)
 │ dubbing-sdk-windows  │    │ captura mic / loopback│
 │ + dubbing-base       │◄───┤ playback              │
 │ (Themida)            │    └──────────┬───────────┘
 │ speexdsp, samplerate │               │ PCM convertido
 │ Agora APM, DSP, STK  │               ▼
 └──────────────────────┘   "Dubbing Speaker" (render) ──► DubbingAudio.sys ──► "Dubbing Microphone" (captura)
                                                                                    ▲ Discord/jogos/OBS
```

- [F] UI e motor estão separados em DLLs; o motor é exposto por interfaces C++ abstratas (`I*`).
- [F] Processamento de sinais auxiliar: SpeexDSP (resampler/preprocess), libsamplerate (SRC), Agora APM, STK.
- [H] Taxas de amostragem configuráveis (`inputSampleRate:`/`outputSampleRate:` em logs).
- [H] O servidor WebSocket local serve para integrações (p.ex. Stream Deck/plugins) — porta e protocolo **[NV]**.

## 5. Modelos de IA e inferência

- [F] O backend usa o prefixo **`/api/rvc/...`** e há endpoints `getAllSpeakers`, `getDspSpeakers`, `buySpeaker`,
  `getSquareSpeakers` → o catálogo de vozes é chamado de "speakers" e o produto se identifica com **RVC**
  (Retrieval-based Voice Conversion).
- [F] `DownloadModelUtil::startDownloadVoice`, mensagens `model files err:`, `model files lack size:`,
  `voice model error` → modelos são **baixados sob demanda** e validados por tamanho localmente.
- [F] `vc_model\`: 1241 arquivos **Base64** (2096 bytes decodificados, múltiplo de 16, entropia 7,9 bits/byte) e
  3 binários de 34,3 MB, 21,6 MB e 14,5 MB com conteúdo ofuscado/cifrado. Nomes são hashes MD5-like.
- [F] `dubbing_utils` exporta `decodeAesCBC` e `decodeDubbing`.
- [H] Os blobs pequenos são metadados/presets de voz cifrados em AES-CBC; os 3 grandes são redes compartilhadas
  (p.ex. extrator de conteúdo tipo HuBERT/ContentVec, extrator de F0 e/ou vocoder). Tamanhos compatíveis com
  redes compactas/quantizadas, **não** com HuBERT-base fp32 (~360 MB).
- [H] A inferência neural roda **localmente** dentro do SDK protegido: não há `onnxruntime.dll`, `torch` ou
  `cudart` como DLL separada, o que sugere runtime de inferência estaticamente linkado e ofuscado. Não foi possível
  confirmar o engine (ONNX Runtime, MNN, ncnn, etc.) por causa do Themida. **[NV]**
- [H] O endpoint `delayProEnable` + `btnLockProDsp`, `proModeBtn`, `ProAutoCalibrationWnd`, `qualityLow` indicam
  um modo **Pro** de menor latência/maior qualidade restrito a assinantes.
- [F] Clonagem de voz é feita **no servidor**: `/api/voiceClone/addTrainingVoiceFile`, `createTrainingTask`,
  `startTrainingTask`, `getTrainingTask`.
- [F] `IVoiceTranscribe` existe na interface do SDK → há transcrição de voz (finalidade **[NV]**).
- [NV] Uso de GPU (CUDA/DirectML): nenhuma string `cuda`, `directml`, `gpu` no executável principal; o SDK é ilegível.

## 6. Pipeline de áudio (captura → processamento → reprodução)

1. [F] Captura via miniaudio (WASAPI) do dispositivo selecionado (`inputDeviceCombo`), com callback de loopback disponível.
2. [F] Pré-processamento disponível: Agora APM (AEC/NS/AGC), SpeexDSP, resampling (libsamplerate/speex).
3. [H] Conversão neural RVC-like (conteúdo + F0 + síntese) dentro do SDK.
4. [F] Pós-efeitos ajustáveis pela UI: `highPitch`, `lowGain`/`highGain` (EQ), `reverb`, `emotion`, `voiceVolume`.
5. [F] Mixagem com soundboard (`IMiniAudioMultPlayer`, `soundBoardVolumeSlider`).
6. [F] Saída para `outputDeviceCombo` e para o endpoint **"Dubbing Speaker"** do driver; retorno opcional (`earsBackOption`, `earbackVolumeSlider`) no fone.
7. [F] Sons de confirmação ao ligar/desligar (`audio_open_vc.WAV`, `audio_close_vc.WAV`).

## 7. Microfone virtual

- [F] `DubbingAudio.inf`: classe Media, `Root\DubbingAudio`, PortCls/KS (`ks.inf`, `wdmaudio.inf`), serviço kernel
  de início sob demanda; endpoints **"Dubbing Speaker"** (render) e **"Dubbing Microphone"** (captura), ambos
  `KSCATEGORY_REALTIME` e *event driven* — arquitetura do sample **SYSVAD/Virtual Audio** da Microsoft (loopback render→capture).
- [F] Instalado com `devcon.exe install DubbingAudio.inf Root\DubbingAudio` (requer admin); removido com `devcon remove` + `sc delete`.
- [F] `SetAudioDevice.exe` (console) lê `InDeviceId.ini`/`OutDeviceId.ini` e procura "Dubbing Virtual Device";
  usa COM (`ole32`) → [H] define o dispositivo padrão via `IPolicyConfig` (API não documentada).
- [F] `AudioMirror\` contém só scripts de remoção → driver legado de versões anteriores.

## 8. Comunicação entre processos e serviços externos

- [F] Hosts: `www.dubbingai.io`, `console.dubbingai.io`, `dvi.dubbingai.io`, `a1|a2|a3.dubbingai.io/res.json`
  (espelhos de configuração de recursos), `app.youform...` (pesquisa).
- [F] ~120 endpoints REST. Grupos: `base/login`, `startCaptcha`, `userAuth/*` (e-mail, login social `thirdType=4|7`),
  `verifySmsCode/*`, `user/*`, `rvc/*` (catálogo, loja, favoritos, comunidade, tarefas, assinatura, e-mails internos),
  `voiceClone/*`, `order/placeOrder`, `client/checkVersion`, `sdkra/*` (login/lista de speakers do SDK), `customer/ping`.
- [F] `wmic BaseBoard get SerialNumber` no executável → **coleta do número de série da placa-mãe** (fingerprinting). Uso exato [NV].
- [F] `SOFTWARE\Microsoft\Windows\CurrentVersion\Run` → opção de iniciar com o Windows.
- [F] Servidor WebSocket local (IXWebSocket) e string `127.0.0.1`. Porta [NV].
- [F] Atualizador separado (`DubbingLauncher.exe`) com libcurl.

## 9. Formatos de arquivos e configurações

| Arquivo | Formato [F] |
|---|---|
| `assets.pak` | ZIP com criptografia (flag bit 0 em todas as 1703 entradas). Contém `drawable/` (1514), `layout/` (175 XML DuiLib), `lang/` (11 idiomas: de, en, es, fr, it, jp, kr, pt, ru, tr, zh-Hant), `font/`, `res.xml`, `_meta/manifest.json`. |
| `vc_model/<md5>` | Base64 de dados cifrados (§5) |
| `csorigin.config` | WAV RIFF PCM 48 kHz/16-bit/mono (nome enganoso) |
| `InDeviceId.ini`, `OutDeviceId.ini` | IDs de dispositivo (gerados por `SetAudioDevice.exe`) |
| `res.json`, `host_res.json` | configuração remota de recursos [H] |

## 10. Funcionalidades e interface observáveis

Ver `FEATURES.md`. Resumo [F] (nomes de layouts/controles): seleção de voz por cartões com busca/filtros/favoritos,
voz "segurar para falar" (`wnd_voice_hold`), janela flutuante, atalhos globais (`RegisterHotKey`, `CShortcutKeyUI`,
`item_keybinds_voice/sound`), soundboard com tags e upload, gravação e compartilhamento, configurações de áudio
(dispositivos, volumes, earback, EQ, pitch, reverb), guia de configuração de áudio, autocalibração Pro, temas, idiomas,
login/captcha, assinatura/compra/moedas/tarefas/recompensas, clonagem de voz, comunidade.

## 11. CPU, GPU e memória

- [NV] Não medido (sem execução). Indícios estáticos: o SDK carrega ~70 MB de pesos cifrados; o menor custo
  sugere redes leves aptas a CPU. Os benchmarks comparativos com o original ficam **não executados** (ver `BENCHMARKS.md`).

## 12. Itens não verificados e como verificá-los

| Pergunta | Bloqueio | Como verificar (requer autorização) |
|---|---|---|
| Engine de inferência e topologia das redes | Themida + modelos cifrados | não recomendado (contorno de proteção) |
| Latência/CPU/GPU/RAM reais | aplicação não instalada | VM descartável, instalar como admin, medir com WPR/xperf |
| Tráfego de rede e telemetria | idem | VM + proxy HTTPS (Fiddler/mitmproxy) |
| Porta/protocolo do WebSocket local | idem | `netstat -abno` com o app em execução |
| Inferência local vs. servidor | Themida | executar offline numa VM e observar se a conversão funciona |
