using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Identity.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// COM-10b no aditivo e na OS de instalação: sem modelo, nada muda (regressão da Konebras); com o padrão, o documento nasce com o texto, congela no
/// momento próprio (aprovação do aditivo, início da OS) e sai no PDF. Aditivo de outro contrato é 404 (IDOR).
/// </summary>
public partial class QuoteTests
{
    private static string BlockTexts(JsonElement view) =>
        string.Join("|", view.GetProperty("blocks").EnumerateArray().SelectMany(b => b.GetProperty("spans").EnumerateArray()).Select(s => s.GetProperty("text").GetString()));

    private static object AmendmentBody() =>
        new { description = "Mais uma parada", valueDelta = 1_000m, daysDelta = 5, milestones = new[] { Milestone("Sinal do aditivo", 100m) }, reductions = (object[]?)null, budgetDeltas = (object?)null, version = (uint?)null };

    private async Task<JsonElement> ApprovedAmendmentAsync(HttpClient author, HttpClient approver, string path)
    {
        var created = await author.SendAsync(Post(path, AmendmentBody()));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var amendment = await JsonAsync(created);
        var id = amendment.GetProperty("id").GetGuid();
        amendment = await JsonAsync(await author.PostAsJsonAsync($"{path}/{id}/submit", new { version = Version(amendment) }));
        var approved = await approver.PostAsJsonAsync($"{path}/{id}/approve", new { version = Version(amendment) });
        approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
        await DrainAsync();
        return await JsonAsync(approved);
    }

    [Fact]
    public async Task Aditivo_sem_modelo_sai_como_antes_e_com_o_padrao_congela_na_aprovacao()
    {
        var (_, author) = await ActorAsync(Group.OwnerSeedKey);
        var (_, approver) = await ActorAsync(Group.OwnerSeedKey);
        try
        {
            var (id, quote, _) = await SentQuoteAsync(author, canary: false);
            var (contractId, _) = await ApproveAsync(author, id, quote, Today);
            var path = $"/api/v1/contracts/{contractId}/amendments";

            // Regressão da Konebras: sem modelo, o aditivo nasce, é aprovado e sai no PDF sem a seção.
            var plain = await ApprovedAmendmentAsync(author, approver, path);
            var plainId = plain.GetProperty("id").GetGuid();
            var stored = await WithDbAsync(db => db.ContractAmendments.AsNoTracking().SingleAsync(a => a.Id == plainId));
            (stored.TermsTemplateId, stored.TermsText, stored.TermsFrozen).Should().Be((null, null, null));
            var number = (await JsonAsync(await author.GetAsync($"/api/v1/contracts/{contractId}"))).GetProperty("number").GetString()!;
            (await PdfTextAsync(author, $"{path}/{plainId}/pdf", $"{number}-aditivo-1.pdf")).Should().NotContain("Termosdoaditivo");

            // Com o padrão: nasce com o texto, a prévia usa os dados reais e a aprovação congela.
            var template = await author.PostAsJsonAsync(TermsBase, TemplateBody("amendment", "Aditivo padrão", "## Alteração\nO {aditivo} do contrato {contrato} soma {variacao_valor}.", isDefault: true));
            template.StatusCode.Should().Be(HttpStatusCode.Created, await template.Content.ReadAsStringAsync());
            var created = await author.SendAsync(Post(path, AmendmentBody()));
            var draft = await JsonAsync(created);
            var draftId = draft.GetProperty("id").GetGuid();
            var view = await JsonAsync(await author.GetAsync($"{path}/{draftId}/terms"));
            view.GetProperty("editable").GetBoolean().Should().BeTrue();
            BlockTexts(view).Should().Contain("Aditivo 2").And.Contain(number);

            // IDOR: o aditivo pela rota de outro contrato é 404.
            (await author.GetAsync($"/api/v1/contracts/{Guid.CreateVersion7()}/amendments/{draftId}/terms")).StatusCode.Should().Be(HttpStatusCode.NotFound);

            draft = await JsonAsync(await author.GetAsync($"{path}/{draftId}"));
            draft = await JsonAsync(await author.PostAsJsonAsync($"{path}/{draftId}/submit", new { version = Version(draft) }));
            (await author.PutAsJsonAsync($"{path}/{draftId}/terms", new { templateId = (Guid?)null, text = "Outro", version = Version(draft) })).StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await approver.PostAsJsonAsync($"{path}/{draftId}/approve", new { version = Version(draft) })).StatusCode.Should().Be(HttpStatusCode.OK);
            await DrainAsync();

            var frozen = await JsonAsync(await author.GetAsync($"{path}/{draftId}/terms"));
            frozen.GetProperty("frozen").GetBoolean().Should().BeTrue();
            (await PdfTextAsync(author, $"{path}/{draftId}/pdf", $"{number}-aditivo-2.pdf")).Should().Contain("Termosdoaditivo").And.Contain("OAditivo2docontrato" + number);
        }
        finally
        {
            await ClearTermsTemplatesAsync();
        }
    }

    [Fact]
    public async Task OS_de_instalacao_sem_modelo_sai_como_antes_e_com_o_padrao_congela_no_inicio()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        try
        {
            var installer = await CustomerAsync(owner, "Installer");

            async Task<(Guid Id, JsonElement Os)> StartedAsync()
            {
                var (id, quote, _) = await SentQuoteAsync(owner, canary: false, milestones: AcceptanceMilestones);
                var (_, projectId) = await ApproveAsync(owner, id, quote, Today.AddDays(-5));
                var created = await owner.SendAsync(Post(Installations,
                    new { projectId, projectItemIds = (Guid[]?)null, installerId = installer, contractValue = 5_000m, plannedStart = Iso(Today), plannedEnd = Iso(Today.AddDays(5)) }));
                created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
                var os = await JsonAsync(created);
                var osId = os.GetProperty("id").GetGuid();
                var view = await JsonAsync(await owner.GetAsync($"{Installations}/{osId}/terms"));
                view.GetProperty("editable").GetBoolean().Should().BeTrue();
                var started = await owner.PostAsJsonAsync($"{Installations}/{osId}/start", new { date = Iso(Today), version = Version(os) });
                started.StatusCode.Should().Be(HttpStatusCode.OK, await started.Content.ReadAsStringAsync());
                await DrainAsync();
                return (osId, await JsonAsync(started));
            }

            // Regressão da Konebras: sem modelo, nada é gravado e o PDF não tem a seção.
            var (plainId, plainOs) = await StartedAsync();
            var stored = await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == plainId));
            (stored.TermsText, stored.TermsFrozen).Should().Be((null, null));
            var plainNumber = plainOs.GetProperty("number").GetString()!;
            (await InstallationPdfTextAsync(owner, $"{Installations}/{plainId}/pdf", plainNumber + ".pdf")).Should().NotContain("Termosdainstalação");

            // Com o padrão: congela no início, com o instalador; o valor combinado não é campo (o PDF não mostra o valor).
            (await owner.PostAsJsonAsync(TermsBase, TemplateBody("installation_order", "Instalação", "Valor {valor}"))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.PostAsJsonAsync(TermsBase, TemplateBody("installation_order", "Instalação", "## Execução\nA OS {os} vale de {inicio_previsto} a {fim_previsto}.", isDefault: true)))
                .StatusCode.Should().Be(HttpStatusCode.Created);
            var (osId, os) = await StartedAsync();
            var number = os.GetProperty("number").GetString()!;
            var frozen = await JsonAsync(await owner.GetAsync($"{Installations}/{osId}/terms"));
            frozen.GetProperty("frozen").GetBoolean().Should().BeTrue();
            BlockTexts(frozen).Should().Contain("A OS " + number);
            (await InstallationPdfTextAsync(owner, $"{Installations}/{osId}/pdf", number + ".pdf")).Should().Contain("Termosdainstalação").And.NotContain("5.000,00");
        }
        finally
        {
            await ClearTermsTemplatesAsync();
        }
    }

    /// <summary>
    /// Revisão de segurança M2: a OS impressa vai ao instalador, então o primeiro PDF congela o texto ainda na OS aberta, e a aba passa a 409. B5: o
    /// mesmo modelo sem texto é 422 (não apaga o texto).
    /// </summary>
    [Fact]
    public async Task OS_de_instalacao_congela_no_primeiro_PDF()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        try
        {
            (await owner.PostAsJsonAsync(TermsBase, TemplateBody("installation_order", "Instalação PDF", "## Execução\nA OS {os} começa em {inicio_previsto}.", isDefault: true)))
                .StatusCode.Should().Be(HttpStatusCode.Created);
            var installer = await CustomerAsync(owner, "Installer");
            var (id, quote, _) = await SentQuoteAsync(owner, canary: false, milestones: AcceptanceMilestones);
            var (_, projectId) = await ApproveAsync(owner, id, quote, Today.AddDays(-5));
            var created = await owner.SendAsync(Post(Installations,
                new { projectId, projectItemIds = (Guid[]?)null, installerId = installer, contractValue = 5_000m, plannedStart = Iso(Today), plannedEnd = Iso(Today.AddDays(5)) }));
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            var os = await JsonAsync(created);
            var osId = os.GetProperty("id").GetGuid();
            var number = os.GetProperty("number").GetString()!;

            var view = await JsonAsync(await owner.GetAsync($"{Installations}/{osId}/terms"));
            var templateId = view.GetProperty("templateId").GetGuid();
            (await owner.PutAsJsonAsync($"{Installations}/{osId}/terms", new { templateId, text = (string?)null, version = Version(view) }))
                .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

            (await InstallationPdfTextAsync(owner, $"{Installations}/{osId}/pdf", number + ".pdf")).Should().Contain("Termosdainstalação").And.Contain("AOS" + number);
            var frozen = await JsonAsync(await owner.GetAsync($"{Installations}/{osId}/terms"));
            frozen.GetProperty("frozen").GetBoolean().Should().BeTrue();
            frozen.GetProperty("editable").GetBoolean().Should().BeFalse();
            var locked = await owner.PutAsJsonAsync($"{Installations}/{osId}/terms", new { templateId, text = "Outro texto", version = Version(frozen) });
            locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await JsonAsync(locked)).GetProperty("code").GetString().Should().Be("terms_not_editable");
        }
        finally
        {
            await ClearTermsTemplatesAsync();
        }
    }
}
