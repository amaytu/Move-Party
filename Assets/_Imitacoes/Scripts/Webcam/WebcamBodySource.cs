using System;
using System.Diagnostics;
using System.Threading;
using Imitacoes.Body;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.InputSystem;
using Debug = UnityEngine.Debug;

namespace Imitacoes.Webcam
{
    /// <summary>
    /// Fonte de esqueletos pela WEBCAM, com estimativa de pose por aprendizado de máquina
    /// (BlazePose do MediaPipe rodando no Unity Inference Engine, na GPU). Substitui o Kinect no PC.
    ///
    /// <para><b>Rápido e fluido</b> (decisões medidas na simulação do pipeline, ver Docs/WEBCAM_DESEMPENHO.md):</para>
    /// <list type="bullet">
    /// <item>Toda a imagem fica na GPU: recorte/rotação por compute shader direto no tensor de entrada.</item>
    /// <item>O detector de pessoa só roda para ACHAR o jogador. Depois, cada frame usa a região do frame
    ///   anterior (landmarks auxiliares 33/34), como o MediaPipe: um modelo por frame em vez de dois.</item>
    /// <item><b>Pipeline com 2 frames na GPU</b>: a imagem nova vai para o modelo enquanto o resultado da anterior
    ///   ainda está voltando da GPU (leitura assíncrona). Sem isso, a leitura assíncrona derruba a webcam de
    ///   30 para ~20 esqueletos/s. Com 3 frames o atraso piora (fila na GPU).</item>
    /// <item><b>Sem quadros de espera</b>: a imagem é mandada para o modelo no MESMO quadro em que chega.</item>
    /// <item>Qualidade automática: modelo "full"; só troca para o "lite" (3× mais tremor) se o PC entregar
    ///   menos de <see cref="autoLiteBelowSkeletonsPerSecond"/> esqueletos/s por 3 s seguidos.</item>
    /// </list>
    ///
    /// <para><b>Fiel ao movimento:</b> usa os pontos 3D "do mundo" do BlazePose (metros, origem no quadril),
    /// não uma projeção 2D. A pontuação compara direções dos ossos em 3D, como com o Kinect.</para>
    ///
    /// <para>Um jogador por vez (o BlazePose rastreia uma pessoa), o que combina com o jogo: só o jogador da vez
    /// fica na frente da câmera.</para>
    ///
    /// <para>Teclas: <b>F3</b> troca de câmera (a escolha fica salva).</para>
    /// </summary>
    [AddComponentMenu("Imitações/Webcam Body Source")]
    [DefaultExecutionOrder(-100)] // publica o frame antes dos consumidores no mesmo Update
    public sealed class WebcamBodySource : BodySourceBehaviour, IBodySourceDiagnostics
    {
        public enum ModelQuality
        {
            /// <summary>Full; cai para Lite se o PC não acompanhar.</summary>
            Auto,
            /// <summary>Mais preciso (~13 MB).</summary>
            Full,
            /// <summary>Mais rápido (~5 MB), para PCs fracos / vídeo integrado. ~3× mais tremor.</summary>
            Lite
        }

        private const string DeviceKey = "Imitacoes.Webcam.Device";
        private const string ModelsFolder = "Models/BlazePose/";
        private const string ShaderPath = "Shaders/ImitacoesAffineSample";

        /// <summary>Frames na GPU ao mesmo tempo. 2 é o melhor na simulação (3 aumenta o atraso).</summary>
        private const int SlotCount = 2;

        [Header("Câmera")]
        [SerializeField, Tooltip("Nome da webcam. Vazio = a última escolhida (F3) ou a primeira da lista.")]
        private string deviceName = string.Empty;
        [SerializeField] private int requestedWidth = 1280;
        [SerializeField] private int requestedHeight = 720;
        [SerializeField, Tooltip("A câmera usa o valor mais próximo que suportar. Mais FPS = menos atraso da própria câmera.")]
        private int requestedFps = 60;
        [SerializeField, Range(20f, 120f), Tooltip("Campo de visão horizontal da webcam (graus). Típico: 60–78. " +
                                                   "Só afeta a distância estimada, não a pontuação.")]
        private float horizontalFov = 65f;
        [SerializeField, Tooltip("Altura aproximada da câmera em relação ao chão (m).")]
        private float cameraHeight = 1.0f;

        [Header("Modelos (vazio = carrega de Resources/Models/BlazePose)")]
        [SerializeField] private ModelAsset detectorModel;
        [SerializeField] private ModelAsset landmarkerFullModel;
        [SerializeField] private ModelAsset landmarkerLiteModel;
        [SerializeField] private ModelQuality quality = ModelQuality.Auto;
        [SerializeField, Min(5f), Tooltip("Modo Auto: troca para o Lite se o PC entregar menos esqueletos por segundo " +
                                          "que isso, por 3 s seguidos (com a câmera a 24+ fps).")]
        private float autoLiteBelowSkeletonsPerSecond = 15f;

        [Header("Detecção")]
        [SerializeField, Range(0.1f, 0.99f)] private float detectionThreshold = 0.5f;
        [SerializeField, Range(0.1f, 0.99f), Tooltip("Abaixo disso o landmarker \"perdeu\" a pessoa e o detector volta a procurar.")]
        private float presenceThreshold = 0.5f;
        [SerializeField, Range(0.1f, 0.9f), Tooltip("Visibilidade mínima para o joint contar como rastreado.")]
        private float trackedVisibility = 0.5f;
        [SerializeField, Min(0f), Tooltip("Sumiu por mais que isso (s) = outra pessoa (novo TrackingId).")]
        private float newPersonAfterSeconds = 1f;
        [SerializeField, Range(0f, 1f), Tooltip("Suavização da distância estimada (s). Só afeta a posição absoluta.")]
        private float distanceSmoothing = 0.25f;
        [SerializeField, Min(0.5f), Tooltip("Sem imagem nova por esse tempo (s) = câmera parou.")]
        private float stalledSeconds = 3f;

        // ------------------------------------------------------------------ Estado público (F1)

        public override string SourceName => $"Webcam ({ShortDeviceName}, {ActiveModelName})";

        /// <summary>Imagem da câmera (para uma prévia na tela, se quiser).</summary>
        public WebCamTexture CameraTexture => webcam;

        /// <summary>Imagens por segundo que a câmera está entregando de fato.</summary>
        public float CameraFps { get; private set; }

        /// <summary>Esqueletos por segundo (com o jogador rastreado).</summary>
        public float TrackingFps { get; private set; }

        /// <summary>Da imagem chegar na Unity até o esqueleto ser publicado (ms, média). Não inclui o atraso
        /// interno da câmera (exposição + USB), que não dá para medir por software.</summary>
        public float ImageToSkeletonMs { get; private set; }

        /// <summary>Do envio para a GPU até o resultado voltar (ms, média).</summary>
        public float GpuRoundTripMs { get; private set; }

        public string ActiveModelName { get; private set; } = "-";

        public string DiagnosticsSummary =>
            $"câmera {CameraFps:0} fps ({(webcam != null ? $"{webcam.width}x{webcam.height}" : "-")}) · {TrackingFps:0} esqueletos/s · " +
            $"imagem→esqueleto {ImageToSkeletonMs:0} ms (GPU+leitura {GpuRoundTripMs:0} ms) · modelo {ActiveModelName}";

        // ------------------------------------------------------------------ Interno

        private WebCamTexture webcam;
        private string currentDevice = string.Empty;
        private CancellationTokenSource cancellation;
        private ComputeShader sampleShader;
        private Vector2[] anchors;
        private readonly BlazePoseDecoder.Point[] points = new BlazePoseDecoder.Point[BlazePoseDecoder.LandmarkCount];

        private double lastImageTime;
        private float retryTimer;

        private bool tracking;
        private bool detecting;
        private Vector2 roiCenter, roiScale;
        private uint trackingId = 1;
        private double lostSince = -1;
        private float smoothedDistance;
        private double lastBodyTime;
        private bool usingLite;
        private bool swapToLite;
        private float slowTime;
        private int dispatchSeq;
        private int appliedSeq;
        private double lastPublishTime;

        private string ShortDeviceName => string.IsNullOrEmpty(currentDevice) ? "nenhuma" : currentDevice;

        // ------------------------------------------------------------------ Ciclo de vida

        /// <summary>Não liga sozinha: o <c>ActiveBodySelector</c> liga quando a webcam for a fonte escolhida
        /// (assim, com o Kinect conectado, a GPU não fica rodando o modelo à toa).</summary>
        protected override void OnEnable() { }

        protected override void OnStartSource()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                SetStatus(BodySourceStatus.Error, "Esta placa de vídeo não suporta compute shaders (necessário para a webcam).");
                return;
            }

            // "==" de propósito (e não "??="): objetos da Unity têm o próprio teste de nulo.
            if (detectorModel == null) detectorModel = Resources.Load<ModelAsset>(ModelsFolder + "pose_detection");
            if (landmarkerFullModel == null) landmarkerFullModel = Resources.Load<ModelAsset>(ModelsFolder + "pose_landmarks_detector_full");
            if (landmarkerLiteModel == null) landmarkerLiteModel = Resources.Load<ModelAsset>(ModelsFolder + "pose_landmarks_detector_lite");
            if (sampleShader == null) sampleShader = Resources.Load<ComputeShader>(ShaderPath);

            if (detectorModel == null || (landmarkerFullModel == null && landmarkerLiteModel == null))
            {
                SetStatus(BodySourceStatus.Error, "Modelos de pose não encontrados. No editor: Imitações ▸ Webcam ▸ Baixar modelos.");
                Debug.LogWarning("[Imitações] Webcam desativada: " + StatusMessage, this);
                return;
            }
            if (sampleShader == null)
            {
                SetStatus(BodySourceStatus.Error, $"Shader não encontrado: Resources/{ShaderPath}.compute");
                return;
            }

            anchors ??= BlazePoseDecoder.CreateAnchors();
            TryOpenCamera();
        }

        protected override void OnStopSource()
        {
            cancellation?.Cancel();
            cancellation = null;
            CloseCamera();
        }

        private void OnDestroy()
        {
            cancellation?.Cancel();
            CloseCamera();
        }

        private void Update()
        {
            BodySourceStatus status = Status;
            if (status == BodySourceStatus.NotStarted || status == BodySourceStatus.Stopped || status == BodySourceStatus.Error) return;

            Keyboard kb = Keyboard.current;
            if (kb != null && kb.f3Key.wasPressedThisFrame) NextCamera();

            if (webcam == null)
            {
                // Sem câmera: tenta de novo de tempos em tempos (alguém pode conectar uma).
                retryTimer += Time.unscaledDeltaTime;
                if (retryTimer >= 2f)
                {
                    retryTimer = 0f;
                    TryOpenCamera();
                }
                return;
            }

            double now = Time.unscaledTimeAsDouble;
            if (webcam.didUpdateThisFrame)
            {
                if (lastImageTime > 0)
                {
                    float fps = 1f / Mathf.Max(0.001f, (float)(now - lastImageTime));
                    CameraFps = CameraFps <= 0f ? fps : Mathf.Lerp(CameraFps, fps, 0.1f);
                }
                lastImageTime = now;
                if (status != BodySourceStatus.Running && webcam.width > 16) SetStatus(BodySourceStatus.Running, string.Empty);
            }
            else if (status == BodySourceStatus.Running && now - lastImageTime > stalledSeconds)
            {
                SetStatus(BodySourceStatus.SensorUnavailable, "A webcam parou de enviar imagens. Verifique o cabo ou se outro programa está usando a câmera.");
                PublishEmpty();
            }

            // Esqueletos/s cai para zero se nada chegar.
            if (now - lastPublishTime > 0.5) TrackingFps = Mathf.Lerp(TrackingFps, 0f, 0.1f);
        }

        // ------------------------------------------------------------------ Câmera

        private void TryOpenCamera()
        {
            WebCamDevice[] devices = WebCamTexture.devices;
            if (devices.Length == 0)
            {
                SetStatus(BodySourceStatus.SensorUnavailable, "Nenhuma webcam encontrada. Conecte uma câmera.");
                return;
            }

            string wanted = !string.IsNullOrEmpty(deviceName) ? deviceName : PlayerPrefs.GetString(DeviceKey, string.Empty);
            string chosen = devices[0].name;
            foreach (WebCamDevice d in devices)
                if (d.name == wanted) chosen = d.name;

            OpenCamera(chosen);
        }

        private void OpenCamera(string device)
        {
            cancellation?.Cancel();
            CloseCamera();

            currentDevice = device;
            webcam = new WebCamTexture(device, requestedWidth, requestedHeight, requestedFps) { name = "Webcam " + device };
            webcam.Play();
            lastImageTime = 0;
            CameraFps = 0f;
            tracking = false;
            detecting = false;
            SetStatus(BodySourceStatus.Starting, "Abrindo a webcam...");

            cancellation = new CancellationTokenSource();
            _ = RunAsync(cancellation.Token);
        }

        private void CloseCamera()
        {
            if (webcam == null) return;
            if (webcam.isPlaying) webcam.Stop();
            Destroy(webcam);
            webcam = null;
        }

        /// <summary>F3: próxima câmera da lista (fica salva para as próximas vezes).</summary>
        public void NextCamera()
        {
            WebCamDevice[] devices = WebCamTexture.devices;
            if (devices.Length <= 1) return;
            int index = Array.FindIndex(devices, d => d.name == currentDevice);
            string next = devices[(index + 1) % devices.Length].name;
            PlayerPrefs.SetString(DeviceKey, next);
            Debug.Log($"[Imitações] Webcam: {next}", this);
            OpenCamera(next);
        }

        // ------------------------------------------------------------------ Loop de despacho

        /// <summary>
        /// Uma volta por quadro: se chegou imagem nova e há vaga na GPU, manda para o modelo AGORA.
        /// Cada envio roda em paralelo (<see cref="ProcessAsync"/>); os resultados voltam em ordem.
        /// </summary>
        private async Awaitable RunAsync(CancellationToken token)
        {
            Pipeline pipeline = null;
            try
            {
                usingLite = landmarkerFullModel == null || (quality == ModelQuality.Lite && landmarkerLiteModel != null);
                pipeline = new Pipeline(detectorModel, usingLite ? landmarkerLiteModel : landmarkerFullModel, sampleShader, SlotCount);
                ActiveModelName = usingLite ? "lite" : "full";
                swapToLite = false;
                slowTime = 0f;

                bool pendingImage = false;
                double pendingImageTime = 0;

                while (true)
                {
                    await Awaitable.NextFrameAsync(token);
                    if (webcam == null || !webcam.isPlaying || webcam.width <= 16) continue;

                    // Olha a câmera direto (não depende da ordem dos Updates): imagem nova sai neste quadro.
                    if (webcam.didUpdateThisFrame)
                    {
                        pendingImage = true;
                        pendingImageTime = Time.unscaledTimeAsDouble;
                    }

                    if (swapToLite && !pipeline.AnyBusy)
                    {
                        pipeline.ReplaceLandmarkers(landmarkerLiteModel);
                        usingLite = true;
                        swapToLite = false;
                        ActiveModelName = "lite";
                    }

                    if (!pendingImage || swapToLite) continue;

                    // Sem rastreamento: o detector precisa da GPU só para ele (não há região para os outros).
                    bool needDetector = !tracking;
                    if (needDetector && (detecting || pipeline.AnyBusy)) continue;

                    Slot slot = pipeline.FreeSlot();
                    if (slot == null) continue; // GPU cheia: a imagem mais nova espera o próximo quadro

                    pendingImage = false;
                    _ = ProcessAsync(pipeline, slot, needDetector, ++dispatchSeq, pendingImageTime, token);
                }
            }
            catch (OperationCanceledException)
            {
                // parada normal (StopSource, troca de câmera, fim do Play)
            }
            catch (Exception e)
            {
                Debug.LogException(e, this);
                if (!token.IsCancellationRequested)
                    SetStatus(BodySourceStatus.Error, "Falha no rastreamento pela webcam: " + e.Message);
            }
            finally
            {
                if (pipeline != null)
                {
                    // Espera os frames que ainda estão na GPU antes de liberar a memória (no máx. ~1 s).
                    for (int i = 0; i < 60 && pipeline.AnyBusy; i++) await Awaitable.NextFrameAsync();
                    pipeline.Dispose();
                }
            }
        }

        /// <summary>Um frame: (detector) → landmarker → esqueleto. Vários podem estar em andamento.</summary>
        private async Awaitable ProcessAsync(Pipeline pipeline, Slot slot, bool runDetector, int seq, double imageTime, CancellationToken token)
        {
            slot.Busy = true;
            if (runDetector) detecting = true;
            try
            {
                int width = webcam.width, height = webcam.height;
                bool flip = webcam.videoVerticallyMirrored;
                var clock = Stopwatch.StartNew();
                Vector2 center = roiCenter, scale = roiScale;

                // 1) Sem rastreamento: o detector procura a pessoa na imagem inteira.
                if (runDetector)
                {
                    Affine2D toImage = BlazePoseDecoder.DetectorTransform(width, height);
                    pipeline.Sample(webcam, pipeline.DetectorInput, toImage, flip);
                    pipeline.Detector.Schedule(pipeline.DetectorInput);

                    var boxesRead = (pipeline.Detector.PeekOutput("Identity") as Tensor<float>).ReadbackAndCloneAsync();
                    var scoresRead = (pipeline.Detector.PeekOutput("Identity_1") as Tensor<float>).ReadbackAndCloneAsync();
                    using Tensor<float> boxes = await boxesRead;
                    using Tensor<float> scores = await scoresRead;
                    token.ThrowIfCancellationRequested();

                    if (!BlazePoseDecoder.DecodeDetection(i => scores[i], i => boxes[i], anchors, toImage, detectionThreshold,
                            out center, out scale, out _))
                    {
                        if (seq > appliedSeq)
                        {
                            appliedSeq = seq;
                            PublishEmpty();
                        }
                        return;
                    }
                }

                // 2) Landmarker no recorte da pessoa (região do frame anterior, ou do detector).
                Affine2D roi = BlazePoseDecoder.RoiTransform(center, scale, out float rotation);
                pipeline.Sample(webcam, slot.Input, roi, flip);
                slot.Landmarker.Schedule(slot.Input);

                var landmarksRead = (slot.Landmarker.PeekOutput("Identity") as Tensor<float>).ReadbackAndCloneAsync();
                var presenceRead = (slot.Landmarker.PeekOutput("Identity_1") as Tensor<float>).ReadbackAndCloneAsync();
                var worldRead = (slot.Landmarker.PeekOutput("Identity_4") as Tensor<float>).ReadbackAndCloneAsync();
                using Tensor<float> landmarks = await landmarksRead;
                using Tensor<float> presence = await presenceRead;
                using Tensor<float> world = await worldRead;
                token.ThrowIfCancellationRequested();

                // Um frame mais novo já chegou antes deste: descarta (nunca volta no tempo).
                if (seq <= appliedSeq) return;
                appliedSeq = seq;

                clock.Stop();
                GpuRoundTripMs = Smooth(GpuRoundTripMs, (float)clock.Elapsed.TotalMilliseconds);

                if (presence[0] < presenceThreshold)
                {
                    tracking = false; // perdeu: o detector procura de novo
                    PublishEmpty();
                    return;
                }

                BlazePoseDecoder.DecodeLandmarks(i => landmarks[i], i => world[i], roi, rotation, width, height, points);

                // Próximos frames: a região vem dos landmarks auxiliares (centro do corpo + ponto de escala).
                tracking = true;
                roiCenter = points[BlazePoseDecoder.AuxCenter].Image;
                roiScale = points[BlazePoseDecoder.AuxScale].Image;

                PublishBody(width, height, imageTime);
                MeasureAndAdapt(imageTime);
            }
            catch (OperationCanceledException)
            {
                // parada normal
            }
            catch (Exception e)
            {
                Debug.LogException(e, this);
                if (!token.IsCancellationRequested)
                    SetStatus(BodySourceStatus.Error, "Falha no rastreamento pela webcam: " + e.Message);
            }
            finally
            {
                slot.Busy = false;
                if (runDetector) detecting = false;
            }
        }

        private void PublishBody(int width, int height, double imageTime)
        {
            var settings = new BlazePoseDecoder.BodySettings
            {
                HorizontalFovDegrees = horizontalFov,
                CameraHeight = cameraHeight,
                TrackedVisibility = trackedVisibility,
                InferredPresence = 0.3f,
            };

            float distance = BlazePoseDecoder.EstimateDistance(points, width, settings);
            float dt = (float)(imageTime - lastBodyTime);
            lastBodyTime = imageTime;
            if (distance <= 0f) distance = smoothedDistance > 0f ? smoothedDistance : 3f;
            if (smoothedDistance <= 0f || dt > 0.5f || distanceSmoothing <= 0f) smoothedDistance = distance;
            else smoothedDistance = Mathf.Lerp(smoothedDistance, distance, 1f - Mathf.Exp(-dt / distanceSmoothing));
            float clamped = Mathf.Clamp(smoothedDistance, 0.8f, 4.0f);

            if (lostSince >= 0 && imageTime - lostSince > newPersonAfterSeconds) trackingId++;
            lostSince = -1;

            BeginFrame();
            BodyFrame body = AcquireBody();
            body.IsTracked = true;
            body.TrackingId = trackingId;
            body.Timestamp = imageTime; // hora em que a IMAGEM chegou (espaçamento real entre amostras)
            BlazePoseDecoder.FillBody(points, clamped, width, height, settings, body);
            PublishFrame(imageTime);
        }

        private void PublishEmpty()
        {
            double now = Time.unscaledTimeAsDouble;
            if (lostSince < 0) lostSince = now;
            BeginFrame();
            PublishFrame(now);
        }

        /// <summary>Mede o ritmo e o atraso; no modo Auto troca para o lite se o PC não acompanhar.</summary>
        private void MeasureAndAdapt(double imageTime)
        {
            double now = Time.unscaledTimeAsDouble;
            ImageToSkeletonMs = Smooth(ImageToSkeletonMs, (float)(now - imageTime) * 1000f);

            if (lastPublishTime > 0)
            {
                float rate = 1f / Mathf.Max(0.001f, (float)(now - lastPublishTime));
                TrackingFps = TrackingFps <= 0f ? rate : Mathf.Lerp(TrackingFps, rate, 0.1f);
            }
            float sinceLast = (float)(now - lastPublishTime);
            lastPublishTime = now;

            // Lite só quando o PC realmente não dá conta: ele treme ~3× mais (medido no modelo).
            if (quality != ModelQuality.Auto || usingLite || landmarkerLiteModel == null) return;
            bool cameraOk = CameraFps >= 24f;
            if (cameraOk && TrackingFps < autoLiteBelowSkeletonsPerSecond && sinceLast < 0.5f) slowTime += sinceLast;
            else slowTime = 0f;

            if (slowTime < 3f) return;
            Debug.Log($"[Imitações] Webcam: {TrackingFps:0} esqueletos/s com a câmera a {CameraFps:0} fps; trocando para o modelo lite.", this);
            swapToLite = true;
            slowTime = 0f;
        }

        private static float Smooth(float current, float sample) => current <= 0f ? sample : Mathf.Lerp(current, sample, 0.1f);

        // ------------------------------------------------------------------ Modelos na GPU

        /// <summary>Um "lugar" na GPU: landmarker + tensor de entrada próprios (dois frames não disputam memória).</summary>
        private sealed class Slot
        {
            public Worker Landmarker;
            public Tensor<float> Input;
            public bool Busy;
        }

        /// <summary>Detector + <see cref="Slot"/>s + shader de recorte. Vive enquanto a câmera estiver aberta.</summary>
        private sealed class Pipeline : IDisposable
        {
            private static readonly int SourceId = Shader.PropertyToID("_Source");
            private static readonly int OutputId = Shader.PropertyToID("_Output");
            private static readonly int OutWidthId = Shader.PropertyToID("_OutWidth");
            private static readonly int OutHeightId = Shader.PropertyToID("_OutHeight");
            private static readonly int SrcWidthId = Shader.PropertyToID("_SrcWidth");
            private static readonly int SrcHeightId = Shader.PropertyToID("_SrcHeight");
            private static readonly int Affine0Id = Shader.PropertyToID("_Affine0");
            private static readonly int Affine1Id = Shader.PropertyToID("_Affine1");
            private static readonly int FlipVId = Shader.PropertyToID("_FlipV");
            private static readonly int ToSrgbId = Shader.PropertyToID("_ToSrgb");

            private readonly ComputeShader shader;
            private readonly int kernel;
            private readonly Slot[] slots;

            public Worker Detector { get; }
            public Tensor<float> DetectorInput { get; }

            public Pipeline(ModelAsset detector, ModelAsset landmarker, ComputeShader sampleShader, int slotCount)
            {
                shader = sampleShader;
                kernel = shader.FindKernel("Sample");
                Detector = new Worker(ModelLoader.Load(detector), BackendType.GPUCompute);
                int d = BlazePoseDecoder.DetectorInputSize, l = BlazePoseDecoder.LandmarkerInputSize;
                DetectorInput = new Tensor<float>(new TensorShape(1, d, d, 3));

                slots = new Slot[slotCount];
                for (int i = 0; i < slotCount; i++)
                    slots[i] = new Slot
                    {
                        // Um Model por worker: a documentação não garante que dá para compartilhar.
                        Landmarker = new Worker(ModelLoader.Load(landmarker), BackendType.GPUCompute),
                        Input = new Tensor<float>(new TensorShape(1, l, l, 3)),
                    };
            }

            public bool AnyBusy
            {
                get
                {
                    foreach (Slot s in slots) if (s.Busy) return true;
                    return false;
                }
            }

            public Slot FreeSlot()
            {
                foreach (Slot s in slots) if (!s.Busy) return s;
                return null;
            }

            /// <summary>Troca o modelo dos landmarkers. Só com nenhum frame em andamento.</summary>
            public void ReplaceLandmarkers(ModelAsset landmarker)
            {
                foreach (Slot s in slots)
                {
                    s.Landmarker.Dispose();
                    s.Landmarker = new Worker(ModelLoader.Load(landmarker), BackendType.GPUCompute);
                }
            }

            /// <summary>Preenche <paramref name="target"/> (NHWC) com a imagem transformada por <paramref name="tensorToImage"/>.</summary>
            public void Sample(Texture source, Tensor<float> target, Affine2D tensorToImage, bool flipVertical)
            {
                ComputeTensorData data = ComputeTensorData.Pin(target, false);
                int outHeight = target.shape[1], outWidth = target.shape[2];

                shader.SetTexture(kernel, SourceId, source);
                shader.SetBuffer(kernel, OutputId, data.buffer);
                shader.SetInt(OutWidthId, outWidth);
                shader.SetInt(OutHeightId, outHeight);
                shader.SetFloat(SrcWidthId, source.width);
                shader.SetFloat(SrcHeightId, source.height);
                shader.SetVector(Affine0Id, new Vector4(tensorToImage.A, tensorToImage.B, tensorToImage.C, 0f));
                shader.SetVector(Affine1Id, new Vector4(tensorToImage.D, tensorToImage.E, tensorToImage.F, 0f));
                shader.SetInt(FlipVId, flipVertical ? 1 : 0);
                shader.SetInt(ToSrgbId, QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0);
                shader.Dispatch(kernel, (outWidth + 7) / 8, (outHeight + 7) / 8, 1);
            }

            public void Dispose()
            {
                Detector?.Dispose();
                DetectorInput?.Dispose();
                foreach (Slot s in slots)
                {
                    s.Landmarker?.Dispose();
                    s.Input?.Dispose();
                }
            }
        }
    }
}
