using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace Imitacoes.EditorTools
{
    /// <summary>
    /// Modelos de pose da webcam (BlazePose do MediaPipe, convertidos para ONNX pela Unity).
    ///
    /// Não ficam no Git (≈33 MB e licença de terceiros): são baixados dos exemplos oficiais do
    /// Unity Inference Engine e conferidos por SHA-256. Ao abrir o projeto, se faltarem, o editor oferece baixar.
    /// Depois de baixados, entram na build normalmente (pasta Resources).
    /// </summary>
    [InitializeOnLoad]
    internal static class WebcamModels
    {
        public const string Folder = "Assets/_Imitacoes/Resources/Models/BlazePose";
        private const string BaseUrl =
            "https://raw.githubusercontent.com/Unity-Technologies/inference-engine-samples/main/BlazeDetectionSample/Pose/Assets/Models/";
        private const string AskedKey = "Imitacoes.WebcamModels.Asked";

        private static readonly (string file, string sha256, string label)[] Models =
        {
            ("pose_detection.onnx", "72081da8481170bc6d8fafa716455ee210b61a8cefed84c67fcbbf889a4c38cf", "detector de pessoa"),
            ("pose_landmarks_detector_full.onnx", "ae17ee8f076a5bbc28f65b939f46139c10f10c51ec4392a011e56d06d3f76c5d", "pose (full)"),
            ("pose_landmarks_detector_lite.onnx", "c9661bfb07f5baf0638cd67263d16b71d6512ae94908a069be0ade7f529b7248", "pose (lite)"),
        };

        static WebcamModels()
        {
            EditorApplication.delayCall += OfferDownloadIfMissing;
        }

        public static bool AllPresent => Models.All(m => File.Exists(Path.Combine(Folder, m.file)));

        private static void OfferDownloadIfMissing()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += OfferDownloadIfMissing;
                return;
            }
            if (AllPresent || EditorApplication.isPlayingOrWillChangePlaymode) return;

            if (Application.isBatchMode)
            {
                Download(interactive: false);
                return;
            }

            // Pergunta uma vez por sessão do editor.
            if (SessionState.GetBool(AskedKey, false)) return;
            SessionState.SetBool(AskedKey, true);

            if (EditorUtility.DisplayDialog("Imitações - Webcam",
                    "Os modelos de pose da webcam ainda não foram baixados (≈33 MB).\n\n" +
                    "Sem eles o jogo usa só o Kinect ou o sensor simulado.\n\nBaixar agora?",
                    "Baixar", "Depois"))
                Download(interactive: true);
        }

        [MenuItem("Imitações/Webcam/Baixar modelos", priority = 30)]
        private static void DownloadFromMenu() => Download(interactive: true);

        [MenuItem("Imitações/Webcam/Verificar modelos", priority = 31)]
        private static void CheckFromMenu()
        {
            string report = string.Join("\n", Models.Select(m =>
            {
                string path = Path.Combine(Folder, m.file);
                string state = !File.Exists(path) ? "FALTANDO" : Hash(path) == m.sha256 ? "OK" : "ARQUIVO DIFERENTE";
                return $"{m.label}: {state}";
            }));
            EditorUtility.DisplayDialog("Modelos da webcam", report, "OK");
        }

        /// <summary>Baixa o que estiver faltando ou corrompido. True se tudo ficou OK.</summary>
        public static bool Download(bool interactive)
        {
            Directory.CreateDirectory(Folder);
            bool ok = true;
            try
            {
                for (int i = 0; i < Models.Length; i++)
                {
                    (string file, string sha, string label) = Models[i];
                    string path = Path.Combine(Folder, file);
                    if (File.Exists(path) && Hash(path) == sha) continue;

                    using var request = UnityWebRequest.Get(BaseUrl + file);
                    request.timeout = 300;
                    UnityWebRequestAsyncOperation op = request.SendWebRequest();
                    while (!op.isDone)
                    {
                        if (interactive && EditorUtility.DisplayCancelableProgressBar("Baixando modelos da webcam",
                                $"{label} ({i + 1}/{Models.Length})", request.downloadProgress))
                        {
                            request.Abort();
                            Debug.LogWarning("[Imitações] Download dos modelos cancelado.");
                            return false;
                        }
                        System.Threading.Thread.Sleep(30);
                    }

                    if (request.result != UnityWebRequest.Result.Success)
                    {
                        Debug.LogError($"[Imitações] Falha ao baixar {file}: {request.error}");
                        ok = false;
                        continue;
                    }

                    byte[] data = request.downloadHandler.data;
                    if (Hash(data) != sha)
                    {
                        Debug.LogError($"[Imitações] {file}: o arquivo baixado não confere (SHA-256). Não foi salvo.");
                        ok = false;
                        continue;
                    }

                    File.WriteAllBytes(path, data);
                    Debug.Log($"[Imitações] Modelo baixado: {path} ({data.Length / (1024f * 1024f):0.0} MB)");
                }
            }
            finally
            {
                if (interactive) EditorUtility.ClearProgressBar();
                AssetDatabase.Refresh();
            }

            if (interactive)
                EditorUtility.DisplayDialog("Modelos da webcam",
                    ok ? "Pronto! A webcam já pode ser usada (dê Play)." : "Alguns modelos falharam. Veja o Console.", "OK");
            return ok;
        }

        private static string Hash(string path)
        {
            using FileStream stream = File.OpenRead(path);
            using SHA256 sha = SHA256.Create();
            return ToHex(sha.ComputeHash(stream));
        }

        private static string Hash(byte[] data)
        {
            using SHA256 sha = SHA256.Create();
            return ToHex(sha.ComputeHash(data));
        }

        private static string ToHex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
    }
}
