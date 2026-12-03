Arquivos copiados de https://github.com/RVC-Project/Retrieval-based-Voice-Conversion-WebUI
commit 81eed5e8f68b6bed1789f682fe78cdd324495afc, pasta infer/module/ (licenca MIT, ver LICENSE).
Unica modificacao: imports 'infer.module' -> 'rvc_pack'.
Usados apenas offline para exportar pesos para ONNX; nao sao distribuidos no Voxium.exe.
Modificacao adicional (Voxium): attentions.py -- _get_relative_embeddings e conversoes de posicao relativa/absoluta reescritas sem int()/max() Python para que o tracing ONNX mantenha o eixo temporal dinamico (marcadas com [Voxium]).
