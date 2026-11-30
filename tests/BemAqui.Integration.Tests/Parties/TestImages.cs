using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BemAqui.Integration.Tests.Parties;

/// <summary>Imagens de verdade para os testes de logo (CAD-07): o QuestPDF decodifica o PNG.</summary>
internal static class TestImages
{
    /// <summary>PNG de verdade (RGBA sólido), para o QuestPDF decodificar.</summary>
    public static byte[] Png(int width, int height)
    {
        using var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < width; x++)
            {
                raw.Write([0x21, 0x48, 0xC0, 0xFF]);
            }
        }

        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(z);
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typed = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        s.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(len, Crc(typed));
        s.Write(len);
    }

    private static uint Crc(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }

    /// <summary>
    /// PoC da revisão de segurança da UX-01 (C1): SVG de ~105 KB com 400 níveis de &lt;use&gt; e 10 cópias por nível (~4.400 elementos). Passava no
    /// limpador e derrubava o processo no renderizador do PDF; agora o servidor recusa qualquer SVG.
    /// </summary>
    public static byte[] UseBombSvg()
    {
        var svg = new StringBuilder("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 10 10\"><defs><g id=\"l0\"><rect width=\"1\" height=\"1\"/></g>");
        for (var level = 1; level <= 400; level++)
        {
            svg.Append("<g id=\"l").Append(level).Append("\">");
            for (var copy = 0; copy < 10; copy++)
            {
                svg.Append("<use xlink:href=\"#l").Append(level - 1).Append("\"/>");
            }

            svg.Append("</g>");
        }

        return Encoding.UTF8.GetBytes(svg.Append("</defs><use xlink:href=\"#l400\"/></svg>").ToString());
    }
}
