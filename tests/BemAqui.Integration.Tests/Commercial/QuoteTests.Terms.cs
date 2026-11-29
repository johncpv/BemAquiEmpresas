using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Identity.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>COM-10a: modelos de termos em Configurações, termos no orçamento, congelamento na aprovação, PDF e a regressão sem modelo.</summary>
public partial class QuoteTests
{
    private const string TermsBase = "/api/v1/settings/terms-templates";

    private static object TemplateBody(string type, string name, string text, bool isDefault = false) =>
        new { documentType = type, name, profile = (string?)null, text, isDefault };

    /// <summary>Remove os modelos desta classe (o tenant é compartilhado e o padrão muda a criação dos outros orçamentos).</summary>
    private Task<int> ClearTermsTemplatesAsync() => WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM shared.terms_templates"));

    [Fact]
    public async Task Modelos_de_termos_padrao_unico_validacao_e_permissao()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (_, commercial) = await ActorAsync("commercial");
        try
        {
            // CA 5: quem não tem settings.view não vê; sem settings.edit não cria.
            (await commercial.GetAsync(TermsBase)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await commercial.PostAsJsonAsync(TermsBase, TemplateBody("quote", "X", "Texto"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // CA 8: campo desconhecido e HTML são recusados, nada é gravado.
            var unknown = await owner.PostAsJsonAsync(TermsBase, TemplateBody("quote", "Ruim", "Olá {senha}"));
            unknown.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await unknown.Content.ReadAsStringAsync()).Should().Contain("{senha} não existe");
            (await owner.PostAsJsonAsync(TermsBase, TemplateBody("quote", "Ruim", "<script>x</script>"))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.PostAsJsonAsync(TermsBase, TemplateBody("invoice", "Ruim", "Texto"))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

            // CA 1 e 2: um padrão por tipo; o segundo padrão tira o primeiro.
            var first = await JsonAsync(await owner.PostAsJsonAsync(TermsBase, TemplateBody("quote", "Geral", "## Objeto\nPara {cliente}.", isDefault: true)));
            first.GetProperty("revision").GetInt32().Should().Be(1);
            var second = await owner.PostAsJsonAsync(TermsBase, TemplateBody("quote", "Serviços", "Texto de serviços", isDefault: true));
            second.StatusCode.Should().Be(HttpStatusCode.Created, await second.Content.ReadAsStringAsync());
            (await owner.PostAsJsonAsync(TermsBase, TemplateBody("quote", "Geral", "Outro"))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var list = await JsonAsync(await owner.GetAsync(TermsBase + "?documentType=quote"));
            list.EnumerateArray().Count(t => t.GetProperty("isDefault").GetBoolean()).Should().Be(1);
            list.EnumerateArray().Single(t => t.GetProperty("isDefault").GetBoolean()).GetProperty("name").GetString().Should().Be("Serviços");

            // Editar sobe a revisão; o padrão volta para o primeiro.
            var firstId = first.GetProperty("id").GetGuid();
            var current = await JsonAsync(await owner.GetAsync($"{TermsBase}/{firstId}"));
            var updated = await JsonAsync(await owner.PutAsJsonAsync($"{TermsBase}/{firstId}", new { name = "Geral", profile = (string?)null, text = "## Objeto\nPara **{cliente}**.", version = Version(current) }));
            updated.GetProperty("revision").GetInt32().Should().Be(2);
            var made = await owner.PostAsJsonAsync($"{TermsBase}/{firstId}/default", new { version = Version(updated) });
            made.StatusCode.Should().Be(HttpStatusCode.OK, await made.Content.ReadAsStringAsync());

            // CA 10: prévia com exemplos; CA 4: sugestões só dos perfis do tenant, nenhuma gravada.
            var preview = await JsonAsync(await owner.PostAsJsonAsync($"{TermsBase}/preview", new { documentType = "quote", text = "Cliente {cliente}" }));
            preview.GetProperty("blocks")[0].GetProperty("spans")[0].GetProperty("text").GetString().Should().Be("Cliente Construtora Exemplo Ltda.");
            var suggestions = await JsonAsync(await owner.GetAsync($"{TermsBase}/suggestions"));
            suggestions.GetArrayLength().Should().BeGreaterThan(0);
            (await WithDbAsync(db => db.TermsTemplates.CountAsync())).Should().Be(2);

            // CA 3: excluir é lógico.
            // O padrão saiu do segundo (a versão mudou): exclui com a versão de agora.
            var secondId = second.Headers.Location!.ToString().Split('/')[^1];
            var secondNow = await JsonAsync(await owner.GetAsync($"{TermsBase}/{secondId}"));
            secondNow.GetProperty("isDefault").GetBoolean().Should().BeFalse();
            var deleted = await owner.DeleteAsync($"{TermsBase}/{secondId}?version={Version(secondNow)}");
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
            (await JsonAsync(await owner.GetAsync(TermsBase))).GetArrayLength().Should().Be(1);
        }
        finally
        {
            await ClearTermsTemplatesAsync();
        }
    }

    [Fact]
    public async Task Orcamento_nasce_com_o_padrao_ajusta_e_congela_na_aprovacao()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        try
        {
            var quoteTemplate = await JsonAsync(await owner.PostAsJsonAsync(TermsBase, TemplateBody("quote", "Proposta", "# Proposta\nValor de **{valor}** para {cliente}.", isDefault: true)));
            var contractTemplate = await JsonAsync(await owner.PostAsJsonAsync(TermsBase,
                TemplateBody("contract", "Contrato", "## Partes\nContratante: {cliente}, {cnpj}.\n## Pagamento\n{marcos}\n- Mensalidade: {mensalidade}", isDefault: true)));
            var otherContract = await JsonAsync(await owner.PostAsJsonAsync(TermsBase, TemplateBody("contract", "Outro", "Cláusula alternativa.")));

            // CA 11: nasce com os padrões.
            var (id, quote, customer) = await SentQuoteAsync(owner, canary: false);
            var view = await JsonAsync(await owner.GetAsync($"{Base}/{id}/terms"));
            view.GetProperty("quote").GetProperty("templateId").GetGuid().Should().Be(quoteTemplate.GetProperty("id").GetGuid());
            view.GetProperty("contract").GetProperty("text").GetString().Should().Contain("{marcos}");
            view.GetProperty("editable").GetBoolean().Should().BeFalse();

            // Enviado: só leitura (CA 12).
            (await owner.PutAsJsonAsync($"{Base}/{id}/terms", new { kind = "quote", templateId = (Guid?)null, text = "x", version = Version(quote) }))
                .StatusCode.Should().Be(HttpStatusCode.Conflict);

            // Em outro orçamento (rascunho): trocar o modelo, ajustar o texto, modelo de outro tipo e campo desconhecido.
            var draft = await JsonAsync(await owner.SendAsync(Post(Base, new { partyId = customer, contactId = (Guid?)null, siteAddressId = (Guid?)null })));
            var draftId = draft.GetProperty("id").GetGuid();
            var wrongType = await owner.PutAsJsonAsync($"{Base}/{draftId}/terms", new { kind = "contract", templateId = quoteTemplate.GetProperty("id").GetGuid(), text = (string?)null, version = Version(draft) });
            wrongType.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await wrongType.Content.ReadAsStringAsync()).Should().Contain("Escolha um modelo de termos ativo.");
            var swapped = await JsonAsync(await owner.PutAsJsonAsync($"{Base}/{draftId}/terms",
                new { kind = "contract", templateId = otherContract.GetProperty("id").GetGuid(), text = (string?)null, version = Version(draft) }));
            swapped.GetProperty("contract").GetProperty("text").GetString().Should().Be("Cláusula alternativa.");
            (await owner.PutAsJsonAsync($"{Base}/{draftId}/terms", new { kind = "quote", templateId = (Guid?)null, text = "Olá {senha}", version = Version(swapped) }))
                .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

            // CA 10: prévia com dados reais; campo sem valor vira "—" e é avisado.
            var preview = await JsonAsync(await owner.PostAsJsonAsync($"{Base}/{id}/terms/preview", new { kind = "contract", text = "{marcos} | {mensalidade}" }));
            var line = preview.GetProperty("blocks")[0].GetProperty("spans")[0].GetProperty("text").GetString();
            line.Should().Contain("30% (R$").And.Contain("na assinatura do contrato").And.EndWith("| —");
            preview.GetProperty("missingFields").EnumerateArray().Select(f => f.GetString()).Should().Equal("mensalidade");

            // CA 14: PDF do orçamento com a seção.
            var number = quote.GetProperty("number").GetString()!;
            var pdf = await PdfTextAsync(owner, $"{Base}/{id}/pdf", $"{number}-rev0.pdf");
            pdf.Should().Contain("Termosecondições").And.Contain("Valorde");

            // CA 15: aprovação congela; mudar o modelo e o cliente depois não muda nada.
            var (contractId, _) = await ApproveAsync(owner, id, quote, Today);
            var legalName = await WithDbAsync(db => db.Parties.Where(p => p.Id == customer).Select(p => p.LegalName).SingleAsync());
            var contract = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}"));
            var clauses = contract.GetProperty("terms");
            clauses.GetArrayLength().Should().Be(5);
            clauses[0].GetProperty("kind").GetString().Should().Be("Clause");
            clauses[1].GetProperty("spans")[0].GetProperty("text").GetString().Should().Be($"Contratante: {legalName}, —.");

            var template = await JsonAsync(await owner.GetAsync($"{TermsBase}/{contractTemplate.GetProperty("id").GetGuid()}"));
            (await owner.PutAsJsonAsync($"{TermsBase}/{template.GetProperty("id").GetGuid()}", new { name = "Contrato", profile = (string?)null, text = "Mudou tudo.", version = Version(template) }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            await WithDbAsync(db => db.Parties.Where(p => p.Id == customer).ExecuteUpdateAsync(u => u.SetProperty(p => p.LegalName, "Outro nome")));
            var again = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}"));
            again.GetProperty("terms").GetRawText().Should().Be(clauses.GetRawText());
            var frozenQuote = await JsonAsync(await owner.GetAsync($"{Base}/{id}/terms"));
            frozenQuote.GetProperty("quote").GetProperty("frozen").GetBoolean().Should().BeTrue();
            frozenQuote.GetProperty("quote").GetProperty("blocks")[1].GetProperty("spans")[2].GetProperty("text").GetString().Should().Be(" para " + legalName + ".");

            // CA 16: PDF do contrato com as cláusulas congeladas.
            var contractPdf = await PdfTextAsync(owner, $"/api/v1/contracts/{contractId}/pdf", contract.GetProperty("number").GetString() + ".pdf");
            contractPdf.Should().Contain("Cláusulas").And.Contain("1.Partes").And.Contain("2.Pagamento").And.NotContain("Mudoutudo");
        }
        finally
        {
            await ClearTermsTemplatesAsync();
        }
    }

    /// <summary>CA 17 (regressão Konebras): sem modelo, o orçamento e o contrato nascem sem texto e os PDFs não ganham seção.</summary>
    [Fact]
    public async Task Sem_modelo_os_documentos_saem_como_antes()
    {
        await ClearTermsTemplatesAsync();
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (id, quote, _) = await SentQuoteAsync(owner, canary: false);
        var view = await JsonAsync(await owner.GetAsync($"{Base}/{id}/terms"));
        view.GetProperty("quote").GetProperty("text").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("contract").GetProperty("text").ValueKind.Should().Be(JsonValueKind.Null);

        var number = quote.GetProperty("number").GetString()!;
        (await PdfTextAsync(owner, $"{Base}/{id}/pdf", $"{number}-rev0.pdf")).Should().NotContain("Termosecondições");

        var (contractId, _) = await ApproveAsync(owner, id, quote, Today);
        var contract = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}"));
        (!contract.TryGetProperty("terms", out var terms) || terms.ValueKind == JsonValueKind.Null).Should().BeTrue();
        (await WithDbAsync(db => db.Quotes.Where(q => q.Id == id).Select(q => new { q.TermsText, q.ContractTermsText, q.TermsFrozen }).SingleAsync()))
            .Should().BeEquivalentTo(new { TermsText = (string?)null, ContractTermsText = (string?)null, TermsFrozen = (string?)null });
        (await PdfTextAsync(owner, $"/api/v1/contracts/{contractId}/pdf", contract.GetProperty("number").GetString() + ".pdf")).Should().NotContain("Cláusulas");
    }
}
