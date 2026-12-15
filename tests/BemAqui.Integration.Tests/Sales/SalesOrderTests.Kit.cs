using System.Net;
using System.Net.Http.Json;
using BemAqui.Host.Persistence;
using BemAqui.Inventory.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// CAT-09 (revisão de segurança): o pedido com kit reserva os componentes, a composição não muda com reserva ativa (M3, 409), a venda do pedido consome
/// a reserva dos componentes e a reserva de documento recusa o item do kit (M2).
/// </summary>
public sealed partial class SalesOrderTests
{
    private static async Task<HttpResponseMessage> KitAsync(HttpClient owner, Guid product, params (Guid Item, decimal Quantity)[] components)
    {
        var version = (await Ok(await owner.GetAsync($"/api/v1/catalog/products/{product}/kit"))).GetProperty("version").GetUInt32();
        return await owner.PutAsJsonAsync($"/api/v1/catalog/products/{product}/kit",
            new { isKit = true, components = components.Select(c => new { itemId = c.Item, quantity = c.Quantity }), version });
    }

    [Fact]
    public async Task Kit_no_pedido_reserva_componentes_trava_a_composicao_e_a_venda_consome_a_reserva()
    {
        var s = await SetupAsync();
        var (_, motor) = await ProductAsync(s.Location, 10);
        var (_, controle) = await ProductAsync(s.Location, 6);
        var (kit, kitItem) = await ProductAsync(s.Location, 0, price: 500m);
        (await KitAsync(s.Owner, kit, (motor, 1m), (controle, 2m))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Confirmar 2 kits reserva 2 motores e 4 controles; a linha mostra os 2 kits cobertos.
        var open = await Ok(await ConfirmAsync(s.Owner, await DraftAsync(s, kit, 2)));
        open.GetProperty("lines")[0].GetProperty("reserved").GetDecimal().Should().Be(2m);
        (await ReservedAsync(motor, s.Location)).Should().Be(2m);
        (await ReservedAsync(controle, s.Location)).Should().Be(4m);
        (await ReservedAsync(kitItem, s.Location)).Should().Be(0m, "o kit não tem reserva própria");

        // M3: com reserva ativa, a composição não muda.
        var locked = await Ok(await KitAsync(s.Owner, kit, (motor, 2m)), HttpStatusCode.Conflict);
        locked.GetProperty("code").GetString().Should().Be("kit_has_open_orders");
        locked.GetProperty("detail").GetString().Should().StartWith("Há pedidos abertos com este kit;");

        // M2: a reserva de documento não aceita o item do kit (só o pedido explode).
        await using (var scope = await fixture.ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var direct = () => scope.ServiceProvider.GetRequiredService<ISalesReservations>()
                .ReserveAsync(new SourceReservationRequest("Teste", Guid.NewGuid(), s.Location, [new SourceReservationLine(kitItem, 1m)], null, "Teste"));
            await direct.Should().ThrowAsync<ArgumentException>().WithMessage("Kit não tem estoque próprio*");
        }

        // Pago, a venda baixa os componentes consumindo a reserva do pedido; sem reserva ativa, a composição volta a mudar.
        var paid = await Ok(await s.Owner.SendAsync(Post($"{Orders}/{Id(open)}/payments", new { paymentMethodId = s.Cash, version = Version(open), amountReceived = 1000m })));
        paid.GetProperty("status").GetString().Should().Be("Paid");
        await DrainAsync();
        (await OnHandAsync(motor, s.Location)).Should().Be(8m);
        (await OnHandAsync(controle, s.Location)).Should().Be(2m);
        (await ReservedAsync(motor, s.Location)).Should().Be(0m);
        (await ReservedAsync(controle, s.Location)).Should().Be(0m);
        (await fixture.QueryAsync(db => db.Reservations.IgnoreQueryFilters().AsNoTracking().Where(r => r.SourceId == Id(open)).Select(r => r.Status).Distinct().ToListAsync()))
            .Should().Equal(ReservationState.Consumed);
        (await KitAsync(s.Owner, kit, (motor, 2m))).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
