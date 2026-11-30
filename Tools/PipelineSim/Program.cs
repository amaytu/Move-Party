using System; using System.IO; using System.Linq; using System.Text.Json;
using Imitacoes.Body; using Imitacoes.Webcam; using UnityEngine;
static class Program {
    static int failures;
    static void Check(bool ok, string what) { Console.WriteLine($"  {(ok ? "OK   " : "FALHA")} {what}"); if (!ok) failures++; }
    static float[] Arr(JsonElement e) => e.EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
    static int Main(string[] args) {
        if (args.Length > 0 && args[0] == "sim") { Sim.Main2(); return 0; }
        if (args.Length > 0 && args[0] == "sim3") { Sim.Main3(); return 0; }
        if (args.Length > 0 && args[0] == "score") { ScoreSim.Run(); return 0; }
        if (File.Exists("blaze.json") && File.Exists("anchors.csv")) CheckAgainstPython();
        else Console.WriteLine("(blaze.json/anchors.csv ausentes: pulando a comparação com o onnxruntime; veja python/blaze.py)");

        Console.WriteLine("== Pessoa sintética em pé, de frente, braço esquerdo levantado ==");
        Synthetic();

        Console.WriteLine("== Testes EditMode (os mesmos arquivos do projeto) ==");
        failures += Runner.RunTests();
        Console.WriteLine(failures == 0 ? "TUDO OK" : $"{failures} FALHA(S)");
        return failures == 0 ? 0 : 1;
    }

    static void CheckAgainstPython() {
        Console.WriteLine("== Decoder BlazePose x referência Python (onnxruntime) ==");
        var j = JsonDocument.Parse(File.ReadAllText("blaze.json")).RootElement;
        int W = j.GetProperty("W").GetInt32(), H = j.GetProperty("H").GetInt32();

        var anchors = BlazePoseDecoder.CreateAnchors();
        var csv = File.ReadAllLines("anchors.csv").Select(l => l.Split(',')).Select(p => new Vector2(float.Parse(p[0]), float.Parse(p[1]))).ToArray();
        Check(anchors.Length == csv.Length && anchors.Zip(csv).All(p => (p.First - p.Second).magnitude < 1e-5f), $"âncoras geradas = anchors.csv ({anchors.Length})");

        float[] scores = Arr(j.GetProperty("scores")), boxes = Arr(j.GetProperty("boxes"));
        var det = BlazePoseDecoder.DetectorTransform(W, H);
        bool found = BlazePoseDecoder.DecodeDetection(i => scores[i], i => boxes[i], anchors, det, 0.5f, out Vector2 c, out Vector2 s, out float conf);
        float[] ec = Arr(j.GetProperty("center")), es = Arr(j.GetProperty("scale"));
        Check(found && (c - new Vector2(ec[0], ec[1])).magnitude < 0.05f && (s - new Vector2(es[0], es[1])).magnitude < 0.05f,
            $"detecção: centro {c} escala {s} (conf {conf:F2}) = Python ({ec[0]:F2}, {ec[1]:F2})");
        Check(!BlazePoseDecoder.DecodeDetection(i => -10f, i => 0f, anchors, det, 0.5f, out _, out _, out _), "sem pessoa: detecção rejeitada");

        float[] lm = Arr(j.GetProperty("landmarks")), world = Arr(j.GetProperty("world"));
        var roi = BlazePoseDecoder.RoiTransform(c, s, out float rot);
        var pts = new BlazePoseDecoder.Point[BlazePoseDecoder.LandmarkCount];
        BlazePoseDecoder.DecodeLandmarks(i => lm[i], i => world[i], roi, rot, W, H, pts);
        var expImg = j.GetProperty("expected_img").EnumerateArray().Select(Arr).ToArray();
        var expW = j.GetProperty("expected_world_img").EnumerateArray().Select(Arr).ToArray();
        float maxImg = 0, maxW = 0;
        for (int i = 0; i < 39; i++) {
            maxImg = Math.Max(maxImg, (pts[i].Image - new Vector2(expImg[i][0], expImg[i][1])).magnitude);
            maxW = Math.Max(maxW, (pts[i].Body - new Vector3(-expW[i][0], -expW[i][1], -expW[i][2])).magnitude);
        }
        Check(maxImg < 0.5f, $"landmarks na imagem: erro máx {maxImg:F3} px");
        Check(maxW < 1e-3f, $"pontos 3D (rotação desfeita + referencial do jogo): erro máx {maxW:E1} m");

        var cfg = BlazePoseDecoder.BodySettings.Default;
        float dist = BlazePoseDecoder.EstimateDistance(pts, W, cfg);
        var body = new BodyFrame { IsTracked = true, TrackingId = 1 };
        BlazePoseDecoder.FillBody(pts, Mathf.Clamp(dist, 0.8f, 4f), W, H, cfg, body);
        Console.WriteLine($"  info  distância estimada {dist:F2} m; ratio rastreado {body.GetTrackedRatio():P0}; bordas {body.ClippedEdges}");
        // Foto: mulher de cabeça para baixo (postura de ioga) com a perna direita para o alto.
        Check(body.GetPosition(JointId.Head).y < body.GetPosition(JointId.SpineBase).y, "foto de ioga: cabeça ABAIXO do quadril (como na foto)");
        Check(body.GetPosition(JointId.AnkleRight).y > body.GetPosition(JointId.SpineBase).y + 0.3f, "foto de ioga: tornozelo direito para o ALTO");
        Check(body.DistanceFromSensor > 0f && body.DistanceFromSensor < 4.2f, $"distância dentro do alcance do seletor ({body.DistanceFromSensor:F2} m)");
    }

    // Monta saídas "falsas" do modelo para uma pessoa em pé, de frente para a câmera (convenção MediaPipe:
    // x para a direita da IMAGEM, y para baixo, z se afastando). O "esquerdo" do MediaPipe é o esquerdo da pessoa,
    // que aparece à DIREITA da imagem.
    static void Synthetic() {
        int W = 1280, H = 720;
        var world = new Vector3[39];
        void P(int i, float x, float y, float z = 0) => world[i] = new Vector3(x, y, z);
        P(0, 0, -0.65f, -0.1f); P(7, 0.07f, -0.62f); P(8, -0.07f, -0.62f);
        P(11, 0.18f, -0.5f); P(12, -0.18f, -0.5f);
        P(13, 0.2f, -0.78f); P(15, 0.2f, -1.02f); P(17, 0.2f, -1.1f); P(19, 0.2f, -1.12f); P(21, 0.17f, -1.08f); // braço ESQUERDO para cima
        P(14, -0.2f, -0.25f); P(16, -0.2f, 0f); P(18, -0.2f, 0.08f); P(20, -0.2f, 0.1f); P(22, -0.17f, 0.06f);
        P(23, 0.09f, 0); P(24, -0.09f, 0); P(25, 0.1f, 0.43f); P(26, -0.1f, 0.43f); P(27, 0.1f, 0.85f); P(28, -0.1f, 0.85f);
        P(31, 0.1f, 0.9f, -0.12f); P(32, -0.1f, 0.9f, -0.12f);
        // imagem: pessoa a ~3,2 m (a 2,3 m uma webcam 16:9 de ~65° não enquadra a mão levantada),
        // f ≈ 1005 px → 314 px por metro; quadril um pouco abaixo do centro
        float ppm = 314f; var center = new Vector2(W / 2f, H / 2f + 60f);
        var lm = new float[39 * 5]; var wv = new float[39 * 3];
        for (int i = 0; i < 39; i++) {
            Vector2 img = center + new Vector2(world[i].x, world[i].y) * ppm;
            // o decoder espera coordenadas do tensor 256×256; usamos uma ROI identidade-escalada
            lm[i*5] = img.x; lm[i*5+1] = img.y; lm[i*5+3] = 5f; lm[i*5+4] = 5f;
            wv[i*3] = world[i].x; wv[i*3+1] = world[i].y; wv[i*3+2] = world[i].z;
        }
        var pts = new BlazePoseDecoder.Point[39];
        BlazePoseDecoder.DecodeLandmarks(i => lm[i], i => wv[i], Affine2D.Identity, 0f, W, H, pts);
        var cfg = BlazePoseDecoder.BodySettings.Default;
        float dist = BlazePoseDecoder.EstimateDistance(pts, W, cfg);
        var body = new BodyFrame { IsTracked = true, TrackingId = 1 };
        BlazePoseDecoder.FillBody(pts, dist, W, H, cfg, body);
        Vector3 J(JointId id) => body.GetPosition(id);
        Check(Math.Abs(dist - 3.2f) < 0.15f, $"distância estimada {dist:F2} m (real ≈ 3,20)");
        Check(J(JointId.ShoulderLeft).x < J(JointId.ShoulderRight).x, "ombro esquerdo em −X (+X = direita do jogador)");
        Check(J(JointId.Head).y > J(JointId.SpineShoulder).y && J(JointId.SpineShoulder).y > J(JointId.SpineBase).y, "cabeça > ombros > quadril (+Y = cima)");
        Check(J(JointId.HandLeft).y > J(JointId.Head).y, "mão ESQUERDA acima da cabeça (gesto de começar)");
        Check(J(JointId.HandRight).y < J(JointId.SpineMid).y, "mão direita abaixada");
        Check(J(JointId.FootLeft).z > J(JointId.AnkleLeft).z, "pé aponta para a câmera (+Z = em direção ao sensor)");
        Check(body.GetTrackedRatio() >= 0.99f, $"todos os joints principais rastreados ({body.GetTrackedRatio():P0})");
        Check(Math.Abs(J(JointId.SpineBase).y - 1.0f + 60f / 1005f * dist) < 0.05f, $"altura do quadril coerente ({J(JointId.SpineBase).y:F2} m)");

        // Gesto: GestureDetector usa mão.y > cabeça.y + 5 cm
        Check(J(JointId.HandLeft).y > J(JointId.Head).y + 0.05f, "gesto 'mão acima da cabeça' dispararia");
    }
}
