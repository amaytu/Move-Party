namespace Imitacoes.Body
{
    /// <summary>
    /// Fonte que sabe medir o próprio desempenho (mostrado no F1).
    /// Implementada pela webcam; o Kinect e o simulado não precisam.
    /// </summary>
    public interface IBodySourceDiagnostics
    {
        /// <summary>Linha curta para o overlay, ex.: "câmera 30 fps · 30 esq/s · imagem→esqueleto 45 ms · modelo full".</summary>
        string DiagnosticsSummary { get; }
    }
}
