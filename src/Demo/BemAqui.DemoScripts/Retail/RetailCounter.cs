using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Identity.Application.Shopfloor;
using BemAqui.Pos.Application;

namespace BemAqui.DemoScripts.Retail;

/// <summary>Um produto como o caixa o vende: o produto do catálogo, o preço da tabela da loja e a versão dela.</summary>
internal sealed record RetailCatalogItem(Guid ProductId, long PriceCents, long Version);

/// <summary>O catálogo que desceu para o caixa: produtos pela descrição de venda e as formas de pagamento pelo tipo (Cash, Pix, Debit, Credit...).</summary>
internal sealed record RetailCatalog(IReadOnlyDictionary<string, RetailCatalogItem> Items, IReadOnlyDictionary<string, (Guid Id, string Name)> Methods);

/// <summary>
/// Peças comuns do balcão do varejo (supermercado, oficina, loja e lanchonete): o relógio do caixa em minutos do dia, o catálogo do aparelho e as taxas da
/// maquininha. Fica ao lado do <see cref="RetailTill"/>, que sela e sobe os eventos.
/// </summary>
internal static class RetailCounter
{
    /// <summary>Host da entrada por PIN no caixa das demonstrações.</summary>
    public const string DemoHost = "app.demo.localhost";

    /// <summary>
    /// O supervisor do caixa da demonstração (PDV-04, PDV-18, PDV-19): o gerente cria o PIN de supervisor e o código sem internet, como em Meu perfil →
    /// Segurança. A lista de supervisores do caixa mostra quem tem PIN do caixa e alguma ação de supervisor; sem isso, o encerramento do turno de outro
    /// operador e o descarte da venda paravam em "Nenhum supervisor desta loja tem PIN do caixa".
    /// </summary>
    public static async Task SupervisorAsync(PosPinService pins, PosOfflineAccessService offline, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pins);
        ArgumentNullException.ThrowIfNull(offline);
        var pin = await pins.SetMineAsync(userId, true, new SetPosPinInput(RetailDemo.SupervisorPin, RetailDemo.SupervisorPin), ct);
        if (pin.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro do varejo: falha no PIN do supervisor: [{pin.Error!.Code}] {pin.Error.Message}");
        }

        var code = await offline.SetMineAsync(userId, true, new SetOfflineCodeInput(RetailDemo.SupervisorOfflineCode, RetailDemo.SupervisorOfflineCode), ct);
        if (code.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro do varejo: falha no código sem internet do supervisor: [{code.Error!.Code}] {code.Error.Message}");
        }
    }

    /// <summary>Instante do dia (hora de São Paulo, em minutos desde a meia-noite) em UTC.</summary>
    public static DateTimeOffset AtMinute(DateOnly date, int minute, int second = 0) => BusinessTime.StartOfDayUtc(date).AddMinutes(minute).AddSeconds(second);

    /// <summary>Leva o relógio do roteiro até logo depois do evento (o relógio só anda para a frente).</summary>
    public static void AdvanceTo(DemoDay day, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(day);
        var local = BusinessTime.ToBusiness(at.AddMinutes(1));
        day.At(local.Hour, local.Minute);
    }

    /// <summary>O catálogo do caixa como o aparelho o recebe (só os produtos com preço na tabela da loja).</summary>
    public static async Task<RetailCatalog> CatalogAsync(PosCatalogSyncService sync, TillState till, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(till);
        var result = await sync.SnapshotAsync(till.Identity, ct);
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro do varejo: falha no catálogo do caixa {till.RegisterNumber:00}: [{result.Error!.Code}] {result.Error.Message}");
        }

        var snapshot = result.Value;
        var items = new Dictionary<string, RetailCatalogItem>(StringComparer.Ordinal);
        foreach (var item in snapshot.Items.Where(i => i.PriceCents is not null))
        {
            items[item.Description] = new RetailCatalogItem(item.ProductId, item.PriceCents!.Value, item.PriceListVersion ?? 0);
        }

        var methods = snapshot.PaymentMethods.GroupBy(m => m.Type.ToString()).ToDictionary(g => g.Key, g => (g.First().Id, g.First().Name), StringComparer.Ordinal);
        return new RetailCatalog(items, methods);
    }

    /// <summary>Taxas da maquininha (a adquirente real fica fora da demonstração): débito D+1, crédito à vista D+30, parcelado D+30, vigentes desde <paramref name="from"/>.</summary>
    public static async Task AddAcquirerFeesAsync(PaymentMethodService methods, DateOnly from, CancellationToken ct, decimal debit = 1.39m, decimal credit = 2.49m, decimal installments = 3.99m)
    {
        ArgumentNullException.ThrowIfNull(methods);
        var all = (await methods.ListAsync(true, new PageRequest(1, PageRequest.MaxPageSize), ct)).Items;
        foreach (var method in all)
        {
            var fee = method.Type switch
            {
                PaymentMethodType.Debit => (debit, 1),
                PaymentMethodType.Credit => (credit, 30),
                PaymentMethodType.CreditInstallments => (installments, 30),
                _ => (0m, 0),
            };
            if (fee.Item1 <= 0)
            {
                continue;
            }

            var added = await methods.AddFeeAsync(method.Id, new AcquirerFeeInput(CardBrand.Any, method.Type == PaymentMethodType.CreditInstallments ? 2 : 1, fee.Item1, fee.Item2, from), ct);
            if (added.IsFailure)
            {
                throw new InvalidOperationException($"Roteiro do varejo: falha na taxa de {method.Name}: [{added.Error!.Code}] {added.Error.Message}");
            }
        }
    }
}
