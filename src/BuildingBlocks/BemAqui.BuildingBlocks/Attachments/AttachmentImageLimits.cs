namespace BemAqui.BuildingBlocks.Attachments;

/// <summary>
/// Limites do servidor para as imagens do componente de envio (UX-01 CA 8). A interface já ajusta a imagem antes de enviar (logo: 1024 px e 1 MB;
/// foto: 2048 px e 5 MB); estes valores só pegam quem chama a API direto, inclusive a bomba de descompressão (pixels pelo cabeçalho).
/// </summary>
public static class AttachmentImageLimits
{
    public const int LogoMaxSide = 1024;
    public const long LogoMaxSize = 1024 * 1024;
    public const long LogoMaxPixels = (long)LogoMaxSide * LogoMaxSide;

    public const int PhotoMaxSide = 8192;
    public const long PhotoMaxPixels = 40_000_000;
}
