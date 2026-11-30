using Imitacoes.Sources;
using UnityEngine;

namespace Imitacoes.Webcam
{
    /// <summary>
    /// Liga a webcam à cena sem precisar recriá-la: ao dar Play, se o <see cref="ActiveBodySelector"/>
    /// não tiver uma fonte de webcam configurada, cria uma ao lado das outras fontes.
    /// (Recriar a cena pelo menu também cria, mas descarta ajustes feitos à mão.)
    /// </summary>
    internal static class WebcamBootstrap
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            ActiveBodySelector selector = Object.FindAnyObjectByType<ActiveBodySelector>();
            if (selector == null || selector.WebcamSource != null) return;

            WebcamBodySource source = Object.FindAnyObjectByType<WebcamBodySource>();
            if (source == null)
            {
                var go = new GameObject("Webcam");
                go.transform.SetParent(selector.transform.parent, false);
                source = go.AddComponent<WebcamBodySource>();
            }

            selector.WebcamSource = source;
        }
    }
}
