using System; using System.Collections.Generic; using System.Linq;
using Imitacoes.Motion.Filters; using UnityEngine;

/// Simulação da cadeia webcam → modelo → seletor → tela, com o filtro One Euro REAL do projeto.
/// Tempo em segundos. Mede o erro entre o que aparece na tela e a pose verdadeira NAQUELE instante.
static class Sim
{
    public sealed class Config
    {
        public string Name;
        public bool Pipelined;          // vários frames na GPU ao mesmo tempo
        public int MaxInFlight = 2;
        public bool DispatchSameFrame;  // imagem nova vai para o modelo no mesmo quadro (senão +1)
        public bool ConsumeSameFrame;   // seletor pega o esqueleto no LateUpdate do mesmo quadro (senão +1)
        public bool Predict;
        public bool Interpolate;        // mostra entre a amostra anterior e a última (sem passar do ponto, +atraso)
        public float MaxPrediction = 0.08f;
        public float PredictionGain = 1f;
        public float CameraLatencyGuess = 0f; // parte da latência da câmera que a predição tenta compensar
        public float VelocityCutoff = 3f;     // Hz, suavização da velocidade usada na predição
        public OneEuroParams Filter = OneEuroParams.Default;
    }

    public sealed class Env
    {
        public float RenderHz = 60f, CameraFps = 30f, CameraLatency = 0.06f, GpuMs = 8f;
        public int ReadbackFrames = 1;  // quadros extras até o resultado da GPU chegar na CPU
        public float NoiseCm = 1.6f;    // tremor 3D medido no punho (modelo full)
        public double Duration = 60;
        public int Seed = 1;
    }

    public sealed class Result { public float JudderCm, RmsCm, LagMs, JitterCm, OvershootCm, SkeletonsPerSec, LatencyMs; }

    // ------------------------------------------------------------------ Movimento verdadeiro (punho, m)
    // 0–20 s: dança (0,7–1,6 Hz, pico ≈ 3,4 m/s); 20–40 s: vai-e-para (movimentos rápidos de 0,25 s e 1 s parado); 40–60 s: parado.
    public static Vector3 Truth(double t)
    {
        if (t < 20) {
            double a = 0.7 * Math.Sin(2 * Math.PI * 0.7 * t) + 0.25 * Math.Sin(2 * Math.PI * 1.6 * t + 1); // pico ≈ 3,4 m/s
            return new Vector3((float)(0.6 * Math.Sin(a)), (float)(0.5 - 0.6 * Math.Cos(a)), 0f);
        }
        if (t < 40) {
            double u = (t - 20) % 1.25; int k = (int)((t - 20) / 1.25);
            float from = (k % 2 == 0) ? -0.3f : 0.3f, to = -from;
            float s = u < 0.25 ? (float)(u / 0.25) : 1f; s = s * s * (3 - 2 * s);
            return new Vector3(from + (to - from) * s, 0.9f, 0f);
        }
        return new Vector3(0.3f, 0.9f, 0f);
    }

    static bool InMotionPart(double t) => t > 1 && t < 20;
    static bool InStopGo(double t) => t >= 20.5 && t < 40;
    static bool InStill(double t) => t >= 41;

    public static Result Run(Config c, Env e)
    {
        var rng = new System.Random(e.Seed);
        float Gauss() { double u1 = 1 - rng.NextDouble(), u2 = rng.NextDouble(); return (float)(Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2)); }
        float sigma = e.NoiseCm / 100f / MathF.Sqrt(3f);

        double frame = 1.0 / e.RenderHz;
        int frames = (int)(e.Duration * e.RenderHz);
        var filter = new OneEuroFilterVector3();

        // imagens: captura em k/fps, disponíveis na Unity após a latência da câmera
        var inFlight = new List<(double capture, double dispatch, int readyFrame, Vector3 sample)>();
        double nextCapture = 0; double pendingCapture = -1; double pendingAvailable = -1;
        int maxInFlight = c.Pipelined ? c.MaxInFlight : 1;

        Vector3 filtered = Vector3.zero, velocity = Vector3.zero; bool has = false;
        Vector3 prevShownBase = Vector3.zero, lastShown = Vector3.zero, prevShownFrame = Vector3.zero; double interval = 0;
        var judder = new List<float>(); bool hasPrevShown = false;
        double lastSampleTs = 0, arrival = 0; Vector3 prevFiltered = Vector3.zero;
        var queueForSelector = new List<(int frame, double ts, Vector3 v, double capture)>();

        var errs = new List<float>(); var disp = new List<(double t, Vector3 p)>(); var still = new List<Vector3>();
        int skeletons = 0; double latencySum = 0; float overshoot = 0;
        int dispatchDelayFrames = c.DispatchSameFrame ? 0 : 1;
        var deferredDispatch = new List<(int frame, double capture)>();

        for (int n = 0; n < frames; n++)
        {
            double now = n * frame;
            // 1) chegou imagem nova da câmera neste quadro?
            while (nextCapture + e.CameraLatency <= now) { pendingCapture = nextCapture; pendingAvailable = nextCapture + e.CameraLatency; nextCapture += 1.0 / e.CameraFps; }
            if (pendingCapture >= 0) { deferredDispatch.Add((n + dispatchDelayFrames, pendingCapture)); pendingCapture = -1; }

            // 2) despacha a imagem mais nova que já pode ir (se houver vaga na GPU)
            var ready = deferredDispatch.Where(d => d.frame <= n).ToList();
            if (ready.Count > 0 && inFlight.Count < maxInFlight)
            {
                var img = ready.OrderBy(d => d.capture).Last();
                deferredDispatch.RemoveAll(d => d.capture <= img.capture);
                double gpuDone = now + e.GpuMs / 1000.0 * (inFlight.Count + 1); // GPU ocupada = fila
                int readyFrame = (int)Math.Ceiling(gpuDone / frame - 1e-9) + e.ReadbackFrames;
                Vector3 s = Truth(img.capture) + new Vector3(Gauss() * sigma, Gauss() * sigma, Gauss() * sigma);
                inFlight.Add((img.capture, now, readyFrame, s));
            }
            else if (ready.Count > 1) { var keep = ready.OrderBy(d => d.capture).Last(); deferredDispatch.RemoveAll(d => d.capture < keep.capture); }

            // 3) resultados que chegaram da GPU: publica (fonte); o seletor pega neste quadro ou no próximo
            foreach (var f in inFlight.Where(f => f.readyFrame <= n).OrderBy(f => f.capture).ToList())
            {
                inFlight.Remove(f);
                queueForSelector.Add((n + (c.ConsumeSameFrame ? 0 : 1), f.dispatch, f.sample, f.capture));
            }

            // 4) seletor: filtra o que chegou
            foreach (var q in queueForSelector.Where(q => q.frame <= n).OrderBy(q => q.ts).ToList())
            {
                queueForSelector.Remove(q);
                float dt = has ? (float)(q.ts - lastSampleTs) : 1f / 30f; if (dt <= 0 || dt > 0.25f) dt = 1f / 30f;
                lastSampleTs = q.ts;
                prevFiltered = filtered;
                filtered = filter.Filter(q.v, dt, c.Filter);
                if (has) {
                    Vector3 rawVel = (filtered - prevFiltered) / dt;
                    float a = 1f / (1f + 1f / (2f * MathF.PI * c.VelocityCutoff * dt));
                    velocity = Vector3.Lerp(velocity, rawVel, a);
                }
                prevShownBase = lastShown; interval = has ? Math.Max(frame, now - arrival) : 0;
                has = true; arrival = now; skeletons++; latencySum += now - q.capture;
            }
            if (!has) continue;

            // 5) o que aparece na tela neste quadro
            Vector3 shown = filtered;
            if (c.Interpolate && interval > 0)
            {
                float k = Mathf.Clamp01((float)((now - arrival) / interval));
                shown = Vector3.Lerp(prevShownBase, filtered, k);
            }
            else if (c.Predict)
            {
                float h = Mathf.Clamp((float)(now - arrival) + (float)(arrival - lastSampleTs) + c.CameraLatencyGuess, 0f, c.MaxPrediction);
                shown = filtered + velocity * (h * c.PredictionGain);
            }

            lastShown = shown;
            if (hasPrevShown && InMotionPart(now))
            {
                // "tranco": quanto o passo da tela neste quadro difere do passo real do punho
                Vector3 stepShown = shown - prevShownFrame, stepTruth = Truth(now) - Truth(now - frame);
                judder.Add((stepShown - stepTruth).magnitude);
            }
            prevShownFrame = shown; hasPrevShown = true;
            Vector3 truthNow = Truth(now);
            float err = (shown - truthNow).magnitude;
            if (InMotionPart(now) || InStopGo(now)) errs.Add(err);
            if (InMotionPart(now)) disp.Add((now, shown));
            if (InStill(now)) still.Add(shown);
            if (InStopGo(now)) {
                double u = (now - 20) % 1.25;
                if (u > 0.25 && u < 1.2) {   // fase parada: quanto passou do ponto final (na direção do movimento)
                    Vector3 target = Truth(now);
                    float dir = target.x > 0 ? 1 : -1;
                    overshoot = Math.Max(overshoot, (shown.x - target.x) * dir);
                }
            }
        }

        // atraso: deslocamento que melhor alinha a tela com a verdade (correlação), na dança
        float bestLag = 0, bestErr = float.MaxValue;
        for (int ms = -40; ms <= 300; ms += 2)
        {
            double sum = 0; foreach (var d in disp) sum += (d.p - Truth(d.t - ms / 1000.0)).sqrMagnitude;
            if (sum < bestErr) { bestErr = (float)sum; bestLag = ms; }
        }
        Vector3 mean = still.Aggregate(Vector3.zero, (a, b) => a + b) / still.Count;
        float jitter = MathF.Sqrt(still.Sum(p => (p - mean).sqrMagnitude) / still.Count);
        return new Result {
            JudderCm = MathF.Sqrt(judder.Sum(x => x * x) / judder.Count) * 100,
            RmsCm = MathF.Sqrt(errs.Sum(x => x * x) / errs.Count) * 100, LagMs = bestLag, JitterCm = jitter * 100,
            OvershootCm = Math.Max(0, overshoot) * 100, SkeletonsPerSec = (float)(skeletons / e.Duration), LatencyMs = (float)(latencySum / skeletons * 1000)
        };
    }

    static string Row(string name, Result r) =>
        $"{name,-44} {r.JudderCm,6:F2} {r.RmsCm,6:F1} {r.LagMs,6:F0} {r.JitterCm,7:F2} {r.OvershootCm,7:F1} {r.SkeletonsPerSec,6:F1} {r.LatencyMs,7:F0}";
    const string Header = "configuração                                  tranco erro    atraso  tremor  passou  esq/s  câm→esq\n" +
                          "                                              cm/q   cm RMS  ms      cm      cm             ms";

    public static void Main3()
    {
        Console.WriteLine(Header);
        foreach (var (label, env) in new[] {
            ("fraco/full: GPU 25 ms, +2 quadros", new Env { GpuMs = 25, ReadbackFrames = 2, NoiseCm = 1.6f }),
            ("fraco/lite: GPU 12 ms, +2 quadros", new Env { GpuMs = 12, ReadbackFrames = 2, NoiseCm = 2.6f }),
            ("bom/full:   GPU 8 ms, +1 quadro", new Env { GpuMs = 8, ReadbackFrames = 1, NoiseCm = 1.6f }) })
        foreach (int k in new[] { 2, 3 })
        {
            var c = new Config { Pipelined = true, MaxInFlight = k, DispatchSameFrame = true, ConsumeSameFrame = true, Filter = new OneEuroParams(0.9f, 6f, 1f) };
            Console.WriteLine(Row($"{label}, {k} em voo", Run(c, env)));
        }
    }

    public static void Main2()
    {
        var baseline = new Config { Name = "ATUAL (sequencial, sem predição)", Filter = OneEuroParams.Default };
        Config New(float mc, float beta, bool pred, float maxP, float camGuess, float vc, float gain = 1f) => new Config {
            Pipelined = true, DispatchSameFrame = true, ConsumeSameFrame = true, Predict = pred, MaxPrediction = maxP,
            CameraLatencyGuess = camGuess, VelocityCutoff = vc, PredictionGain = gain, Filter = new OneEuroParams(mc, beta, 1f) };

        foreach (var (label, env) in new[] {
            ("PC bom (GPU 8 ms, leitura +1 quadro)", new Env { GpuMs = 8, ReadbackFrames = 1 }),
            ("PC fraco (GPU 25 ms, leitura +2 quadros)", new Env { GpuMs = 25, ReadbackFrames = 2 }) })
        {
            Console.WriteLine($"\n## {label}, webcam 30 fps, tela 60 Hz, tremor do modelo {env.NoiseCm} cm");
            Console.WriteLine(Header);
            Console.WriteLine(Row(baseline.Name, Run(baseline, env)));
            var steps = new Config { Name = "+ pipeline + sem quadros de espera", Pipelined = true, DispatchSameFrame = true, ConsumeSameFrame = true, Filter = OneEuroParams.Default };
            Console.WriteLine(Row(steps.Name, Run(steps, env)));

            // busca: filtro + predição. Restrições: tremor parado ≤ o atual e "passou do ponto" ≤ 3 cm.
            var baseR = Run(baseline, env);
            var candidates = new List<(Config c, Result r)>();
            foreach (float mc in new[] { 0.6f, 0.9f, 1.2f, 1.8f })
            foreach (float beta in new[] { 1.5f, 3f, 6f, 10f })
            foreach (float maxP in new[] { 0f, 0.04f, 0.07f, 0.1f })
            foreach (float cam in new[] { 0f, 0.03f })
            foreach (float vc in new[] { 2f, 4f })
            {
                if (maxP == 0f && (cam > 0 || vc != 2f)) continue;
                var c = New(mc, beta, maxP > 0, maxP, cam, vc);
                c.Name = $"mc {mc} β {beta} pred {maxP * 1000:0}ms cam {cam * 1000:0} vc {vc}";
                var r = Run(c, env);
                if (r.JitterCm <= baseR.JitterCm * 1.05f && r.OvershootCm <= 3f) candidates.Add((c, r));
            }
            foreach (var (c, r) in candidates.OrderBy(x => x.r.RmsCm).Take(4)) Console.WriteLine(Row(c.Name, r));
            { var c = New(0.9f, 6f, false, 0, 0, 2); c.Interpolate = true; Console.WriteLine(Row("   interpolação (mc 0.9 β 6)", Run(c, env))); }
            Console.WriteLine("  -- predição (sem restrição), filtro mc 0.9 β 6:");
            foreach (float maxP in new[] { 0.03f, 0.05f, 0.08f, 0.12f })
            foreach (float vc in new[] { 2f, 4f })
            { var c = New(0.9f, 6f, true, maxP, 0.03f, vc); Console.WriteLine(Row($"   pred até {maxP * 1000:0} ms, vel {vc} Hz", Run(c, env))); }
        }
    }
}
