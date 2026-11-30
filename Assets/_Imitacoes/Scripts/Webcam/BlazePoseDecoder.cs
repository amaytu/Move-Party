using System;
using Imitacoes.Body;
using UnityEngine;

namespace Imitacoes.Webcam
{
    /// <summary>
    /// Transformação afim 2D: <c>x' = A·x + B·y + C</c>, <c>y' = D·x + E·y + F</c>.
    /// Todas as coordenadas de imagem aqui são em PIXELS com Y para BAIXO (convenção do MediaPipe).
    /// </summary>
    public readonly struct Affine2D
    {
        public readonly float A, B, C, D, E, F;

        public Affine2D(float a, float b, float c, float d, float e, float f)
        {
            A = a; B = b; C = c; D = d; E = e; F = f;
        }

        public static Affine2D Identity => new Affine2D(1, 0, 0, 0, 1, 0);
        public static Affine2D Translation(float x, float y) => new Affine2D(1, 0, x, 0, 1, y);
        public static Affine2D Scale(float s) => new Affine2D(s, 0, 0, 0, s, 0);

        public static Affine2D Rotation(float radians)
        {
            float c = Mathf.Cos(radians), s = Mathf.Sin(radians);
            return new Affine2D(c, -s, 0, s, c, 0);
        }

        /// <summary>Composição: aplica <paramref name="b"/> primeiro e depois <paramref name="a"/>.</summary>
        public static Affine2D operator *(Affine2D a, Affine2D b) => new Affine2D(
            a.A * b.A + a.B * b.D, a.A * b.B + a.B * b.E, a.A * b.C + a.B * b.F + a.C,
            a.D * b.A + a.E * b.D, a.D * b.B + a.E * b.E, a.D * b.C + a.E * b.F + a.F);

        public Vector2 Apply(float x, float y) => new Vector2(A * x + B * y + C, D * x + E * y + F);

        /// <summary>Aplica só a parte linear (direções, sem translação).</summary>
        public Vector2 ApplyVector(float x, float y) => new Vector2(A * x + B * y, D * x + E * y);
    }

    /// <summary>
    /// Matemática do BlazePose (MediaPipe) sem depender do motor de inferência — testável à parte.
    ///
    /// <para><b>Pipeline</b> (o mesmo do MediaPipe):</para>
    /// <list type="number">
    /// <item><b>Detector</b> (224×224, imagem inteira com tarja): acha a pessoa. Só roda quando o rastreamento se perde.</item>
    /// <item><b>Região de interesse (ROI)</b>: quadrado girado centrado no quadril, que cobre o corpo inteiro.
    ///   Vem do detector (keypoints 0 e 1) ou, nos frames seguintes, dos landmarks auxiliares 33 e 34 do frame anterior.</item>
    /// <item><b>Landmarker</b> (256×256, recorte da ROI): 33 pontos com visibilidade + 33 pontos 3D "do mundo", em metros,
    ///   com origem no quadril. São os pontos 3D que alimentam a pontuação.</item>
    /// </list>
    /// </summary>
    public static class BlazePoseDecoder
    {
        public const int DetectorInputSize = 224;
        public const int LandmarkerInputSize = 256;
        public const int AnchorCount = 2254;
        public const int DetectorBoxValues = 12;     // caixa (4) + 4 keypoints (8)
        public const int LandmarkCount = 39;         // 33 do corpo + 6 auxiliares
        public const int LandmarkValues = 5;         // x, y, z, visibilidade, presença
        public const int WorldLandmarkCount = 39;

        /// <summary>Margem do quadrado da ROI em relação ao círculo do corpo (MediaPipe usa 1,25).</summary>
        public const float RoiScale = 1.25f;

        // Índices dos landmarks do BlazePose (33 pontos).
        public const int Nose = 0, LeftEar = 7, RightEar = 8;
        public const int LeftShoulder = 11, RightShoulder = 12, LeftElbow = 13, RightElbow = 14;
        public const int LeftWrist = 15, RightWrist = 16, LeftPinky = 17, RightPinky = 18;
        public const int LeftIndex = 19, RightIndex = 20, LeftThumb = 21, RightThumb = 22;
        public const int LeftHip = 23, RightHip = 24, LeftKnee = 25, RightKnee = 26;
        public const int LeftAnkle = 27, RightAnkle = 28, LeftFootIndex = 31, RightFootIndex = 32;
        public const int AuxCenter = 33, AuxScale = 34;

        // ------------------------------------------------------------------ Âncoras do detector

        /// <summary>
        /// Âncoras SSD do detector de pose (mesmas do anchors.csv do MediaPipe): grades 28×28 (2 por célula),
        /// 14×14 (2) e 7×7 (6) = 2254. Centro normalizado (0..1); largura/altura fixas = 1.
        /// </summary>
        public static Vector2[] CreateAnchors()
        {
            var anchors = new Vector2[AnchorCount];
            int k = 0;
            AddGrid(anchors, ref k, 28, 2);
            AddGrid(anchors, ref k, 14, 2);
            AddGrid(anchors, ref k, 7, 6);
            return anchors;
        }

        private static void AddGrid(Vector2[] anchors, ref int k, int size, int perCell)
        {
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    for (int n = 0; n < perCell; n++)
                        anchors[k++] = new Vector2((x + 0.5f) / size, (y + 0.5f) / size);
        }

        // ------------------------------------------------------------------ Transformações

        /// <summary>Tensor do detector → imagem: a imagem inteira, centralizada num quadrado (tarjas pretas).</summary>
        public static Affine2D DetectorTransform(int imageWidth, int imageHeight)
        {
            float size = Mathf.Max(imageWidth, imageHeight);
            return Affine2D.Translation((imageWidth - size) * 0.5f, (imageHeight - size) * 0.5f)
                   * Affine2D.Scale(size / DetectorInputSize);
        }

        /// <summary>
        /// Tensor do landmarker → imagem, a partir de dois pontos na imagem: o centro do corpo (quadril)
        /// e o ponto de escala (acima da cabeça). O recorte fica com o corpo em pé, de cabeça para cima.
        /// </summary>
        public static Affine2D RoiTransform(Vector2 center, Vector2 scalePoint, out float rotation)
        {
            Vector2 d = scalePoint - center;
            float radius = RoiScale * d.magnitude;
            rotation = Mathf.Atan2(d.y, d.x) + Mathf.PI * 0.5f; // 0 quando o corpo já está em pé
            float half = LandmarkerInputSize * 0.5f;
            return Affine2D.Translation(center.x, center.y)
                   * Affine2D.Rotation(rotation)
                   * Affine2D.Scale(radius / half)
                   * Affine2D.Translation(-half, -half);
        }

        public static float Sigmoid(float x) => 1f / (1f + Mathf.Exp(-x));

        // ------------------------------------------------------------------ Detector

        /// <summary>
        /// Melhor detecção: maior pontuação entre as 2254 âncoras.
        /// Devolve false se ficar abaixo do limiar. Os pontos saem em pixels da imagem.
        /// </summary>
        public static bool DecodeDetection(Func<int, float> score, Func<int, float> box, Vector2[] anchors,
            Affine2D detectorToImage, float threshold, out Vector2 center, out Vector2 scalePoint, out float confidence)
        {
            int best = -1;
            float bestLogit = float.NegativeInfinity;
            for (int i = 0; i < AnchorCount; i++)
            {
                float s = score(i);
                if (s > bestLogit)
                {
                    bestLogit = s;
                    best = i;
                }
            }

            confidence = best >= 0 ? Sigmoid(Mathf.Clamp(bestLogit, -100f, 100f)) : 0f;
            center = scalePoint = default;
            if (best < 0 || confidence < threshold) return false;

            Vector2 anchor = anchors[best] * DetectorInputSize;
            int o = best * DetectorBoxValues;
            center = detectorToImage.Apply(anchor.x + box(o + 4), anchor.y + box(o + 5));
            scalePoint = detectorToImage.Apply(anchor.x + box(o + 6), anchor.y + box(o + 7));
            return true;
        }

        // ------------------------------------------------------------------ Landmarks → corpo

        /// <summary>Parâmetros da conversão para o referencial do jogo.</summary>
        public struct BodySettings
        {
            /// <summary>Campo de visão horizontal da webcam (graus). Só afeta distância e posição absolutas.</summary>
            public float HorizontalFovDegrees;
            /// <summary>Altura da câmera em relação ao chão (m), para a altura do quadril fazer sentido.</summary>
            public float CameraHeight;
            /// <summary>Visibilidade mínima para o joint contar como "Tracked".</summary>
            public float TrackedVisibility;
            /// <summary>Presença mínima para o joint contar como "Inferred".</summary>
            public float InferredPresence;

            public static BodySettings Default => new BodySettings
            {
                HorizontalFovDegrees = 65f,
                CameraHeight = 1.0f,
                TrackedVisibility = 0.5f,
                InferredPresence = 0.3f,
            };
        }

        /// <summary>Um ponto decodificado: pixel na imagem, posição 3D (referencial do jogo, relativa ao quadril) e confiança.</summary>
        public struct Point
        {
            public Vector2 Image;
            public Vector3 Body;
            public float Visibility;
            public float Presence;
            public bool InFrame;
        }

        /// <summary>
        /// Converte as saídas do landmarker em pontos.
        /// <para><b>Referencial:</b> os pontos 3D do modelo vêm no referencial do RECORTE (girado), com X para a direita
        /// da imagem, Y para baixo e Z se afastando da câmera. Desfazemos a rotação do recorte e convertemos para o
        /// referencial do jogo (ver <see cref="BodyFrame"/>): +X = direita do jogador, +Y = cima, +Z = em direção à câmera.
        /// Com o jogador de frente, a direita dele aparece à ESQUERDA da imagem, então (x, y, z) → (−x, −y, −z).</para>
        /// </summary>
        public static void DecodeLandmarks(Func<int, float> landmarks, Func<int, float> world, Affine2D roiToImage,
            float roiRotation, int imageWidth, int imageHeight, Point[] result)
        {
            Affine2D unrotate = Affine2D.Rotation(roiRotation);
            float margin = 0.02f * Mathf.Max(imageWidth, imageHeight);

            for (int i = 0; i < LandmarkCount; i++)
            {
                int o = i * LandmarkValues;
                Vector2 img = roiToImage.Apply(landmarks(o), landmarks(o + 1));
                Vector2 w = unrotate.ApplyVector(world(i * 3), world(i * 3 + 1));
                result[i] = new Point
                {
                    Image = img,
                    Body = new Vector3(-w.x, -w.y, -world(i * 3 + 2)),
                    Visibility = Sigmoid(landmarks(o + 3)),
                    Presence = Sigmoid(landmarks(o + 4)),
                    InFrame = img.x >= -margin && img.x <= imageWidth + margin && img.y >= -margin && img.y <= imageHeight + margin,
                };
            }
        }

        /// <summary>
        /// Distância da câmera (m), pela razão entre o tamanho real dos ossos (pontos 3D) e o tamanho em pixels.
        /// Usa o segundo menor valor entre vários ossos: o osso menos encurtado pela perspectiva é o mais confiável,
        /// e descartar o mínimo absoluto tira os erros isolados. Devolve 0 se não houver ossos suficientes.
        /// </summary>
        public static float EstimateDistance(Point[] p, int imageWidth, in BodySettings settings)
        {
            float focal = FocalLength(imageWidth, settings);
            float smallest = float.MaxValue, second = float.MaxValue;
            int count = 0;

            foreach ((int a, int b) in DistanceBones)
            {
                if (p[a].Visibility < 0.5f || p[b].Visibility < 0.5f || !p[a].InFrame || !p[b].InFrame) continue;
                float pixels = Vector2.Distance(p[a].Image, p[b].Image);
                if (pixels < 12f) continue;
                float ratio = Vector3.Distance(p[a].Body, p[b].Body) / pixels;
                count++;
                if (ratio < smallest) { second = smallest; smallest = ratio; }
                else if (ratio < second) second = ratio;
            }

            if (count == 0) return 0f;
            return focal * (count >= 3 ? second : smallest);
        }

        private static readonly (int, int)[] DistanceBones =
        {
            (LeftShoulder, RightShoulder), (LeftHip, RightHip),
            (LeftShoulder, LeftHip), (RightShoulder, RightHip),
            (LeftShoulder, LeftElbow), (RightShoulder, RightElbow),
            (LeftHip, LeftKnee), (RightHip, RightKnee),
            (LeftKnee, LeftAnkle), (RightKnee, RightAnkle),
        };

        public static float FocalLength(int imageWidth, in BodySettings settings)
            => imageWidth * 0.5f / Mathf.Tan(0.5f * Mathf.Deg2Rad * Mathf.Clamp(settings.HorizontalFovDegrees, 20f, 150f));

        /// <summary>
        /// Monta o <see cref="BodyFrame"/> (25 joints do Kinect v2) a partir dos 33 pontos do BlazePose.
        /// Joints que o BlazePose não tem (base/meio da coluna, pescoço) são derivados.
        /// </summary>
        public static void FillBody(Point[] p, float distance, int imageWidth, int imageHeight, in BodySettings settings, BodyFrame body)
        {
            float focal = FocalLength(imageWidth, settings);

            // Onde está o quadril: pixel do quadril + distância → posição em metros na frente da câmera.
            Vector2 hipPixel = (p[LeftHip].Image + p[RightHip].Image) * 0.5f;
            var root = new Vector3(
                -(hipPixel.x - imageWidth * 0.5f) / focal * distance,     // direita da imagem = esquerda do jogador
                settings.CameraHeight - (hipPixel.y - imageHeight * 0.5f) / focal * distance,
                -distance);

            Vector3 hipCenter = (p[LeftHip].Body + p[RightHip].Body) * 0.5f;
            Vector3 shoulderCenter = (p[LeftShoulder].Body + p[RightShoulder].Body) * 0.5f;

            void Set(JointId id, Vector3 local, JointTrackingState state)
                => body.SetJoint(id, root + (local - hipCenter), Quaternion.identity, state);

            BodySettings cfg = settings; // funções locais não podem capturar parâmetros "in"
            JointTrackingState S(int i) => StateOf(p[i], cfg);
            JointTrackingState Min(JointTrackingState a, JointTrackingState b) => a < b ? a : b;

            JointTrackingState hips = Min(S(LeftHip), S(RightHip));
            JointTrackingState shoulders = Min(S(LeftShoulder), S(RightShoulder));
            JointTrackingState spine = Min(hips, shoulders);

            Set(JointId.SpineBase, hipCenter, hips);
            Set(JointId.SpineMid, Vector3.Lerp(hipCenter, shoulderCenter, 0.5f), spine);
            Set(JointId.SpineShoulder, shoulderCenter, shoulders);

            // Cabeça: centro entre as orelhas (como o joint Head do Kinect); se não der, o nariz.
            JointTrackingState ears = Min(S(LeftEar), S(RightEar));
            bool earsOk = ears != JointTrackingState.NotTracked;
            Vector3 head = earsOk ? (p[LeftEar].Body + p[RightEar].Body) * 0.5f : p[Nose].Body;
            JointTrackingState headState = earsOk ? ears : S(Nose);
            Set(JointId.Head, head, headState);
            Set(JointId.Neck, Vector3.Lerp(shoulderCenter, head, 0.35f), Min(shoulders, headState));

            SetArm(p, cfg, Set, JointId.ShoulderLeft, JointId.ElbowLeft, JointId.WristLeft, JointId.HandLeft,
                JointId.HandTipLeft, JointId.ThumbLeft, LeftShoulder, LeftElbow, LeftWrist, LeftPinky, LeftIndex, LeftThumb);
            SetArm(p, cfg, Set, JointId.ShoulderRight, JointId.ElbowRight, JointId.WristRight, JointId.HandRight,
                JointId.HandTipRight, JointId.ThumbRight, RightShoulder, RightElbow, RightWrist, RightPinky, RightIndex, RightThumb);

            Set(JointId.HipLeft, p[LeftHip].Body, S(LeftHip));
            Set(JointId.KneeLeft, p[LeftKnee].Body, S(LeftKnee));
            Set(JointId.AnkleLeft, p[LeftAnkle].Body, S(LeftAnkle));
            Set(JointId.FootLeft, p[LeftFootIndex].Body, S(LeftFootIndex));
            Set(JointId.HipRight, p[RightHip].Body, S(RightHip));
            Set(JointId.KneeRight, p[RightKnee].Body, S(RightKnee));
            Set(JointId.AnkleRight, p[RightAnkle].Body, S(RightAnkle));
            Set(JointId.FootRight, p[RightFootIndex].Body, S(RightFootIndex));

            body.ClippedEdges = ComputeClippedEdges(p, imageWidth, imageHeight);
        }

        private static void SetArm(Point[] p, in BodySettings settings, Action<JointId, Vector3, JointTrackingState> set,
            JointId shoulder, JointId elbow, JointId wrist, JointId hand, JointId handTip, JointId thumb,
            int iShoulder, int iElbow, int iWrist, int iPinky, int iIndex, int iThumb)
        {
            JointTrackingState pinky = StateOf(p[iPinky], settings), index = StateOf(p[iIndex], settings);
            set(shoulder, p[iShoulder].Body, StateOf(p[iShoulder], settings));
            set(elbow, p[iElbow].Body, StateOf(p[iElbow], settings));
            set(wrist, p[iWrist].Body, StateOf(p[iWrist], settings));
            // Mão = meio dos nós dos dedos (mínimo e indicador), como o joint Hand do Kinect.
            set(hand, (p[iPinky].Body + p[iIndex].Body) * 0.5f, pinky < index ? pinky : index);
            set(handTip, p[iIndex].Body, index);
            set(thumb, p[iThumb].Body, StateOf(p[iThumb], settings));
        }

        /// <summary>Visto e dentro da imagem = Tracked; previsto pelo modelo (fora da imagem/escondido) = Inferred.</summary>
        public static JointTrackingState StateOf(in Point p, in BodySettings settings)
        {
            if (p.InFrame && p.Visibility >= settings.TrackedVisibility && p.Presence >= 0.5f) return JointTrackingState.Tracked;
            if (p.Presence >= settings.InferredPresence) return JointTrackingState.Inferred;
            return JointTrackingState.NotTracked;
        }

        /// <summary>Bordas da imagem que cortam o corpo (alimenta o aviso "afaste-se" / "vá para o centro").</summary>
        public static ClippedEdges ComputeClippedEdges(Point[] p, int imageWidth, int imageHeight)
        {
            ClippedEdges edges = ClippedEdges.None;
            if (p[Nose].Image.y < 0f) edges |= ClippedEdges.Top;
            if (Mathf.Max(p[LeftAnkle].Image.y, p[RightAnkle].Image.y) > imageHeight) edges |= ClippedEdges.Bottom;

            float minX = Mathf.Min(p[LeftShoulder].Image.x, p[RightShoulder].Image.x, p[LeftHip].Image.x, p[RightHip].Image.x);
            float maxX = Mathf.Max(p[LeftShoulder].Image.x, p[RightShoulder].Image.x, p[LeftHip].Image.x, p[RightHip].Image.x);
            // Na imagem, a esquerda é a direita do jogador (mesma convenção do Kinect).
            if (minX < 0f) edges |= ClippedEdges.Right;
            if (maxX > imageWidth) edges |= ClippedEdges.Left;
            return edges;
        }
    }
}
