using System;
using System.Collections.Generic;
using Imitacoes.Body;
using Imitacoes.Motion.Filters;
using UnityEngine;

namespace Imitacoes.Sources
{
    /// <summary>Qual fonte de corpos o jogo usa.</summary>
    public enum BodySourceMode
    {
        /// <summary>Kinect se ele estiver funcionando (ou já tiver funcionado nesta sessão); senão webcam; senão mock.</summary>
        Auto,
        Kinect,
        Mock,
        /// <summary>Webcam + modelo de pose (versão PC).</summary>
        Webcam
    }

    /// <summary>
    /// Escolhe o "jogador ativo" entre os corpos da fonte, mantém a escolha estável
    /// e entrega o esqueleto já suavizado (filtro One Euro por joint).
    ///
    /// Regras:
    /// - O jogador atual é mantido enquanto continuar rastreado (mesmo que outro passe na frente).
    /// - Se ele sumir por mais de <see cref="lostGraceSeconds"/>, escolhe o corpo mais central e próximo
    ///   da distância ideal.
    /// - Corpos além de <see cref="maxDistance"/> são ignorados (plateia no fundo).
    ///
    /// Atraso mínimo (medido na simulação do pipeline, ver Docs/WEBCAM_DESEMPENHO.md):
    /// - um esqueleto que chega no meio do quadro é aplicado no LateUpdate do MESMO quadro, antes do boneco
    ///   ser desenhado (antes ficava para o quadro seguinte);
    /// - <see cref="DisplayBody"/>: cópia para a TELA, levemente adiantada (<see cref="displayPredictionSeconds"/>)
    ///   pela velocidade de cada joint. Só o boneco usa; gravação, pontuação e gestos usam o <see cref="ActiveBody"/>
    ///   sem predição (a predição passa um pouco do ponto em paradas bruscas).
    /// </summary>
    [DefaultExecutionOrder(-50)] // depois das fontes (-100), antes dos consumidores
    public sealed class ActiveBodySelector : MonoBehaviour, IActiveBodyProvider
    {
        [Header("Fontes")]
        [SerializeField] private BodySourceBehaviour kinectSource;
        [SerializeField] private BodySourceBehaviour mockSource;
        [SerializeField, Tooltip("Webcam + modelo de pose. Se vazio, é criada sozinha ao dar Play (Imitacoes.Webcam).")]
        private BodySourceBehaviour webcamSource;
        [SerializeField] private BodySourceMode mode = BodySourceMode.Auto;

        [Header("Seleção do jogador")]
        [SerializeField, Min(0f), Tooltip("Tempo que o jogador pode \"piscar\" no sensor antes de ser trocado.")]
        private float lostGraceSeconds = 1f;
        [SerializeField, Min(0.5f), Tooltip("Corpos mais longe que isso (m) são ignorados.")]
        private float maxDistance = 4.2f;
        [SerializeField, Min(0.5f), Tooltip("Distância ideal do sensor (m). Usada para desempatar.")]
        private float idealDistance = 2.3f;
        [SerializeField, Range(0f, 1f), Tooltip("Fração mínima de joints rastreados para contar como estável.")]
        private float minTrackedRatio = 0.7f;

        [Header("Suavização")]
        [SerializeField] private bool smoothingEnabled = true;
        [SerializeField] private OneEuroParams smoothing = OneEuroParams.Default;
        [SerializeField, Tooltip("Suavização com a webcam. β maior que o do Kinect: o mesmo tremor parado e menos atraso " +
                                 "em movimento (simulação: 142 → 124 ms).")]
        private OneEuroParams webcamSmoothing = new OneEuroParams(0.9f, 6f, 1f);

        [Header("Tela (só o boneco)")]
        [SerializeField, Range(0f, 0.1f), Tooltip("Quanto o boneco da tela é adiantado pela velocidade (s). " +
                                                  "0,03 tira ~25 ms de atraso visível; mais que isso passa do ponto ao parar.")]
        private float displayPredictionSeconds = 0.03f;
        [SerializeField, Min(0.5f), Tooltip("Suavização da velocidade usada na predição (Hz).")]
        private float predictionVelocityCutoff = 4f;

        private readonly BodyFrame activeBody = new BodyFrame();
        private readonly BodyFrame displayBody = new BodyFrame();
        private readonly OneEuroFilterVector3[] filters = CreateFilters();
        private readonly Vector3[] velocities = new Vector3[BodyFrame.JointCount];
        private readonly Vector3[] previousFiltered = new Vector3[BodyFrame.JointCount];
        private readonly bool[] hasPrevious = new bool[BodyFrame.JointCount];

        private bool hasActive;
        private bool activeMissing;
        private ulong activeId;
        private float lostTimer;
        private float stableTime;
        private int visibleCount;
        private int lastFrameNumber = -1;
        private double lastBodyTimestamp;
        private bool kinectEverRan;
        private bool webcamEverRan;

        // ------------------------------------------------------------------ IActiveBodyProvider

        public BodyFrame ActiveBody => hasActive ? activeBody : null;
        public bool HasActiveBody => hasActive;
        public ulong ActiveTrackingId => hasActive ? activeId : 0;
        public int VisibleBodyCount => visibleCount;
        public float StableTrackingTime => stableTime;

        public event Action<BodyFrame> ActiveBodyChanged;
        public event Action<BodyFrame> ActiveBodyUpdated;

        // ------------------------------------------------------------------ Extras

        /// <summary>
        /// Jogador ativo para DESENHAR: igual ao <see cref="ActiveBody"/>, adiantado ~30 ms pela velocidade.
        /// Atualizado no LateUpdate (desenhe no LateUpdate). Null quando não há jogador.
        /// </summary>
        public BodyFrame DisplayBody => hasActive ? displayBody : null;

        /// <summary>Fonte em uso neste momento (pode trocar no modo Auto).</summary>
        public IBodySource CurrentSource { get; private set; }

        /// <summary>O jogador ativo não aparece no frame atual, mas ainda está no período de tolerância.</summary>
        public bool IsActiveBodyMissing => hasActive && activeMissing;

        /// <summary>A fonte em uso é o mock (o cursor pode seguir o mouse).</summary>
        public bool IsUsingMock => CurrentSource != null && ReferenceEquals(CurrentSource, mockSource);

        /// <summary>Fonte da webcam (ligada/desligada pelo seletor conforme a fonte escolhida).</summary>
        public BodySourceBehaviour WebcamSource
        {
            get => webcamSource;
            set => webcamSource = value;
        }

        /// <summary>A fonte em uso é a webcam.</summary>
        public bool IsUsingWebcam => CurrentSource != null && ReferenceEquals(CurrentSource, webcamSource);

        public BodySourceMode Mode
        {
            get => mode;
            set => mode = value;
        }

        public float MinTrackedRatio
        {
            get => minTrackedRatio;
            set => minTrackedRatio = Mathf.Clamp01(value);
        }

        // ------------------------------------------------------------------ Loop

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;

            IBodySource source = ResolveSource();
            if (!ReferenceEquals(source, CurrentSource))
            {
                CurrentSource = source;
                lastFrameNumber = -1;
                LoseActive();
            }

            if (source == null || !source.IsRunning)
            {
                visibleCount = 0;
                activeMissing = true;
            }
            else PollFrame(source);

            // Tolerância: o jogador some por alguns frames (ex.: braço cruzando o corpo) e volta.
            if (hasActive && activeMissing)
            {
                lostTimer += dt;
                if (lostTimer > lostGraceSeconds) LoseActive();
            }

            bool stable = hasActive && !activeMissing && activeBody.GetTrackedRatio() >= minTrackedRatio;
            stableTime = stable ? stableTime + dt : 0f;
        }

        /// <summary>
        /// Esqueletos da webcam chegam no meio do quadro (leitura assíncrona da GPU). Pegar aqui, antes de o
        /// boneco ser desenhado (GameManager.LateUpdate), tira um quadro inteiro de atraso.
        /// </summary>
        private void LateUpdate()
        {
            IBodySource source = CurrentSource;
            if (source != null && source.IsRunning) PollFrame(source);
            UpdateDisplayBody();
        }

        private void PollFrame(IBodySource source)
        {
            if (source.FrameNumber == lastFrameNumber) return;
            lastFrameNumber = source.FrameNumber;
            ProcessFrame(source.Bodies);
        }

        /// <summary>Cópia para a tela, adiantada pela velocidade de cada joint (só o boneco usa).</summary>
        private void UpdateDisplayBody()
        {
            if (!hasActive) return;
            displayBody.CopyFrom(activeBody);
            if (displayPredictionSeconds <= 0f || activeMissing) return;

            for (int i = 0; i < BodyFrame.JointCount; i++)
            {
                JointData joint = displayBody.Joints[i];
                if (!joint.IsUsable || !hasPrevious[i]) continue;
                joint.Position += velocities[i] * displayPredictionSeconds;
                displayBody.Joints[i] = joint;
            }
        }

        private void ProcessFrame(IReadOnlyList<BodyFrame> bodies)
        {
            visibleCount = 0;
            BodyFrame current = null;
            BodyFrame best = null;
            float bestScore = float.MaxValue;

            for (int i = 0; i < bodies.Count; i++)
            {
                BodyFrame body = bodies[i];
                if (!body.IsTracked) continue;

                float distance = body.DistanceFromSensor;
                if (distance <= 0f || distance > maxDistance) continue;

                visibleCount++;
                if (hasActive && body.TrackingId == activeId) current = body;

                // Menor = melhor: mais central e mais perto da distância ideal.
                float score = Mathf.Abs(body.Root.x) + 0.5f * Mathf.Abs(distance - idealDistance);
                if (body.GetTrackedRatio(JointTrackingState.Inferred) < 0.3f) score += 10f;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = body;
                }
            }

            if (current != null)
            {
                activeMissing = false;
                lostTimer = 0f;
                ApplyBody(current);
                ActiveBodyUpdated?.Invoke(activeBody);
                return;
            }

            activeMissing = true;

            // Sem jogador ativo: adota o melhor candidato imediatamente.
            if (!hasActive && best != null)
            {
                SwitchTo(best);
            }
        }

        private void SwitchTo(BodyFrame body)
        {
            hasActive = true;
            activeMissing = false;
            activeId = body.TrackingId;
            lostTimer = 0f;
            stableTime = 0f;
            foreach (OneEuroFilterVector3 f in filters) f.Reset();
            Array.Clear(hasPrevious, 0, hasPrevious.Length);
            Array.Clear(velocities, 0, velocities.Length);

            ApplyBody(body);
            ActiveBodyChanged?.Invoke(activeBody);
            ActiveBodyUpdated?.Invoke(activeBody);
        }

        private void LoseActive()
        {
            if (!hasActive) return;

            hasActive = false;
            activeMissing = false;
            activeId = 0;
            stableTime = 0f;
            lostTimer = 0f;
            activeBody.Reset();
            ActiveBodyChanged?.Invoke(null);
        }

        private void ApplyBody(BodyFrame source)
        {
            float dt = (float)(source.Timestamp - lastBodyTimestamp);
            if (dt <= 0f || dt > 0.25f) dt = 1f / 30f; // primeiro frame ou salto de tempo
            lastBodyTimestamp = source.Timestamp;

            activeBody.CopyFrom(source);
            OneEuroParams p = IsUsingWebcam ? webcamSmoothing : smoothing;
            float velocityAlpha = 1f / (1f + 1f / (2f * Mathf.PI * predictionVelocityCutoff * dt));

            for (int i = 0; i < BodyFrame.JointCount; i++)
            {
                JointData joint = activeBody.Joints[i];
                if (!joint.IsUsable)
                {
                    // Joint sumiu: zera o filtro. Senão, quando ele volta, o filtro parte da posição
                    // antiga e o boneco "desliza" até o lugar certo.
                    filters[i].Reset();
                    hasPrevious[i] = false;
                    velocities[i] = Vector3.zero;
                    continue;
                }

                if (smoothingEnabled)
                {
                    joint.Position = filters[i].Filter(joint.Position, dt, p);
                    activeBody.Joints[i] = joint;
                }

                // Velocidade do joint JÁ filtrado (suavizada), para a predição da tela.
                if (hasPrevious[i])
                    velocities[i] = Vector3.Lerp(velocities[i], (joint.Position - previousFiltered[i]) / dt, velocityAlpha);
                previousFiltered[i] = joint.Position;
                hasPrevious[i] = true;
            }
        }

        private IBodySource ResolveSource()
        {
            if (kinectSource != null && kinectSource.IsRunning) kinectEverRan = true;
            if (webcamSource != null && webcamSource.IsRunning) webcamEverRan = true;

            BodySourceBehaviour chosen;
            switch (mode)
            {
                case BodySourceMode.Kinect: chosen = kinectSource; break;
                case BodySourceMode.Mock: chosen = mockSource; break;
                case BodySourceMode.Webcam: chosen = webcamSource; break;
                default: chosen = ResolveAuto(); break;
            }

            // A webcam só roda o modelo quando é a fonte escolhida (economiza GPU com o Kinect ligado).
            if (webcamSource != null)
            {
                bool wanted = ReferenceEquals(chosen, webcamSource);
                BodySourceStatus st = webcamSource.Status;
                if (wanted && (st == BodySourceStatus.NotStarted || st == BodySourceStatus.Stopped)) webcamSource.StartSource();
                else if (!wanted && mode != BodySourceMode.Auto && st != BodySourceStatus.NotStarted && st != BodySourceStatus.Stopped)
                    webcamSource.StopSource();
                else if (!wanted && kinectEverRan && webcamSource.IsRunning) webcamSource.StopSource();
            }

            return chosen;
        }

        private BodySourceBehaviour ResolveAuto()
        {
            // Se o Kinect já funcionou nesta sessão, continua nele mesmo desconectado
            // (a UI mostra o aviso) — trocar de fonte no meio da partida seria confuso.
            if (kinectSource != null && (kinectSource.IsRunning || kinectEverRan)) return kinectSource;

            if (webcamSource != null)
            {
                BodySourceStatus st = webcamSource.Status;
                // Ainda não tentou (ou foi parada pela tecla F2): tenta (o StartSource acontece em ResolveSource).
                if (st == BodySourceStatus.NotStarted || st == BodySourceStatus.Stopped) return webcamSource;
                // Funcionando, abrindo, ou já funcionou (câmera desconectada: mostra o aviso em vez de trocar).
                if (st == BodySourceStatus.Running || st == BodySourceStatus.Starting || webcamEverRan) return webcamSource;
                // Sem câmera / sem modelos e nunca funcionou: cai para o mock (desenvolvimento sem câmera).
            }

            if (mockSource != null) return mockSource;
            return kinectSource != null ? kinectSource : webcamSource;
        }

        private static OneEuroFilterVector3[] CreateFilters()
        {
            var result = new OneEuroFilterVector3[BodyFrame.JointCount];
            for (int i = 0; i < result.Length; i++) result[i] = new OneEuroFilterVector3();
            return result;
        }
    }
}
