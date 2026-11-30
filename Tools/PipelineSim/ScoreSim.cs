using System; using Imitacoes.Body; using Imitacoes.Motion; using Imitacoes.Motion.Filters; using Imitacoes.Scoring; using UnityEngine;

/// A pontuação continua justa depois da cadeia webcam → filtro → gravação?
/// Grava Mestre e imitadores passando pelo tremor medido, pelo ritmo/atraso de cada versão e pelo filtro.
static class ScoreSim
{
    const float Fps = 30f, Duration = 5f;

    static BodyFrame Pose(float leftA, float rightA)
    {
        var body = new BodyFrame { IsTracked = true, TrackingId = 1 };
        Vector3 origin = new Vector3(0, 0, -3f);
        void Set(JointId id, Vector3 p) => body.SetJoint(id, origin + p, Quaternion.identity, JointTrackingState.Tracked);
        Vector3 root = new Vector3(0f, 0.95f, 0f), ss = root + new Vector3(0f, 0.5f, 0f);
        Set(JointId.SpineBase, root); Set(JointId.SpineMid, root + new Vector3(0, 0.25f, 0)); Set(JointId.SpineShoulder, ss);
        Set(JointId.Neck, ss + new Vector3(0, 0.07f, 0)); Set(JointId.Head, ss + new Vector3(0, 0.2f, 0));
        foreach (float side in new[] { -1f, 1f })
        {
            bool l = side < 0; float a = l ? leftA : rightA;
            Vector3 dir = new Vector3(side * Mathf.Sin(a), -Mathf.Cos(a), 0f);
            Vector3 sh = ss + new Vector3(side * 0.18f, 0, 0), el = sh + dir * 0.28f, wr = el + dir * 0.25f, ha = wr + dir * 0.08f;
            Set(l ? JointId.ShoulderLeft : JointId.ShoulderRight, sh); Set(l ? JointId.ElbowLeft : JointId.ElbowRight, el);
            Set(l ? JointId.WristLeft : JointId.WristRight, wr); Set(l ? JointId.HandLeft : JointId.HandRight, ha);
            Set(l ? JointId.HandTipLeft : JointId.HandTipRight, ha + dir * 0.07f); Set(l ? JointId.ThumbLeft : JointId.ThumbRight, wr + dir * 0.04f);
            Vector3 hip = root + new Vector3(side * 0.09f, -0.05f, 0), kn = hip + Vector3.down * 0.43f, an = kn + Vector3.down * 0.42f;
            Set(l ? JointId.HipLeft : JointId.HipRight, hip); Set(l ? JointId.KneeLeft : JointId.KneeRight, kn);
            Set(l ? JointId.AnkleLeft : JointId.AnkleRight, an); Set(l ? JointId.FootLeft : JointId.FootRight, an + new Vector3(0, -0.05f, 0.12f));
        }
        return body;
    }

    /// Grava 5 s como o jogo grava (30 Hz, último esqueleto disponível), a partir de amostras da webcam
    /// com o ritmo, o atraso e o tremor dados, filtradas pelo One Euro real.
    static MotionClip Record(Func<float, (float, float)> arms, float rate, float latency, float noiseCm, OneEuroParams? p, int seed, float start = 0f)
    {
        var rng = new System.Random(seed);
        float Gauss() { double u1 = 1 - rng.NextDouble(), u2 = rng.NextDouble(); return (float)(Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2)); }
        var filters = new OneEuroFilterVector3[BodyFrame.JointCount]; for (int i = 0; i < filters.Length; i++) filters[i] = new OneEuroFilterVector3();
        var current = new BodyFrame(); bool has = false;
        double nextSample = -1.0; // começa antes para o filtro estabilizar
        var clip = new MotionClip(Fps);
        float sigmaArm = noiseCm / 100f / MathF.Sqrt(3), sigmaBody = 2f * sigmaArm; // pernas/tronco tremem mais (medido)
        for (int f = -30; f < Fps * Duration; f++)
        {
            double now = f / Fps;
            while (nextSample + latency <= now)
            {
                (float a, float b) = arms((float)nextSample + start);
                BodyFrame pose = Pose(a, b);
                for (int i = 0; i < BodyFrame.JointCount; i++)
                {
                    JointData j = pose.Joints[i]; if (!j.IsUsable) continue;
                    bool arm = i >= (int)JointId.ShoulderLeft && i <= (int)JointId.HandRight || i >= (int)JointId.HandTipLeft;
                    float s = arm ? sigmaArm : sigmaBody;
                    j.Position += new Vector3(Gauss() * s, Gauss() * s, Gauss() * s);
                    if (p.HasValue) j.Position = filters[i].Filter(j.Position, 1f / rate, p.Value);
                    pose.Joints[i] = j;
                }
                current.CopyFrom(pose); has = true;
                nextSample += 1.0 / rate;
            }
            if (f >= 0 && has) clip.AddFrameCopy(current);
        }
        return clip;
    }

    public static void Run()
    {
        var comparer = new GameObject("c").AddComponent<MotionComparer>();
        // Mestre: braço esquerdo acenando + direito subindo e descendo. Imitador "bom" faz o mesmo 0,3 s depois.
        (float, float) Master(float t) => (1.5f + 1.3f * MathF.Sin(2 * MathF.PI * 0.8f * t), 0.3f + 1.0f * MathF.Max(0, MathF.Sin(2 * MathF.PI * 0.4f * t)));
        (float, float) Sloppy(float t) => (1.4f + 1.0f * MathF.Sin(2 * MathF.PI * 0.7f * t + 0.6f), 0.4f + 0.7f * MathF.Max(0, MathF.Sin(2 * MathF.PI * 0.45f * t)));
        (float, float) Other(float t) => (0.3f + 0.4f * MathF.Sin(2 * MathF.PI * 1.5f * t), 2.6f - 0.3f * MathF.Sin(2 * MathF.PI * 0.5f * t));
        (float, float) Idle(float t) => (0.15f, 0.15f);

        var chains = new (string name, float rate, float lat, float noise, OneEuroParams? p)[] {
            ("sem ruído (referência)",            30, 0.00f, 0.0f, null),
            ("ATUAL: 20 esq/s, 142 ms, filtro Kinect", 20, 0.142f, 1.6f, OneEuroParams.Default),
            ("NOVO: 30 esq/s, 100 ms, filtro webcam",  30, 0.100f, 1.6f, new OneEuroParams(0.9f, 6f, 1f)),
            ("NOVO com modelo lite (tremor 2,6 cm)",   30, 0.100f, 2.6f, new OneEuroParams(0.9f, 6f, 1f)),
            ("NOVO, pose difícil (tremor 3,4 cm)",     30, 0.100f, 3.4f, new OneEuroParams(0.9f, 6f, 1f)),
        };
        foreach (float sigma in new[] { 0f, 1f, 1.5f, 2f, 3f })
        {
        comparer.TemporalSmoothingFrames = sigma;
        Console.WriteLine($"\n-- suavização centrada σ = {sigma} frames");
        Console.WriteLine("cadeia                                     mesmo mov. desleixado  outro mov.  parado   (nota 0–100)");
        foreach (var c in chains)
        {
            MotionClip master = Record(Master, c.rate, c.lat, c.noise, c.p, 1);
            float Score(Func<float, (float, float)> m, float start, int seed) => comparer.Compare(master, Record(m, c.rate, c.lat, c.noise, c.p, seed, start)).Score;
            float same = 0, sloppy = 0, other = 0, idle = 0; int n = 5;
            for (int k = 0; k < n; k++) { same += Score(t => Master(t - 0.3f), 0, 10 + k); sloppy += Score(Sloppy, 0, 20 + k); other += Score(Other, 0, 30 + k); idle += Score(Idle, 0, 40 + k); }
            Console.WriteLine($"{c.name,-42} {same / n,8:F0} {sloppy / n,10:F0} {other / n,10:F0} {idle / n,8:F0}");
        }
        }
    }
}
