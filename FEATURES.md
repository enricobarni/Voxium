# Inventário de funcionalidades

Fonte: `REVERSE_ENGINEERING.md` (nomes de layouts, controles, endpoints e exports observados estaticamente).
Status do Voxium: **✔ implementado e testado** · **◐ parcial** · **○ planejado (ROADMAP)** · **✕ fora de escopo (decisão)**.
O status é atualizado ao fim de cada marco; a coluna "Evidência" aponta para `TEST_REPORT.md`.

## A. Núcleo de conversão de voz

| # | Funcionalidade no original | Evidência no original | Voxium | Abordagem Voxium |
|---|---|---|---|---|
| A1 | Conversão de voz em tempo real (mic → voz-alvo) | `IDubbingClient`, `/api/rvc/*` | ✔ | Pipeline RVC v2 local: ContentVec + F0 + síntese NSF-HiFiGAN via ONNX Runtime |
| A2 | Seleção de dispositivo de entrada | `inputDeviceCombo` | ✔ | WASAPI (NAudio) |
| A3 | Seleção de dispositivo de saída | `outputDeviceCombo` | ✔ | WASAPI |
| A4 | Saída em microfone virtual | `DubbingAudio.sys` | ◐ | Saída para cabo virtual de terceiros (p.ex. VB-CABLE) detectado automaticamente; driver próprio fora de escopo (exige assinatura EV/atestação) |
| A5 | Retorno de áudio ("ouvir a si mesmo") | `earsBackOption`, `earbackVolumeSlider` | ✔ | Segunda saída WASAPI (monitor) com volume próprio |
| A6 | Volumes de entrada/saída/voz | `input/output/voiceVolumeSlider` | ✔ | Ganhos em dB com suavização |
| A7 | Ajuste de tom (pitch) | `highPitchVolumeSlider` | ✔ | Transposição de F0 em semitons antes da síntese |
| A8 | Liga/desliga conversão (bypass) com som de confirmação | `audio_open_vc.WAV`, `openMicBtn` | ✔ | Bypass com crossfade; sons próprios sintetizados |
| A9 | Supressão de ruído / AGC | Agora APM, SpeexDSP | ✔ | Noise gate + filtro passa-altas + AGC próprios (independentes) |
| A10 | EQ grave/agudo | `lowGain/highGainVolumeSlider` | ✔ | Biquads low-shelf/high-shelf (RBJ) |
| A11 | Reverb | `reverbVolumeSlider`, STK | ✔ | Reverb Freeverb-style próprio |
| A12 | "Emotion" | `emotionVolumeSlider` | ○ | Sem equivalente documentado; candidato: intensidade de expressão via escala de variação de F0 |
| A13 | Modo Pro / baixa latência / autocalibração | `delayProEnable`, `ProAutoCalibrationWnd` | ◐ | Perfis de latência (tamanho de bloco/contexto) + autocalibração por benchmark local, sem paywall |
| A14 | Gerenciamento e download de modelos de voz | `DownloadModelUtil`, `vc_model/` | ✔ | Biblioteca local; importação de modelos RVC `.onnx` (e `.pth` via ferramenta de conversão); sem servidor |
| A15 | Filtro de modelos de voz | `VoiceModelFilter` | ✔ | Busca/filtro por nome e tag |
| A16 | Clonagem de voz (treino no servidor) | `/api/voiceClone/*` | ○ | Treino local com RVC (ferramenta offline); sem nuvem |
| A17 | Transcrição de voz | `IVoiceTranscribe` | ○ | Candidato: whisper.cpp/ONNX local |
| A18 | Seleção de backend CPU/GPU | (não observável) | ✔ | DirectML (Intel/AMD/NVIDIA) com fallback automático para CPU |

## B. Soundboard e gravação

| # | Funcionalidade | Evidência | Voxium | Abordagem |
|---|---|---|---|---|
| B1 | Soundboard (tocar sons no microfone) | `IMiniAudioMultPlayer`, `wnd_center_sound_board` | ✔ | Mixer próprio: sons WAV/MP3 locais mixados na saída virtual e no monitor |
| B2 | Volume do soundboard | `soundBoardVolumeSlider` | ✔ | |
| B3 | Atalhos globais para vozes/sons | `RegisterHotKey`, `item_keybinds_*` | ✔ | `RegisterHotKey` Win32 |
| B4 | Gravar a voz convertida e salvar | `btnRecord`, `btnSaveRecording` | ✔ | Gravação WAV da saída convertida |
| B5 | Comunidade/compartilhamento/upload de sons | `/api/rvc/community/*` | ✕ | Requer serviço online proprietário |

## C. Aplicação e UX

| # | Funcionalidade | Evidência | Voxium | Abordagem |
|---|---|---|---|---|
| C1 | Janela principal com cartões de voz e busca | `wnd_center_home_voice` | ✔ | WPF com identidade visual própria |
| C2 | Janela flutuante / segurar para falar | `wnd_floating_window`, `wnd_voice_hold` | ◐ | Push-to-talk via atalho; janela flutuante ○ |
| C3 | Medidores de nível | `volumeProgress` | ✔ | VU de entrada/saída + indicador de latência/carga |
| C4 | Idiomas (11) | `lang/*.xml` | ◐ | Português e inglês |
| C5 | Tema claro/escuro | `Themes\Personalize` | ◐ | Tema escuro próprio |
| C6 | Iniciar com o Windows | `...\CurrentVersion\Run` | ○ | |
| C7 | Atualizador automático | `DubbingLauncher.exe` | ✕ | Distribuição manual; evita serviço próprio |
| C8 | Guia de configuração de áudio | `wnd_audio_set_guide` | ◐ | Assistente de primeira execução que detecta cabo virtual |
| C9 | Persistência de configurações | `.ini` | ✔ | `%APPDATA%\Voxium\settings.json` |

## D. Conta, loja e monetização — fora de escopo (✕)

Login (e-mail, SMS, social), captcha, assinatura, compras, moedas/"cake", tarefas, recompensas, e-mails internos,
promoções, pesquisa de cancelamento, fingerprinting por número de série da placa-mãe. O Voxium é **100% local,
sem conta e sem telemetria** — decisão de privacidade (ver `ARCHITECTURE.md`, ADR-007).
