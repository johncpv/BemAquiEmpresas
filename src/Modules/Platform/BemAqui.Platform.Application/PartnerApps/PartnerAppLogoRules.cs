using System.Buffers.Binary;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>
/// Logo do aplicativo parceiro (INT-11 CA 8, decisão P7): só PNG ou JPEG, até 1 MiB e 1024 × 1024 px. O tipo sai da assinatura do arquivo e as dimensões do
/// cabeçalho (IHDR do PNG, SOF do JPEG), nunca do <c>Content-Type</c> nem da extensão. Recusa também bytes depois do fim da imagem (depois do <c>IEND</c> ou do
/// <c>FFD9</c>), PNG animado (<c>acTL</c>), arquivo truncado e qualquer outro formato (SVG, GIF, WebP).
/// </summary>
public static class PartnerAppLogoRules
{
    public const int MaxBytes = 1024 * 1024;

    public const int MaxSide = 1024;

    /// <summary>Teto do corpo da rota de envio (1,1 MiB): o servidor nem lê corpo maior.</summary>
    public const long RequestLimit = MaxBytes + (MaxBytes / 10);

    public const string Refused = "Envie um PNG ou JPEG de até 1 MB e 1024 × 1024 px.";

    /// <summary>Chave do cache do logo servido ao tenant (5 min por processo, INT-06b CA 5); trocar o logo a remove neste processo.</summary>
    public static string CacheKey(string clientId) => "partner-app-logo:" + clientId;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>O tipo detectado (<c>image/png</c> ou <c>image/jpeg</c>) quando o arquivo serve; senão null.</summary>
    public static string? Detect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > MaxBytes)
        {
            return null;
        }

        if (bytes.StartsWith(PngSignature))
        {
            return Png(bytes) ? "image/png" : null;
        }

        return bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF && Jpeg(bytes) ? "image/jpeg" : null;
    }

    private static bool Png(ReadOnlySpan<byte> bytes)
    {
        var at = PngSignature.Length;
        var first = true;
        while (at + 12 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[at..]);
            var type = bytes.Slice(at + 4, 4);
            if (length > int.MaxValue || at + 12L + length > bytes.Length)
            {
                return false; // bloco maior que o arquivo: truncado ou forjado
            }

            var data = bytes.Slice(at + 8, (int)length);
            if (first)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13)
                {
                    return false;
                }

                var width = BinaryPrimitives.ReadUInt32BigEndian(data);
                var height = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                if (width is 0 or > MaxSide || height is 0 or > MaxSide)
                {
                    return false;
                }

                first = false;
            }
            else if (type.SequenceEqual("acTL"u8))
            {
                return false; // PNG animado
            }

            at += 12 + (int)length;
            if (type.SequenceEqual("IEND"u8))
            {
                return at == bytes.Length; // nada depois do fim da imagem
            }
        }

        return false; // sem IEND
    }

    private static bool Jpeg(ReadOnlySpan<byte> bytes)
    {
        var at = 2;
        var sized = false;
        while (at + 4 <= bytes.Length)
        {
            if (bytes[at] != 0xFF)
            {
                return false;
            }

            var marker = bytes[at + 1];
            if (marker == 0xFF)
            {
                at++; // preenchimento
                continue;
            }

            if (marker == 0xD9)
            {
                return false; // fim sem varredura
            }

            if (marker is >= 0xD0 and <= 0xD7 or 0x01)
            {
                at += 2;
                continue;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 2)..]);
            if (length < 2 || at + 2 + length > bytes.Length)
            {
                return false;
            }

            if (marker is (>= 0xC0 and <= 0xC3) or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF))
            {
                if (length < 7)
                {
                    return false;
                }

                int height = BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 5)..]);
                int width = BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 7)..]);
                if (width is 0 or > MaxSide || height is 0 or > MaxSide)
                {
                    return false;
                }

                sized = true;
            }

            at += 2 + length;
            if (marker != 0xDA)
            {
                continue;
            }

            // Dados da varredura até o próximo marcador (FF00 é byte de dado; FFD0–FFD7 é reinício).
            while (at + 1 < bytes.Length && !(bytes[at] == 0xFF && bytes[at + 1] != 0x00 && bytes[at + 1] is not (>= 0xD0 and <= 0xD7)))
            {
                at++;
            }

            if (at + 1 >= bytes.Length)
            {
                return false; // sem FFD9
            }

            if (bytes[at + 1] == 0xD9)
            {
                return sized && at + 2 == bytes.Length; // nada depois do fim da imagem
            }
        }

        return false;
    }
}
