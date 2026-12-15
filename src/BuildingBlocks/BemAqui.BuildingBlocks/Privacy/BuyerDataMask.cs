using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.Privacy;

/// <summary>
/// Máscara do dado do comprador de canal (MKT-00o CA 3, ADR 0037 adendo S-7): quem não tem <see cref="Permission"/> recebe da <b>API</b> (nunca só da tela) o
/// nome reduzido, o documento com os 2 últimos dígitos ("•••.•••.•••-12"), o CEP parcial e nada de logradouro, número, complemento e bairro; cidade e UF ficam.
/// Vale só para o terceiro criado pelo módulo de canais (origem <c>marketplace</c>); o terceiro comum continua como sempre. Fonte única para Terceiros, Vendas
/// e Canais de venda, que não se referenciam.
/// </summary>
public static class BuyerDataMask
{
    /// <summary>Módulo e ação que abrem o dado completo (seed: só no Proprietário, sem seed patch; D-12).</summary>
    public const string Module = "marketplaces";

    public const string ViewAction = "view_buyer_data";

    /// <summary>Ação da expedição (U-3): destinatário e endereço de entrega completos, documento ainda mascarado.</summary>
    public const string ShipAction = "ship";

    public const string Permission = Module + "." + ViewAction;

    /// <summary>Origem do terceiro criado pelo módulo de canais (o mesmo valor de <c>ChannelBuyerLabels.Origin</c>).</summary>
    public const string Origin = "marketplace";

    /// <summary>Texto do dado mascarado na tela (sem botão de revelar).</summary>
    public const string ProtectedText = "Dado protegido. Peça acesso a quem administra o grupo Proprietário";

    private const char Dot = '•';

    /// <summary>Nome reduzido: as 2 primeiras letras do primeiro nome e "•••" ("Ma•••"); nulo fica nulo.</summary>
    public static string? Name(string? name)
    {
        var first = (name ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrEmpty(first) ? null : first[..Math.Min(2, first.Length)] + new string(Dot, 3);
    }

    /// <summary>Documento com só os 2 últimos dígitos: CPF "•••.•••.•••-12", CNPJ "••.•••.•••/••••-12"; nulo ou vazio fica nulo.</summary>
    public static string? Document(string? document)
    {
        if (document is not null && document.Contains(Dot, StringComparison.Ordinal))
        {
            return document; // já mascarado (o resumo do contrato de terceiros mascara antes)
        }

        var digits = BrazilianDocuments.Normalize(document);
        if (digits.Length < 2)
        {
            return null;
        }

        var last = digits[^2..];
        return digits.Length > 11 ? "••.•••.•••/••••-" + last : "•••.•••.•••-" + last;
    }

    /// <summary>CEP parcial: os 5 primeiros dígitos ("01310-•••"), que só dizem a região.</summary>
    public static string? Zip(string? zip)
    {
        var digits = new string((zip ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        return digits.Length < 5 ? null : digits[..5] + "-" + new string(Dot, 3);
    }
}
