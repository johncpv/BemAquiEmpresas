using BemAqui.BuildingBlocks.Identity;
using BemAqui.DemoScripts;
using BemAqui.DemoScripts.Retail;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.Shopfloor;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// 22/12: a lista de supervisores do caixa das demos de varejo (a mesma regra do <c>PosPinService.SupervisorsAsync</c>: PIN do caixa e alguma ação de
/// supervisor). Sem supervisor, o encerramento do turno de outro operador (PDV-18) e o descarte da venda (PDV-19) paravam em "Nenhum supervisor desta loja
/// tem PIN do caixa".
/// </summary>
internal static class DemoSupervisors
{
    /// <summary>Quem a lista mostra (e-mail e ações), e se o PIN e o código sem internet de cada um são os da demonstração.</summary>
    public static async Task<IReadOnlyDictionary<string, (IReadOnlyList<string> Actions, bool Pin, bool OfflineCode)>> ListAsync(
        WebApplicationFactory<Program> motor, Guid tenantId, IDemoScript script)
    {
        await using var scope = motor.Services.CreateAsyncScope();
        var engine = scope.ServiceProvider.GetRequiredService<DemoEngine>();
        var tenant = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId);
        return await engine.InFrameAsync(tenant, DemoEngine.StartOf(engine.Today()), async services =>
        {
            var users = await services.GetRequiredService<DemoUsers>().MapAsync(script.Users.Select(u => u.Email.ToLowerInvariant()));
            var db = services.GetRequiredService<IIdentityDb>();
            var permissions = services.GetRequiredService<IPermissionService>();
            var hasher = new PasswordHasher<BemAqui.Identity.Domain.User>();
            var probe = BemAqui.Identity.Domain.User.Invite("ninguem@exemplo.com");
            var list = new Dictionary<string, (IReadOnlyList<string>, bool, bool)>(StringComparer.Ordinal);
            foreach (var (email, id) in users)
            {
                var pin = await db.PosPins.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == id);
                var actions = PinProfile.SupervisorActions(await permissions.GetAsync(id));
                if (pin is null || actions.Count == 0)
                {
                    continue;
                }

                list[email] = (actions, hasher.VerifyHashedPassword(probe, pin.PinHash, RetailDemo.SupervisorPin) != PasswordVerificationResult.Failed,
                    pin.OfflineCodeHash is { } code && hasher.VerifyHashedPassword(probe, code, RetailDemo.SupervisorOfflineCode) != PasswordVerificationResult.Failed);
            }

            return (IReadOnlyDictionary<string, (IReadOnlyList<string>, bool, bool)>)list;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Só o gerente aparece, com o PIN de supervisor e o código sem internet, e aprova o desconto e o cancelamento de venda (o encerramento de turno e o descarte
    /// pedem o mesmo <c>pos.cancel_sale</c>). O Proprietário não tem PIN do caixa (PP-11) e o operador entra com o PIN dele, que não é o de supervisor.
    /// </summary>
    public static async Task ShouldBeOnlyTheManagerAsync(WebApplicationFactory<Program> motor, Guid tenantId, IDemoScript script, string manager)
    {
        var list = await ListAsync(motor, tenantId, script);
        list.Keys.Should().Equal([manager], "o gerente é o supervisor do caixa da demonstração; o Proprietário não tem PIN do caixa");
        var (actions, pin, offlineCode) = list[manager];
        actions.Should().Contain(["pos.discount", "pos.cancel_sale"]);
        pin.Should().BeTrue("o PIN de supervisor é o RetailDemo.SupervisorPin");
        offlineCode.Should().BeTrue("o código sem internet é o RetailDemo.SupervisorOfflineCode");
        RetailDemo.SupervisorPin.Should().NotBe(RetailDemo.OperatorPin).And.NotBe(RetailDemo.SupervisorOfflineCode);
    }
}
