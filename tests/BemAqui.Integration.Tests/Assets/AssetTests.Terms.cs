using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.Assets.Application;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;

namespace BemAqui.Integration.Tests.Assets;

/// <summary>
/// COM-10b na OS de manutenção: sem modelo, nada muda (regressão da Konebras); com o padrão, a OS nasce com o texto, a aba só muda na OS aberta, o
/// texto congela no início e sai no PDF. O valor combinado não é campo (só quem vê custo vê o valor).
/// </summary>
public partial class AssetTests
{
    private const string TermsTemplates = "/api/v1/settings/terms-templates";

    [GeneratedRegex(@"\s+")]
    private static partial Regex TermsSpaces();

    private static async Task<string> MaintenancePdfAsync(HttpClient client, Guid id)
    {
        var response = await client.GetAsync($"{Orders}/{id}/pdf");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());
        return TermsSpaces().Replace(string.Join(" ", document.GetPages().Select(p => p.Text)), string.Empty);
    }

    private async Task ClearMaintenanceTemplatesAsync()
    {
        await using var scope = await ScopeAsync();
        await scope.ServiceProvider.GetRequiredService<IAssetsDb>().Database.ExecuteSqlRawAsync("DELETE FROM shared.terms_templates");
    }

    [Fact]
    public async Task OS_de_manutencao_sem_modelo_sai_como_antes_e_com_o_padrao_congela_no_inicio()
    {
        var supervisor = await SupervisorAsync();
        var owner = await ActorAsync(BemAqui.Identity.Domain.Group.OwnerSeedKey);
        try
        {
            var asset = (await CreateAsync(supervisor, Input(Unique("Prensa")))).GetProperty("id").GetGuid();

            // Regressão da Konebras: sem modelo, a OS abre, inicia e o PDF sai sem a seção; nada é gravado.
            var plain = await StartAsync(supervisor, await OrderAsync(supervisor, new { assetId = asset, type = "Corrective", problem = "Vazamento" }));
            var plainId = plain.GetProperty("id").GetGuid();
            await using (var scope = await ScopeAsync())
            {
                var stored = await scope.ServiceProvider.GetRequiredService<IAssetsDb>().MaintenanceOrders.AsNoTracking().SingleAsync(o => o.Id == plainId);
                (stored.TermsTemplateId, stored.TermsText, stored.TermsFrozen).Should().Be((null, null, null));
            }

            (await MaintenancePdfAsync(supervisor, plainId)).Should().NotContain("Termosdoserviço");

            // Com o padrão: o valor combinado não é campo; a OS nasce com o texto e a prévia usa os dados reais.
            (await owner.PostAsJsonAsync(TermsTemplates, new { documentType = "maintenance_order", name = "Ruim", profile = (string?)null, text = "Valor {valor}", isDefault = false }))
                .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var created = await owner.PostAsJsonAsync(TermsTemplates,
                new { documentType = "maintenance_order", name = "Serviço", profile = (string?)null, text = "## Serviço\nA OS {os} atende o bem {bem}.", isDefault = true });
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            var order = await OrderAsync(supervisor, new { assetId = asset, type = "Corrective", problem = "Ruído" });
            var id = order.GetProperty("id").GetGuid();
            var number = order.GetProperty("number").GetString()!;
            var view = await JsonAsync(await supervisor.GetAsync($"{Orders}/{id}/terms"));
            view.GetProperty("editable").GetBoolean().Should().BeTrue();
            var texts = string.Join("|", view.GetProperty("blocks").EnumerateArray().SelectMany(b => b.GetProperty("spans").EnumerateArray()).Select(s => s.GetProperty("text").GetString()));
            texts.Should().Contain("A OS " + number).And.Contain("Prensa");
            (await supervisor.GetAsync($"{Orders}/{Guid.CreateVersion7()}/terms")).StatusCode.Should().Be(HttpStatusCode.NotFound);

            var started = await StartAsync(supervisor, await JsonAsync(await supervisor.GetAsync($"{Orders}/{id}")));
            var frozen = await JsonAsync(await supervisor.GetAsync($"{Orders}/{id}/terms"));
            frozen.GetProperty("frozen").GetBoolean().Should().BeTrue();
            (await supervisor.PutAsJsonAsync($"{Orders}/{id}/terms", new { templateId = (Guid?)null, text = "Outro", version = started.GetProperty("version").GetUInt32() }))
                .StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await MaintenancePdfAsync(supervisor, id)).Should().Contain("Termosdoserviço").And.Contain("AOS" + number);
        }
        finally
        {
            await ClearMaintenanceTemplatesAsync();
        }
    }
}
