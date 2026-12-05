using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Situação da conta do canal (fluxos §1.1). Na tela: Conectada, "Acesso vencido" (a ação é "Reautorizar"), Pausada (só por pessoa) e Desconectada.
/// Gravada como texto; "Canal não liberado" <b>não</b> é situação: é a marca de quando o módulo do canal está desligado, e a situação gravada não muda.
/// </summary>
public enum ChannelAccountStatus
{
    Connected,
    AccessExpired,
    Paused,
    Disconnected,
}

/// <summary>
/// Conta do canal (<c>marketplaces.channel_accounts</c>, modelo §2.1): a conta de vendedor que a empresa já tem num marketplace. Só as transições dos
/// fluxos §1.1 são possíveis: <c>Connected</c> ↔ <c>Paused</c>, <c>Connected</c> → <c>AccessExpired</c> (a única automática), <c>AccessExpired</c> →
/// <c>Connected</c> e qualquer uma → <c>Disconnected</c>, que é final. A conta <c>Disconnected</c> nunca é apagada (tem pedido e título).
/// As três chaves nascem desligadas e nenhuma rota desta história as liga (MKT-00g1 e MKT-00h).
/// </summary>
[DocumentName("Conta do canal")]
public sealed class ChannelAccount : Entity, IAuditable, IConcurrencyVersioned
{
    public const string SellerIndex = "ux_channel_accounts_seller";

    /// <summary>Código do canal, em minúsculas: texto conferido no domínio, sem <c>CHECK</c> fechado (A-10).</summary>
    public string Channel { get; private set; } = string.Empty;

    /// <summary>Id do vendedor no canal.</summary>
    public string SellerId { get; private set; } = string.Empty;

    /// <summary>
    /// Apelido do vendedor no canal. É a identidade da conta de venda da própria empresa, sem ligação com um titular cadastrado no ERP (cliente, funcionário,
    /// usuário): por isso não leva <c>[PersonalData]</c>, que exigiria provedor de titular e expurgo. O dado pessoal de verdade (o comprador) entra com as
    /// histórias de pedido, com o provedor LGPD delas.
    /// </summary>
    public string Nickname { get; private set; } = string.Empty;

    /// <summary>Apelido dado no ERP (nulo: a tela usa o apelido do canal).</summary>
    public string? Label { get; private set; }

    public ChannelAccountStatus Status { get; private set; } = ChannelAccountStatus.Connected;

    public string? StatusReason { get; private set; }

    /// <summary>As três chaves da conta (U-1), todas desligadas ao conectar; cada uma com quando e quem.</summary>
    public bool ImportOrdersEnabled { get; private set; }

    public DateTimeOffset? ImportOrdersEnabledAt { get; private set; }

    public Guid? ImportOrdersEnabledBy { get; private set; }

    public bool PublishStockEnabled { get; private set; }

    public DateTimeOffset? PublishStockEnabledAt { get; private set; }

    public Guid? PublishStockEnabledBy { get; private set; }

    public bool PublishPriceEnabled { get; private set; }

    public DateTimeOffset? PublishPriceEnabledAt { get; private set; }

    public Guid? PublishPriceEnabledBy { get; private set; }

    /// <summary>Loja (do PDV) e local de estoque da conta; só ids, sem chave para outro módulo (ADR 0006).</summary>
    public Guid? StoreId { get; private set; }

    public Guid? StockLocationId { get; private set; }

    public DateTimeOffset ConnectedAt { get; private set; }

    public Guid? ConnectedBy { get; private set; }

    public DateTimeOffset? PausedAt { get; private set; }

    /// <summary>Quem pausou: pausa de pessoa tem <c>PausedBy</c>.</summary>
    public Guid? PausedBy { get; private set; }

    public DateTimeOffset? DisconnectedAt { get; private set; }

    public Guid? DisconnectedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Ambiente em que a conta nasceu (S-6): cópia do banco em outro ambiente não usa o token (MKT-00b2 pausa). Nulo nas contas anteriores à MKT-00b1.</summary>
    public string? OriginEnvironment { get; private set; }

    public uint Version { get; set; }

    /// <summary>Nome na lista: "{Canal} — {apelido}" é montado pela tela; aqui o apelido que vale (o do ERP, senão o do canal).</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Label) ? Nickname : Label;

    /// <summary>Conta nova, já conectada (a autorização da MKT-00b1 chama; aqui os valores do canal são conferidos como entrada não confiável).</summary>
    public static Result<ChannelAccount> Connect(string channel, string sellerId, string nickname, Guid? connectedBy, DateTimeOffset at, string? originEnvironment = null, Guid? id = null)
    {
        if (!ChannelValues.IsChannelCode(channel))
        {
            return Error.Validation(Error.Codes.Validation, "Canal inválido.");
        }

        if (!ChannelValues.IsExternalId(sellerId) || !ChannelValues.IsNickname(nickname))
        {
            return Error.Validation("connector_value_invalid", "O canal devolveu dados da conta fora do esperado. Tente de novo; se continuar, veja a Saúde da integração.");
        }

        // O id pode vir pronto: a autorização reserva o vendedor no índice do catálogo com o id da conta antes de gravá-la no tenant.
        return new ChannelAccount
        {
            Id = id is { } fixedId && fixedId != Guid.Empty ? fixedId : Guid.CreateVersion7(),
            Channel = channel,
            SellerId = sellerId,
            Nickname = nickname,
            ConnectedAt = at,
            ConnectedBy = connectedBy,
            CreatedAt = at,
            OriginEnvironment = originEnvironment is { Length: > 0 and <= OriginEnvironmentMax } ? originEnvironment : null,
        };
    }

    public const int OriginEnvironmentMax = 64;

    /// <summary>
    /// "Liberar vendedor" da plataforma (MKT-00b1 CA 19): a conta vai a <c>Disconnected</c> sem pessoa da empresa (quem liberou está na auditoria do catálogo).
    /// Conta já desconectada não muda.
    /// </summary>
    public bool ReleaseByPlatform(DateTimeOffset at)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return false;
        }

        Status = ChannelAccountStatus.Disconnected;
        StatusReason = "Liberada pela plataforma do BemAqui.";
        DisconnectedAt = at;
        DisconnectedBy = null;
        return true;
    }

    /// <summary>"Pausar": só de <c>Connected</c>, por pessoa. A pausa guarda quem e quando.</summary>
    public Result Pause(Guid by, DateTimeOffset at)
    {
        if (Status != ChannelAccountStatus.Connected)
        {
            return Refuse("Só uma conta conectada pode ser pausada.");
        }

        Status = ChannelAccountStatus.Paused;
        StatusReason = null;
        PausedAt = at;
        PausedBy = by;
        return Result.Success();
    }

    /// <summary>"Retomar": só de <c>Paused</c>. Conta pausada pela proteção de cópia de ambiente (MKT-00b2) sai por "Reautorizar", não por aqui.</summary>
    public Result Resume()
    {
        if (Status != ChannelAccountStatus.Paused)
        {
            return Refuse("Só uma conta pausada pode ser retomada.");
        }

        Status = ChannelAccountStatus.Connected;
        StatusReason = null;
        PausedAt = null;
        PausedBy = null;
        return Result.Success();
    }

    /// <summary>A única transição automática: o acesso não renova mais. Nunca por erro do aplicativo, nunca por módulo desligado.</summary>
    public Result MarkAccessExpired(string? reason)
    {
        if (Status != ChannelAccountStatus.Connected)
        {
            return Refuse("Só uma conta conectada pode ficar com o acesso vencido.");
        }

        var clean = string.IsNullOrWhiteSpace(reason) ? null : reason;
        if (clean is not null && (clean.Length > ChannelValues.StatusReasonMax || !ChannelValues.IsSafeMessage(clean)))
        {
            return Error.Validation(Error.Codes.Validation, "O motivo do acesso vencido está fora da forma esperada.");
        }

        Status = ChannelAccountStatus.AccessExpired;
        StatusReason = clean;
        return Result.Success();
    }

    /// <summary>"Reautorizar" com o mesmo vendedor: de <c>AccessExpired</c> a <c>Connected</c>.</summary>
    public Result Reauthorize()
    {
        if (Status != ChannelAccountStatus.AccessExpired)
        {
            return Refuse("Só uma conta com o acesso vencido pode ser reautorizada.");
        }

        Status = ChannelAccountStatus.Connected;
        StatusReason = null;
        return Result.Success();
    }

    /// <summary>"Desconectar": de qualquer situação; final. Conectar de novo cria conta nova.</summary>
    public Result Disconnect(Guid by, DateTimeOffset at)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("A conta já está desconectada.");
        }

        Status = ChannelAccountStatus.Disconnected;
        StatusReason = null;
        DisconnectedAt = at;
        DisconnectedBy = by;
        return Result.Success();
    }

    /// <summary>Parâmetros desta história: apelido no ERP (vazio volta ao apelido do canal), loja e local de estoque. Conta desconectada não muda.</summary>
    public Result SetParameters(string? label, Guid? storeId, Guid? stockLocationId)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("Conta desconectada não tem parâmetros para editar.");
        }

        var clean = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        if (clean is not null && !ChannelValues.IsLabel(clean))
        {
            return Error.Validation(Error.Codes.Validation, "O apelido deve ter até 80 caracteres e não pode ter quebra de linha.",
                new Dictionary<string, string[]> { ["label"] = ["O apelido deve ter até 80 caracteres e não pode ter quebra de linha."] });
        }

        Label = clean;
        StoreId = storeId;
        StockLocationId = stockLocationId;
        return Result.Success();
    }


    private Result Refuse(string message) => Error.Conflict("invalid_status_transition", message + " Situação atual: " + Status + ".");
}
