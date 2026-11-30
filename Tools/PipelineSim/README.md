# Simulador do pipeline da webcam

Roda o código **real** do jogo (decoder do BlazePose, filtro One Euro, `MotionComparer`, `MatchState`
e os testes EditMode) fora da Unity, com stand-ins mínimos dos tipos da Unity. Os números de
`Docs/WEBCAM_DESEMPENHO.md` saem daqui.

```bash
cd Tools/PipelineSim
dotnet run              # testes EditMode + verificação do decoder
dotnet run -- sim       # atraso/tremor da cadeia câmera → modelo → seletor → tela (atual x novo + busca de parâmetros)
dotnet run -- sim3      # 2 x 3 frames na GPU, modelo full x lite em PC fraco
dotnet run -- score     # a nota continua justa depois da cadeia? (com e sem suavização centrada)
```

Precisa do .NET 8 SDK. Não precisa de pacotes NuGet (o `nuget.config` desliga as fontes).

`python/` (opcional, precisa de `onnxruntime`, `numpy`, `pillow` e dos modelos dos
[exemplos do Inference Engine](https://github.com/Unity-Technologies/inference-engine-samples)):

- `blaze.py MODELOS IMAGEM`: roda o pipeline do BlazePose em Python e grava `blaze.json`, que o
  `dotnet run` usa para conferir o decoder C# ponto a ponto (copie também o `anchors.csv` do exemplo).
- `noise.py MODELOS IMAGEM`: mede o tremor real do modelo (full e lite) variando o recorte e o ruído do sensor.
