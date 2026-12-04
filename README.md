# Voxium

Conversor de voz em tempo real para Windows, 100% local: sem conta, sem servidor, sem telemetria.
Captura o microfone, converte a voz com um modelo RVC v2 (ContentVec + F0 + NSF-HiFiGAN) via ONNX Runtime e
envia o resultado para um microfone virtual que Discord, OBS e jogos enxergam como microfone comum.

Projeto independente, escrito do zero a partir de uma investigação documentada de outro produto
(`REVERSE_ENGINEERING.md`). Não contém código, modelos, marcas ou recursos visuais dele.

![Voxium — vozes](docs/voxium-vozes.png)

## Requisitos

- Windows 10/11 x64. Não precisa de .NET instalado (o executável é autocontido).
- CPU com 4+ núcleos. Referência: i5-13420H converte com folga (bloco de 300 ms em ~190 ms, ver `BENCHMARKS.md`).
  GPU é opcional (DirectML); em GPUs integradas a CPU costuma ser mais rápida — use **Calibrar**.
- ~1,5 GB de disco e ~1 GB de RAM.
- **Cabo de áudio virtual** para usar a voz em outros programas, por exemplo VB-CABLE (vb-audio.com, gratuito).
  O Voxium não instala drivers. Sem cabo, ainda é possível ouvir a si mesmo e gravar.

## Instalação

1. Extraia `Voxium-0.1.0-win-x64.zip`.
2. Opcional — instalar para o usuário atual (sem administrador, com atalho no Menu Iniciar):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Voxium\install.ps1
   ```
   Destino: `%LOCALAPPDATA%\Programs\Voxium`. Para remover: `uninstall.ps1` na pasta instalada
   (`-RemoveSettings` também apaga as configurações). Vozes importadas ficam em `models\voices` da instalação:
   o desinstalador as lista e só prossegue com `-Force`, para você copiá-las antes.
3. Ou execute `Voxium.exe` direto da pasta extraída.

## Uso

1. Instale o cabo virtual e abra o Voxium.
2. **Configurações → Áudio**: microfone = seu microfone; saída = `CABLE Input`.
   Sem cabo virtual e sem saída escolhida, a saída fica muda para evitar microfonia.
3. No Discord/OBS/jogo, escolha `CABLE Output` como microfone. No Discord: Configurações → Voz e vídeo →
   Dispositivo de entrada = `CABLE Output (VB-Audio Virtual Cable)` e use "Vamos verificar" para ouvir o resultado.
   Recomendado no Discord: "Supressão de ruído" em **Padrão** ou **Nenhuma** (o Krisp às vezes trata consoantes
   da voz sintetizada como ruído), "Sensibilidade de entrada" automática e **fones de ouvido**. O cancelamento de
   eco do Discord não consegue remover um eco que passou pelo Voxium (a voz convertida e atrasada não se parece
   com o som do alto-falante): com caixas de som, a voz das outras pessoas volta convertida.
4. **Vozes**: clique numa voz. O botão redondo na barra inferior liga/desliga a conversão (atalho `Ctrl+Alt+V`).
   O som de confirmação toca só no monitor (fone), nunca no microfone virtual.
5. **Efeitos**: tom (±12 semitons), ganhos, graves/agudos, reverberação, porta de ruído, ouvir a si mesmo.
6. **Soundboard**: adicione WAV/MP3/M4A; os nove primeiros ganham `Ctrl+Alt+1…9`. `Ctrl+Alt+S` para os sons.
7. **Gravar** salva a voz convertida em WAV em `Músicas\Voxium`.
8. **Apertar para falar**: defina uma tecla em Configurações → Atalhos; vazio = sempre transmitindo. A abertura e o
   fechamento acompanham o bloco de áudio (até ~1 bloco de atraso): aperte um instante antes de falar.

Perfis de latência: *Baixa* (bloco 200 ms), *Equilibrado* (300 ms), *Qualidade* (500 ms). Cada perfil vê um
pouco de áudio "futuro" (lookahead 40/120/120 ms) para a voz soar mais natural, e a saída guarda 80 ms de folga
contra variações do tempo de inferência (sem isso a voz cortava). Medido pelo cabo virtual nesta máquina:
**~0,9 s** no Equilibrado; o *Qualidade* é o mais natural (ver `TEST_REPORT.md` §7) e o mais lento. A latência
exibida soma bloco + janelas + lookahead + inferência + fila de saída + dispositivos. *YIN* reduz o custo de F0
(~25 ms → ~3 ms por bloco) com menos precisão que RMVPE.

### Vozes

A versão inclui `Voxium Base` (doze timbres do modelo pré-treinado RVC v2 40 kHz, seis deles femininos
escolhidos entre os 109 do modelo: "Feminina 95", "Feminina 88"… — ver `TEST_REPORT.md` §8). Para importar outra voz,
converta um `.pth` RVC v2 com F0 (40 kHz ou 48 kHz) para ONNX e use **Importar modelo…** apontando para o
`model.onnx` gerado; o arquivo é validado antes de ser copiado e a taxa de amostragem é lida do próprio modelo:

```powershell
cd tools\model-prep
.venv\Scripts\python export_models.py --convert C:\caminho\voz.pth --name minha-voz --license MIT --source "origem"
```

Só use vozes que você tem direito de usar. Modelos 48 kHz custam ~13% mais CPU por bloco que os de 40 kHz.

**Treinar uma voz nova** (CPU, sem GPU): grave ou reúna 8–15 min de fala limpa de **uma** pessoa que autorizou o
uso (ou use um conjunto aberto como o Hi-Fi TTS, CC-BY-4.0, que exige atribuição) e rode, em `tools\model-prep`:

```powershell
.venv\Scripts\python fetch_models.py                       # inclui o discriminador f0D40k (hash conferido)
.venv\Scripts\python train_prep.py --audio C:\gravacoes\ana --out ..\..\work\ana
.venv\Scripts\python train_rvc.py --data ..\..\work\ana --steps 2400 --save-every 400
.venv\Scripts\python export_models.py --convert ..\..\work\ana\ana_s2400.pth --name ana --license "..." --source "..."
```

O treino leva ~4,5 h para 2.400 passos num i5-13420H e retoma de onde parou se interrompido. Compare os
checkpoints intermediários de ouvido antes de escolher (exemplo e avaliação em `TEST_REPORT.md` §8.1).

**Voz feminina a partir de voz masculina:** escolha um modelo feminino e suba o tom em **+8 a +12 semitons**
(Efeitos → Tom). O modelo muda o timbre (formantes); a altura vem da sua fala. Avaliação objetiva de duas vozes
femininas de terceiros (classificadores de gênero, formantes e inteligibilidade) em `TEST_REPORT.md`.

### Linha de comando

`voxium-cli.exe` acompanha o app: `devices`, `bench`, `convert --in a.wav --out b.wav`, `live`, `selftest`.
`Voxium.exe --selftest` valida modelos, inferência e dispositivos sem abrir janela (exit 0 = OK).

## Compilar a partir do código

Pré-requisitos: .NET SDK 10+, Python 3.11+ (só para gerar os modelos).

```powershell
# 1) modelos (uma vez): baixa pesos MIT com hash SHA-256 conferido e exporta para ONNX
cd tools\model-prep; python -m venv .venv; .venv\Scripts\pip install -r requirements.txt
.venv\Scripts\python fetch_models.py; .venv\Scripts\python export_models.py; cd ..\..
# 2) testes + publish + smoke test + ZIP em dist\
powershell -ExecutionPolicy Bypass -File build\build.ps1
```

Estrutura: `src/Voxium.Core` (DSP, WAV, vozes, configurações) · `src/Voxium.Inference` (ONNX Runtime, streaming) ·
`src/Voxium.Audio` (WASAPI, pipeline, efeitos, soundboard) · `src/Voxium.App` (WPF) · `src/Voxium.Cli` ·
`tests/Voxium.Tests` · `tools/model-prep` (exportação ONNX) · `build/`.

## Limitações conhecidas

- Sem driver de microfone virtual próprio: depende de um cabo virtual de terceiros (o original instala um driver de
  kernel; assinar um driver exige certificado EV, fora do escopo).
- Latência real ~0,9 s no perfil Equilibrado (troca de ~0,2 s por voz mais natural e sem cortes), medida pelo cabo virtual; inerente ao
  RVC por blocos. O original não pôde ser medido para comparação (não instalado).
- Testado com VB-CABLE e OBS Studio (gravação real contém a voz convertida); Discord verificado só no nível do
  dispositivo (mesmo endpoint), não pela interface do Discord — ver `TEST_REPORT.md`.
- Sem índice de recuperação (FAISS), treino de vozes, transcrição, contas, loja ou comunidade.
- Interface só em português; UI renderizada por software (o modo GPU do WPF mostrou janela branca na máquina de
  teste; `Voxium.exe --gpu-ui` reativa).
- DirectML em GPU integrada Intel foi ~2× mais lento que a CPU.
- Importação aceita modelos RVC v2 com F0 de 40 ou 48 kHz exportados pelo `export_models.py` (arquivo `.onnx`
  único); RVC v1, modelos sem F0 e índice `.index` (FAISS) não são suportados.
- `voxium-cli live` não tem `--help`: sem `--mute`, toca a voz na saída padrão.

## Documentação

`REVERSE_ENGINEERING.md` · `FEATURES.md` · `ARCHITECTURE.md` · `ROADMAP.md` · `BENCHMARKS.md` · `TEST_REPORT.md` ·
`LICENSES.md`. Licença: MIT (`LICENSE`).
