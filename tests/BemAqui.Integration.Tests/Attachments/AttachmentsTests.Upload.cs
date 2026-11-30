using System.Text;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Attachments;

public partial class AttachmentsTests
{
    [Fact]
    public async Task Upload_valido_fica_limpo_e_baixa_com_o_conteudo()
    {
        var (provider, _, root) = await CreateAsync(postgres);
        await using var disposeProvider = provider;

        var uploaded = await UploadAsync(provider, "../../etc/proposta.pdf", Pdf);

        uploaded.IsSuccess.Should().BeTrue();
        uploaded.Value.FileName.Should().Be("proposta.pdf", "o nome enviado nunca vira caminho");
        uploaded.Value.ScanStatus.Should().Be(ScanStatus.Clean);
        FilesIn(root).Should().ContainSingle().Which.Should().NotContain("proposta", "o arquivo fica em caminho aleatório");

        var download = await DownloadAsync(provider, uploaded.Value.Id);
        using var reader = new StreamReader(download.Value.Content);
        (await reader.ReadToEndAsync()).Should().StartWith("%PDF-1.7");
        download.Value.ContentType.Should().Be("application/pdf");
    }

    /// <summary>Revisão de segurança da UX-01 (C1): SVG nunca entra, nem pelo nome nem pelo conteúdo, com a mensagem de usar a tela (que converte).</summary>
    [Theory]
    [InlineData("logo.svg", false)]
    [InlineData("logo.SVG", true)]
    [InlineData("logo.xml", true)]
    [InlineData("logo.png", true)]
    public async Task Svg_e_recusado_com_a_mensagem_de_converter(string fileName, bool useBomb)
    {
        var (provider, _, root) = await CreateAsync(postgres);
        await using var disposeProvider = provider;
        var content = useBomb ? Parties.TestImages.UseBombSvg() : Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"1\" height=\"1\"/></svg>");

        var uploaded = await UploadAsync(provider, fileName, content);

        uploaded.Error!.Code.Should().Be("attachment.svg_not_accepted");
        uploaded.Error.Message.Should().Be("Envie a imagem em PNG, JPG ou WebP. O sistema converte o SVG automaticamente quando você usa a tela.");
        FilesIn(root).Should().BeEmpty();
    }

    [Theory]
    [InlineData("fatura.pdf", "MZ executavel disfarcado")]
    [InlineData("pagina.html", "<!doctype html><html><script>alert(1)</script></html>")]
    public async Task Tipo_ou_conteudo_fora_da_allowlist_e_recusado(string fileName, string content)
    {
        var (provider, _, root) = await CreateAsync(postgres);
        await using var disposeProvider = provider;

        var uploaded = await UploadAsync(provider, fileName, Encoding.UTF8.GetBytes(content));

        uploaded.Error!.Code.Should().Be("attachment.type_not_allowed");
        uploaded.Error.Type.Should().Be(ErrorType.Validation);
        FilesIn(root).Should().BeEmpty();
    }

    [Fact]
    public async Task Arquivo_acima_de_25MB_e_recusado()
    {
        var (provider, _, _) = await CreateAsync(postgres);
        await using var disposeProvider = provider;
        var big = new byte[AttachmentPolicy.MaxSize + 1];
        Pdf.CopyTo(big, 0);

        (await UploadAsync(provider, "grande.pdf", big)).Error!.Code.Should().Be("attachment.size");
    }

    [Fact]
    public async Task Ameaca_detectada_descarta_o_arquivo_e_recusa_o_envio()
    {
        var (provider, scanner, root) = await CreateAsync(postgres);
        await using var disposeProvider = provider;
        scanner.Verdict = ScanVerdict.Infected;

        var uploaded = await UploadAsync(provider, "proposta.pdf", Pdf);

        uploaded.Error!.Code.Should().Be("attachment.infected");
        FilesIn(root).Should().BeEmpty();
        await using var scope = provider.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<BemAquiDbContext>().Attachments.CountAsync()).Should().Be(0);
    }
}
