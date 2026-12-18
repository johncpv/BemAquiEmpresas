using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;

namespace BemAqui.Integration.Tests.Settings;

/// <summary>
/// ITG-06, "Baixar roteiro" (<c>GET /api/v1/settings/integrations/{key}/roadmap-pdf</c>): PDF com 200, attachment e no-store, sem client id, sem titular do
/// certificado e sem o nome de quem baixou; quem não vê o cartão recebe 403/404; conta de outro banco ou de outro tenant, 404 (IDOR). Um tenant por teste.
/// </summary>
public partial class IntegrationRoadmapTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string ClientId = "client-id-de-teste-nao-sai";
    private const string Subject = "CN=Titular Secreto";

    private sealed record Workspace(Tenant Tenant, string Host);

    private static string Url(string key, Guid? subject = null) => "/api/v1/settings/integrations/" + key + "/roadmap-pdf" + (subject is { } id ? "?subjectId=" + id : string.Empty);

    private async Task<Workspace> SpaceAsync()
    {
        var key = "itg06-" + Guid.NewGuid().ToString("N")[..8];
        return new Workspace(await tenancy.ProvisionAsync(key, "Roteiro " + key, key + ".localhost"), key + ".localhost");
    }

    private async Task<AsyncServiceScope> ScopeAsync(Workspace space)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(space.Tenant.Id))!;
        return await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    /// <summary>Proprietário (seed) ou grupo próprio só com a leitura dos módulos pedidos.</summary>
    private async Task<(HttpClient Client, Guid UserId)> ActorAsync(Workspace space, bool owner, params string[] viewModules)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(space.Tenant, "r" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(space))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            Guid groupId;
            if (owner)
            {
                groupId = await db.Groups.Where(g => g.SeedKey == BemAqui.Identity.Domain.Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            }
            else
            {
                var custom = new BemAqui.Identity.Domain.Group { Name = "Leitura " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(custom);
                foreach (var module in viewModules)
                {
                    db.GroupModules.Add(new GroupModule { GroupId = custom.Id, ModuleCode = module, Enabled = true });
                    db.GroupPermissions.Add(new GroupGrant { GroupId = custom.Id, ModuleCode = module, Action = "view" });
                }

                groupId = custom.Id;
            }

            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = space.Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(space.Tenant.Id, space.Host, userId: id, stamp: stamp));
        return (client, id);
    }

    /// <summary>Conta do banco <paramref name="bankCode"/>; no 077, com a credencial em Produção (client id e titular que nunca podem sair no PDF).</summary>
    private async Task<Guid> AccountAsync(Workspace space, string bankCode = "077")
    {
        await using var scope = await ScopeAsync(space);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var now = DateTimeOffset.UtcNow;
        var account = new BankAccount { Name = "Conta Principal", Kind = BankAccountKind.Bank, BankCode = bankCode, IsActive = true, CreatedAt = now };
        db.Set<BankAccount>().Add(account);
        if (bankCode == "077")
        {
            var bank = BankIntegration.For(account.Id);
            bank.Environment = BankEnvironment.Production;
            bank.Configure(new BankIntegrationSecrets(ClientId, "fim9", ClientId, ClientId, ClientId, null),
                new BankCertificateInfo(BankCertificateFormat.Pem, now.AddDays(200), "ab12", Subject), null, null, now);
            db.Set<BankIntegration>().Add(bank);
        }

        await db.SaveChangesAsync();
        return account.Id;
    }

    private static async Task<string> PdfTextAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        response.Content.Headers.ContentDisposition.FileName.Should().MatchRegex(@"^roteiro-[a-z0-9-]+-\d{4}-\d{2}-\d{2}\.pdf$");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        using var document = PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());
        return Spaces().Replace(string.Join(" ", document.GetPages().Select(p => p.Text)), string.Empty);
    }

    [Fact]
    public async Task Roteiro_do_Inter_por_conta_sai_em_PDF_sem_segredo_e_sem_quem_baixou()
    {
        var space = await SpaceAsync();
        var (owner, _) = await ActorAsync(space, owner: true);
        var account = await AccountAsync(space);

        var text = await PdfTextAsync(await owner.GetAsync(Url("inter", account)));

        text.Should().Contain("Roteirodeintegração:BancoInter").And.Contain("ContaPrincipal").And.Contain("Passos").And.Contain("Nãomarque")
            .And.Contain("Feito", "a credencial salva prova os passos de fora");
        text.Should().NotContain(ClientId).And.NotContain("fim9").And.NotContain("ab12").And.NotContain("TitularSecreto").And.NotContain("@teste.com");
        text.Should().NotContain("Usuáriodeteste", "o arquivo é repassado: não leva o nome de quem baixou");

        (await PdfTextAsync(await owner.GetAsync(Url("inter")))).Should().Contain("ContaPrincipal", "com uma conta só, a conta é a do cartão");
        (await PdfTextAsync(await owner.GetAsync(Url("fiscal")))).Should().Contain("Emissorfiscal");
    }

    [Fact]
    public async Task Quem_nao_ve_o_cartao_recebe_403_ou_404()
    {
        var space = await SpaceAsync();
        var account = await AccountAsync(space);
        var (settingsOnly, _) = await ActorAsync(space, owner: false, "settings");
        var (financeOnly, _) = await ActorAsync(space, owner: false, "finance");

        (await settingsOnly.GetAsync(Url("inter", account))).StatusCode.Should().Be(HttpStatusCode.NotFound, "sem o Financeiro em grupo nenhum, o cartão do Inter não sai");
        (await financeOnly.GetAsync(Url("inter", account))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "sem a leitura das Configurações, nem a Central");
        (await settingsOnly.GetAsync(Url("events"))).StatusCode.Should().Be(HttpStatusCode.NotFound, "Eventos recebidos não tem checklist");
    }

    /// <summary>IDOR: conta de outro banco do mesmo tenant e conta 077 de outro tenant respondem 404; subjectId fora do Inter também.</summary>
    [Fact]
    public async Task Conta_que_nao_e_do_Inter_ou_de_outro_tenant_responde_404()
    {
        var space = await SpaceAsync();
        var other = await SpaceAsync();
        var (owner, _) = await ActorAsync(space, owner: true);
        await AccountAsync(space);
        var otherBank = await AccountAsync(space, "001");
        var foreign = await AccountAsync(other);

        (await owner.GetAsync(Url("inter", otherBank))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync(Url("inter", foreign))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync(Url("inter", Guid.NewGuid()))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync(Url("fiscal", foreign))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// Revisão de segurança da ITG-06 (M1 e B2): a liberação recusada com motivo livre (telefone e e-mail de quem analisou) e o perfil da empresa com
    /// telefone e e-mail; o PDF não leva nenhum dos dois, usa o texto fixo da recusa, e os metadados (autor e título) não trazem quem baixou.
    /// </summary>
    [Fact]
    public async Task Motivo_livre_da_recusa_e_contato_da_empresa_nao_vao_ao_PDF()
    {
        const string reasonPhone = "98765-4321";
        const string reasonEmail = "analista.plataforma@bemaqui.com.br";
        const string companyPhone = "11955554444";
        const string companyEmail = "contato@empresa-roteiro.com.br";
        var space = await SpaceAsync();
        var (owner, _) = await ActorAsync(space, owner: true);
        var account = await AccountAsync(space);
        await using (var scope = await ScopeAsync(space))
        {
            var identity = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var profile = await identity.CompanyProfiles.FirstOrDefaultAsync();
            if (profile is null)
            {
                profile = new CompanyProfile { LegalName = "Empresa do Roteiro Ltda" };
                identity.CompanyProfiles.Add(profile);
            }

            profile.Phone = companyPhone;
            profile.Email = companyEmail;
            await identity.SaveChangesAsync();
        }

        await using (var scope = tenancy.Factory.Services.CreateAsyncScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            var request = new ProductionReleaseRequest { TenantId = space.Tenant.Id, Kind = ProductionReleaseKinds.Bank, RequestedAt = DateTimeOffset.UtcNow.AddHours(-2) };
            request.Refuse(DateTimeOffset.UtcNow.AddHours(-1), Guid.NewGuid(), "Fale com a analista no (11) " + reasonPhone + " ou em " + reasonEmail + ".");
            catalog.ProductionReleaseRequests.Add(request);
            await catalog.SaveChangesAsync();
        }

        (await owner.GetStringAsync("/api/v1/settings/integrations/overview")).Should().Contain(reasonEmail, "a Central continua mostrando o motivo da recusa");

        var response = await owner.GetAsync(Url("inter", account));
        var text = await PdfTextAsync(response);
        text.Should().Contain("RecusadapeloBemAqui:vejaomotivonaCentral.");
        text.Should().NotContain(reasonPhone).And.NotContain("98765").And.NotContain(reasonEmail).And.NotContain("analista.plataforma");
        text.Should().NotContain(companyPhone).And.NotContain("95555").And.NotContain(companyEmail).And.NotContain("contato@");

        using var document = PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());
        foreach (var meta in new[] { document.Information.Author, document.Information.Title })
        {
            (meta ?? string.Empty).Should().NotContain("Usuário de teste").And.NotContain("@teste.com").And.NotContain(companyEmail);
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
