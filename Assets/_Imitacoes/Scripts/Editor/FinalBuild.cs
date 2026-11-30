using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Imitacoes.Editor
{
    /// <summary>
    /// Gera a versão final do jogo (Windows 64 bits, tela cheia, sem informações de debug).
    ///
    /// Menu <b>Imitações ▸ Versão Final</b>:
    /// - <b>Gerar versão final (.exe)</b>: build de release em <c>Builds/Imitacoes/Imitacoes.exe</c>.
    ///   Teclas de debug e o texto de debug ficam desligados (só existem no Editor / Development Build).
    /// - <b>Gerar versão de teste (com debug)</b>: mesma coisa, com as teclas de debug ligadas.
    /// - <b>Gerar versão PC (webcam)</b>: para qualquer PC com webcam, sem Kinect. Confere os modelos de pose
    ///   e sai em <c>Builds/ImitacoesPC</c>. (A mesma build também usa o Kinect se ele estiver conectado.)
    ///
    /// No PC da apresentação basta copiar a pasta <c>Builds/Imitacoes</c> inteira e ter o
    /// Kinect for Windows Runtime (ou SDK) 1.8 instalado.
    /// </summary>
    public static class FinalBuild
    {
        private const string MenuRoot = "Imitações/Versão Final/";
        private const string ProductName = "Imitações";
        private const string CompanyName = "Move & Party";
        private const string OutputFolder = "Builds/Imitacoes";
        private const string PcOutputFolder = "Builds/ImitacoesPC";
        private const string ExeName = "Imitacoes.exe";
        private const string MainScene = "Assets/_Imitacoes/Scenes/Main.unity";

        [MenuItem(MenuRoot + "Gerar versão final (.exe)", priority = 100)]
        private static void BuildRelease() => Build(development: false);

        [MenuItem(MenuRoot + "Gerar versão de teste (com debug)", priority = 101)]
        private static void BuildDevelopment() => Build(development: true);

        [MenuItem(MenuRoot + "Gerar versão PC (webcam)", priority = 110)]
        private static void BuildPc() => Build(development: false, pc: true);

        [MenuItem(MenuRoot + "Gerar versão PC de teste (webcam, com debug)", priority = 111)]
        private static void BuildPcDevelopment() => Build(development: true, pc: true);

        [MenuItem(MenuRoot + "Abrir pasta da versão final", priority = 120)]
        private static void OpenFolder()
        {
            string folder = Path.GetFullPath(OutputFolder);
            if (Directory.Exists(folder)) EditorUtility.RevealInFinder(Path.Combine(folder, ExeName));
            else EditorUtility.DisplayDialog("Versão final", "Ainda não existe. Use \"Gerar versão final (.exe)\".", "OK");
        }

        private static void Build(bool development, bool pc = false)
        {
            if (pc ? !EnsureWebcamModels() : !ConfirmKinect()) return;
            ApplyPlayerSettings();

            string[] scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (!scenes.Contains(MainScene)) scenes = new[] { MainScene }.Concat(scenes).ToArray();

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = Path.Combine(pc ? PcOutputFolder : OutputFolder, ExeName),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = development ? BuildOptions.Development : BuildOptions.None,
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;

            if (summary.result == BuildResult.Succeeded)
            {
                Debug.Log($"[Imitações] Versão {(development ? "de teste" : "final")} gerada em {Path.GetFullPath(options.locationPathName)} " +
                          $"({summary.totalSize / (1024f * 1024f):0} MB, {summary.totalTime.TotalSeconds:0} s).");
                EditorUtility.RevealInFinder(Path.GetFullPath(options.locationPathName));
            }
            else
            {
                EditorUtility.DisplayDialog("Versão final",
                    $"A build falhou ({summary.result}). Veja os erros no Console.", "OK");
            }
        }

        /// <summary>
        /// Versão PC sem nenhum diálogo, para o GitHub Actions (GameCI) ou linha de comando:
        /// <c>Unity -batchmode -executeMethod Imitacoes.Editor.FinalBuild.BuildPcCI [-customBuildPath caminho\Imitacoes.exe]</c>.
        /// Sai com código 0 (ok), 1 (build falhou) ou 2 (modelos de pose ausentes).
        /// </summary>
        public static void BuildPcCI()
        {
            string path = GetCommandLineArg("-customBuildPath");
            if (string.IsNullOrEmpty(path)) path = Path.Combine(PcOutputFolder, ExeName);
            if (!path.EndsWith(".exe")) path = Path.Combine(path, ExeName);

            if (!Imitacoes.EditorTools.WebcamModels.AllPresent && !Imitacoes.EditorTools.WebcamModels.Download(interactive: false))
            {
                Debug.LogError("[Imitações] Modelos de pose ausentes e o download falhou: a versão PC não teria webcam.");
                EditorApplication.Exit(2);
                return;
            }

            ApplyPlayerSettings();
            string[] scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (!scenes.Contains(MainScene)) scenes = new[] { MainScene }.Concat(scenes).ToArray();

            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = path,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            });

            BuildSummary summary = report.summary;
            Debug.Log($"[Imitações] Build PC: {summary.result} em {path} " +
                      $"({summary.totalSize / (1024f * 1024f):0} MB, {summary.totalTime.TotalSeconds:0} s, {summary.totalErrors} erros).");
            EditorApplication.Exit(summary.result == BuildResult.Succeeded ? 0 : 1);
        }

        private static string GetCommandLineArg(string name)
        {
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }

        /// <summary>A versão PC depende dos modelos de pose (pasta Resources): baixa se faltarem.</summary>
        private static bool EnsureWebcamModels()
        {
            if (Imitacoes.EditorTools.WebcamModels.AllPresent) return true;
            if (!EditorUtility.DisplayDialog("Modelos da webcam",
                    "Os modelos de pose não foram baixados. Sem eles a versão PC não consegue usar a webcam.\n\nBaixar agora (≈33 MB)?",
                    "Baixar", "Cancelar"))
                return false;
            return Imitacoes.EditorTools.WebcamModels.Download(interactive: true);
        }

        /// <summary>Sem o símbolo KINECT_V1 a build sai só com o sensor simulado.</summary>
        private static bool ConfirmKinect()
        {
            string defines = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Standalone);
            if (defines.Split(';').Contains("KINECT_V1")) return true;

            return EditorUtility.DisplayDialog("Kinect não ativado",
                "O símbolo KINECT_V1 não está ligado (o SDK 1.8 não foi encontrado neste PC).\n\n" +
                "A versão gerada vai usar a webcam (se os modelos estiverem baixados) ou o sensor simulado. Gerar mesmo assim?",
                "Gerar mesmo assim", "Cancelar");
        }

        /// <summary>Tela cheia, nome do jogo e janela fixa: pronto para TV/projetor.</summary>
        private static void ApplyPlayerSettings()
        {
            PlayerSettings.productName = ProductName;
            PlayerSettings.companyName = CompanyName;
            PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;
            PlayerSettings.defaultIsNativeResolution = true;
            PlayerSettings.resizableWindow = false;
            PlayerSettings.runInBackground = true;
            PlayerSettings.visibleInBackground = true;
            PlayerSettings.usePlayerLog = true; // log em %USERPROFILE%\AppData\LocalLow\Move & Party\Imitações
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        }
    }
}
