using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Pdf;
using FluentAssertions;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using UglyToad.PdfPig;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>UX-01 CA 11 e CAD-07 CA 6 e 9: logo SVG desenhado como vetor, logo do terceiro ao lado do da empresa e, sem ele, o cabeçalho de sempre.</summary>
public class PdfPartyLogoTests
{
    /// <summary>PNG de verdade (RGBA sólido), para o QuestPDF decodificar.</summary>
    internal static byte[] Png(int width, int height)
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

    private sealed class Sample(PdfFrame frame) : PdfDocumentFrame(frame, new PdfDocumentHeader("Orçamento", "ORC-2026-0001", new DateOnly(2026, 11, 29)))
    {
        protected override void ComposeContent(IContainer container) => container.Text("Corpo");
    }

    private static async Task<(int Images, string Text)> RenderAsync(PdfFrame frame)
    {
        var pdf = await new QuestPdfRenderer().RenderAsync(new Sample(frame));
        using var document = PdfDocument.Open(pdf);
        var page = document.GetPage(1);
        return (page.GetImages().Count(), page.Text);
    }

    private static PdfFrame Frame(byte[]? companyLogo, byte[]? partyLogo) => PdfFrameTests.Frame with
    {
        Company = PdfFrameTests.Frame.Company with { Logo = companyLogo },
        PartyLogo = partyLogo,
    };

    [Fact]
    public async Task Sem_logo_do_terceiro_o_cabecalho_e_o_de_sempre()
    {
        var (images, text) = await RenderAsync(Frame(Png(40, 20), null));
        images.Should().Be(1, "só o logo da empresa (regressão: documento sem logo de terceiro sai como hoje)");
        text.Should().Contain("Konebras Elevadores Ltda");
    }

    [Fact]
    public async Task Logo_do_terceiro_sai_ao_lado_do_da_empresa()
    {
        var (images, _) = await RenderAsync(Frame(Png(40, 20), Png(30, 30)));
        images.Should().Be(2);
        (await RenderAsync(Frame(null, Png(30, 30)))).Images.Should().Be(1, "sem logo da empresa, o nome dela e o logo do terceiro");
    }

    [Fact]
    public async Task Logo_svg_limpo_e_desenhado_como_vetor()
    {
        var svg = SvgSanitizer.Sanitize(Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 40\"><rect width=\"100\" height=\"40\" fill=\"#2148c0\"/></svg>")).Content!;
        PdfLogo.IsSvg(svg).Should().BeTrue();
        PdfLogo.IsSvg(Png(2, 2)).Should().BeFalse();
        var (images, text) = await RenderAsync(Frame(svg, svg));
        images.Should().Be(0, "vetor, não imagem");
        text.Should().Contain("Orçamento");
    }
}
