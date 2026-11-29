using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Variação de um mês (dia 1), em %.</summary>
public sealed record IndexMonth(DateOnly Month, decimal Pct);

/// <summary>
/// Fonte das variações mensais dos índices (REC-01d CA 1). A implementação real chama a API pública do Banco Central (SGS) com allowlist, tempo limite e
/// cache, sem dado do tenant na requisição; nos testes, um fake. Falha, tempo esgotado ou resposta inválida devolvem nulo: nada é bloqueado (a proposta fica
/// "índice a informar").
/// </summary>
public interface IIndexProvider
{
    Task<IReadOnlyList<IndexMonth>?> MonthlyAsync(AdjustmentIndex index, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}

/// <summary>A API de séries do Banco Central (SGS): URL fixa, caminho montado só com o código da série e as datas, e a leitura do JSON.</summary>
public static class BcbSgs
{
    /// <summary>Único destino permitido (allowlist): HTTPS, host fixo do BCB.</summary>
    public static readonly Uri BaseUrl = new("https://api.bcb.gov.br/", UriKind.Absolute);

    public static bool Allowed(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && string.Equals(uri.Host, BaseUrl.Host, StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort;
    }

    /// <summary>Caminho relativo da série (variação mensal) entre dois meses: só números e datas, nada do tenant.</summary>
    public static string PathFor(int series, DateOnly from, DateOnly to) =>
        string.Create(CultureInfo.InvariantCulture,
            $"dados/serie/bcdata.sgs.{series}/dados?formato=json&dataInicial={from:dd'/'MM'/'yyyy}&dataFinal={new DateOnly(to.Year, to.Month, DateTime.DaysInMonth(to.Year, to.Month)):dd'/'MM'/'yyyy}");

    /// <summary>Variação mensal aceita: ±20% (nenhum mês do IPCA ou do IGP-M chegou perto desde o Real); fora disso, a resposta inteira é descartada.</summary>
    public const decimal MaxMonthlyPct = 20m;

    /// <summary>Só sinal na frente e ponto decimal, em cultura invariante: nada de milhar, expoente, espaço ou símbolo de moeda.</summary>
    private const NumberStyles ValueStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    /// <summary>
    /// Lê <c>[{"data":"01/01/2026","valor":"0.16"}]</c>. Resposta fora do formato, valor absurdo (fora de ±20% ao mês) ou o mesmo mês com valores diferentes
    /// = nulo, para o cálculo não usar dado errado.
    /// </summary>
    public static IReadOnlyList<IndexMonth>? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var months = new Dictionary<DateOnly, decimal>();
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("data", out var date) || !row.TryGetProperty("valor", out var value)
                    || !DateOnly.TryParseExact(date.GetString(), "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    || !decimal.TryParse(value.ValueKind == JsonValueKind.Number ? value.GetRawText() : value.GetString(), ValueStyles, CultureInfo.InvariantCulture, out var pct)
                    || pct < -MaxMonthlyPct || pct > MaxMonthlyPct)
                {
                    return null;
                }

                var month = new DateOnly(day.Year, day.Month, 1);
                pct = Math.Round(pct, 6, MidpointRounding.AwayFromZero);
                if (months.TryGetValue(month, out var seen) && seen != pct)
                {
                    // O mesmo mês com dois valores: não dá para saber qual vale. Falha segura (a proposta fica "índice a informar").
                    return null;
                }

                months[month] = pct;
            }

            return [.. months.OrderBy(m => m.Key).Select(m => new IndexMonth(m.Key, m.Value))];
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// Variações guardadas em <c>commercial.index_values</c> (REC-01d CA 1): busca no provedor só os meses que faltam e grava como <c>Bcb</c>; dois jobs ao mesmo
/// tempo param no índice único (o segundo só relê).
/// </summary>
public sealed class IndexValueStore(ICommercialDb db, IIndexProvider provider, TimeProvider clock)
{
    /// <summary>Os meses de <paramref name="from"/> a <paramref name="to"/> que existem (guardados ou buscados agora), por mês.</summary>
    public async Task<IReadOnlyDictionary<DateOnly, decimal>> MonthsAsync(AdjustmentIndex index, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var stored = await LoadAsync(index, from, to, cancellationToken);
        var expected = Months(from, to);
        if (expected.All(stored.ContainsKey))
        {
            return stored;
        }

        var fetched = await provider.MonthlyAsync(index, from, to, cancellationToken);
        var missing = (fetched ?? []).Where(m => m.Month >= from && m.Month <= to && !stored.ContainsKey(m.Month)).GroupBy(m => m.Month).Select(g => g.First()).ToList();
        if (missing.Count == 0)
        {
            return stored;
        }

        var now = clock.GetUtcNow();
        db.IndexValues.AddRange(missing.Select(m => new IndexValue { Index = index, ReferenceMonth = m.Month, MonthlyPct = m.Pct, Source = IndexValueSource.Bcb, FetchedAt = now }));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Outro job gravou primeiro: relê o que ficou.
            foreach (var entry in db.ChangeTracker.Entries<IndexValue>().Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }

        return await LoadAsync(index, from, to, cancellationToken);
    }

    /// <summary>Acumulado dos 12 meses (Π(1 + mês) − 1), sem a cláusula; faltando mês, nulo.</summary>
    public async Task<decimal?> AccumulatedAsync(AdjustmentIndex index, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var months = await MonthsAsync(index, from, to, cancellationToken);
        var expected = Months(from, to);
        return expected.All(months.ContainsKey) ? AdjustmentRules.Accumulated(expected.Select(m => months[m]).ToList()) : null;
    }

    private async Task<Dictionary<DateOnly, decimal>> LoadAsync(AdjustmentIndex index, DateOnly from, DateOnly to, CancellationToken ct) =>
        await db.IndexValues.AsNoTracking().Where(v => v.Index == index && v.ReferenceMonth >= from && v.ReferenceMonth <= to)
            .ToDictionaryAsync(v => v.ReferenceMonth, v => v.MonthlyPct, ct);

    private static List<DateOnly> Months(DateOnly from, DateOnly to)
    {
        var list = new List<DateOnly>();
        for (var m = AdjustmentRules.MonthOf(from); m <= to; m = m.AddMonths(1))
        {
            list.Add(m);
        }

        return list;
    }
}
