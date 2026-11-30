# Webcam: atraso, fluidez e fidelidade

Como a versão PC foi ajustada para ficar rápida e fluida. Os números saem do simulador em
`Tools/PipelineSim`, que roda o código real do jogo (filtro, seletor, pontuação) com o tremor
**medido** no modelo BlazePose. Ainda não foram medidos com uma webcam de verdade:
aperte **F1** no jogo para ver os valores reais e me mande.

## O que foi medido no modelo

Tremor dos pontos 3D com a pessoa parada (variação de recorte de ±1,5 px e ruído de sensor),
numa pose difícil (de cabeça para baixo):

| Modelo | Tremor médio | Punhos | Tornozelos | Tempo na CPU |
|---|---|---|---|---|
| full | 3,4 cm | 1,6 cm | 6,9 cm | 20 ms |
| lite | 9,7 cm | 2,6 cm | 23 cm | 12 ms |

O lite treme ~3× mais. Por isso ele só entra quando o PC realmente não acompanha.

## Simulação da cadeia (câmera → modelo → seletor → tela)

Webcam a 30 fps com 60 ms de atraso próprio, tela a 60 Hz, movimento de dança com pico de 3,4 m/s
e paradas bruscas.

| PC bom (GPU 8 ms) | Erro na tela | Atraso visível | Tremor parado | Passa do ponto | Esqueletos/s |
|---|---|---|---|---|---|
| Antes (sequencial, sem predição) | 24,3 cm | 196 ms | 0,61 cm | 1,0 cm | 20 |
| + pipeline e sem quadros de espera | 18,8 cm | 142 ms | 0,58 cm | 1,1 cm | **30** |
| + filtro ajustado para a webcam | 16,9 cm | 124 ms | 0,64 cm | 1,2 cm | 30 |
| **+ predição de 30 ms na tela (atual)** | **14,9 cm** | **100 ms** | 0,76 cm | 7,2 cm | **30** |

| PC fraco (GPU 25 ms) | Erro | Atraso | Tremor | Passa do ponto | Esqueletos/s |
|---|---|---|---|---|---|
| Antes | 28,8 cm | 248 ms | 0,79 cm | 1,2 cm | 12 |
| **Atual** | **23,1 cm** | **170 ms** | 0,77 cm | 6,6 cm | **20** |

"Atraso visível" inclui os ~60 ms da própria webcam, que não dependem do jogo.

## O que mudou e por quê

1. **Pipeline com 2 frames na GPU.** A leitura assíncrona da GPU leva 1–2 quadros. Feita em sequência,
   ela derrubava a webcam de 30 para 20 esqueletos/s (12 num PC fraco). Com 2 frames em voo, a imagem nova vai
   para o modelo enquanto a anterior ainda volta. **3 frames pioram** (fila na GPU: 192 → 216 ms no PC fraco).
2. **Sem quadros de espera.** A imagem vai para o modelo no mesmo quadro em que chega, e o esqueleto é aplicado
   no `LateUpdate` do mesmo quadro, antes do boneco ser desenhado.
3. **Filtro One Euro para a webcam** (`minCutoff 0,9`, `β 6`; o do Kinect continua `1,2 / 1,5`): mesmo tremor
   parado, menos atraso em movimento.
4. **Predição só no boneco da tela** (30 ms, pela velocidade de cada joint). Tira ~25 ms de atraso visível.
   Mais que isso passa do ponto em paradas bruscas (12 cm com 50 ms, 20 cm com 80 ms). Gravação, pontuação e
   gestos usam o esqueleto **sem** predição. Interpolação foi testada e descartada: mais atraso, nenhum ganho.
5. **FPS limitado à taxa do monitor.** O vSync estava desligado e sem limite: a tela era desenhada centenas de
   vezes por segundo, roubando GPU do modelo.
6. **Lite automático por esqueletos/s** (abaixo de 15 por 3 s), não por milissegundos: com o pipeline,
   o tempo de ida e volta sempre inclui a leitura assíncrona e acionaria o lite à toa.

## A pontuação continua justa?

Notas médias (0–100) de imitadores gravados pela cadeia inteira (tremor + ritmo + atraso + filtro),
com a **suavização centrada** de 1,5 frame na comparação:

| Cadeia | Mesmo movimento | Desleixado | Outro movimento | Parado |
|---|---|---|---|---|
| Sem ruído (referência) | 98 | 95 | 66 | 17 |
| Antes | 97 | 89 | 54 | 16 |
| **Atual** | **97** | 89 | 57 | 16 |
| Atual com o modelo lite | 94 | 85 | 49 | 15 |
| Atual, pose difícil (3,4 cm de tremor) | 90 | 82 | 42 | 15 |

**Suavização centrada (nova):** a nota é calculada depois da gravação, então dá para suavizar olhando para
frente e para trás no tempo, sem atraso nenhum. Sem ela, o tremor do modelo derrubava quem imitava
perfeitamente (pose difícil: 84; com 2 cm de tremor por joint: 79 → **95**, teste
`TremorDoSensor_NaoDerrubaQuemImitaBem`). σ = 1,5 frame é o ponto em que as notas ruidosas se aproximam da
referência sem ultrapassá-la. Com mais, começa a "aprovar" movimento diferente.

## Como medir no seu PC

Aperte **F1** (funciona também na versão final):

```
Tela 144 fps | câmera 30 fps (1280x720) · 30 esqueletos/s · imagem→esqueleto 45 ms (GPU+leitura 38 ms) · modelo full
```

- **câmera** abaixo de 30: pouca luz (a webcam aumenta a exposição) ou a câmera não suporta 720p a 30 fps.
- **esqueletos/s** bem abaixo da câmera: GPU fraca. O modo Auto troca para o lite sozinho.
- **imagem→esqueleto**: o atraso que o jogo adiciona. O atraso da própria webcam (≈40–80 ms) vem antes e não dá para medir por software.
