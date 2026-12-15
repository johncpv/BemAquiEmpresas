using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Platform.Application.Auth;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>
/// Uma linha da tela "Origens confiáveis" (MKT-00c3), por canal com conector: a lista gravada, como chegou, quando, a situação da recepção e a Saúde do dia
/// (recusados por origem fora da lista e recusados com a recepção desligada, neste processo).
/// </summary>
public sealed record NoticeSourceRow(
    string Channel,
    string ChannelName,
    IReadOnlyList<string> Entries,
    string? Method,
    DateTimeOffset? UpdatedAt,
    uint Version,
    string Reception,
    int RefusedToday,
    DateTimeOffset? LastRefusedAt,
    int BlockedToday,
    bool CanSync,
    string? OfficialUrl);

/// <summary>
/// A prévia do que muda (MKT-00c3): a lista nova normalizada, o que entra, o que sai, quantas ficam e as entradas recusadas. Vinda do "Sincronizar", traz o
/// selo da lista lida (<c>SyncToken</c>): o "Salvar lista" só registra "sincronizada" quando a lista salva é a mesma do selo.
/// </summary>
public sealed record NoticeSourcePreview(
    string Channel,
    string Method,
    IReadOnlyList<string> Entries,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed,
    int Kept,
    IReadOnlyList<NoticeSourceProblem> Problems,
    bool TooMany,
    int MaxEntries,
    string? SyncToken);

/// <summary>"Salvar lista": o texto (colado ou trazido pelo "Sincronizar"), o selo do "Sincronizar" (se veio dele), o código do 2FA e a versão lida (0 para canal sem lista).</summary>
public sealed record NoticeSourceInput(string? Text, string? SyncToken, string? TotpCode, uint Version);

/// <summary>Resultado da leitura da página oficial: o texto, ou a recusa (código HTTP) ou a falha (rede, tempo, tamanho).</summary>
public sealed record NoticeSourceFetch(string? Text, int? RefusedStatus, bool Failed)
{
    public static NoticeSourceFetch Ok(string text) => new(text, null, false);

    public static NoticeSourceFetch Refused(int status) => new(null, status, false);

    public static NoticeSourceFetch Failure { get; } = new(null, null, true);
}

/// <summary>Lê a página oficial do canal (endereço fixo no conector, nunca da requisição), com tempo e tamanho limitados. Implementada na infraestrutura.</summary>
public interface INoticeSourceFetcher
{
    Task<NoticeSourceFetch> FetchAsync(Uri url, CancellationToken cancellationToken = default);
}

/// <summary>
/// Plataforma → Canais de venda → Origens confiáveis (MKT-00c3): a lista de IPs de onde vêm os avisos de cada canal. Só o operador da plataforma (sessão do super
/// admin) vê e edita; salvar pede o 2FA no ato, é auditado no catálogo (o que entrou e o que saiu) e invalida a leitura em memória. "Sincronizar" lê a página
/// oficial do canal e devolve só a prévia: nada é gravado sem a confirmação do operador.
/// </summary>
public sealed class NoticeSourceAdminService(
    IMarketplaceCatalogDb db,
    PlatformAuthService auth,
    IMarketplaceChannelInfo channels,
    INoticeSourceFetcher fetcher,
    MarketplaceNoticeSourceCache cache,
    MarketplaceNoticeSourcePolicy policy,
    MarketplaceNoticeMonitor monitor,
    NoticeSourceSyncGuard syncGuard,
    TimeProvider clock)
{
    public const string SaveAction = "marketplace_notice_sources.save";

    /// <summary>Índice único do canal: duas gravações da primeira lista ao mesmo tempo.</summary>
    public const string ChannelIndex = "ix_marketplace_notice_sources_channel";

    public static Error NotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Canal não encontrado.");

    public async Task<IReadOnlyList<NoticeSourceRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.MarketplaceNoticeSources.AsNoTracking().ToListAsync(cancellationToken);
        var byChannel = rows.ToDictionary(r => r.Channel, StringComparer.Ordinal);
        var result = new List<NoticeSourceRow>();
        foreach (var channel in channels.Channels.Union(byChannel.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            result.Add(await RowAsync(channel, byChannel.GetValueOrDefault(channel), cancellationToken));
        }

        return result;
    }

    private async Task<NoticeSourceRow> RowAsync(string channel, MarketplaceNoticeSourceList? list, CancellationToken cancellationToken)
    {
        var refused = monitor.Today(channel, NoticeDiscardReasons.SourceNotAllowed);
        var blocked = monitor.Today(channel, NoticeDiscardReasons.SourcesMissing);
        var url = channels.NoticeSourcesUrl(channel);
        return new NoticeSourceRow(channel, channels.NameOf(channel), list?.Entries ?? [], list?.Method, list?.UpdatedAt, list?.Version ?? 0,
            await policy.StateAsync(channel, cancellationToken), refused.Count, refused.LastAt, blocked.Count, url is not null, url?.ToString());
    }

    /// <summary>A prévia da lista colada: normaliza, recusa o inválido e mostra o que entra e o que sai. Não grava nada nem pede 2FA.</summary>
    public async Task<Result<NoticeSourcePreview>> PreviewAsync(string channel, string? text, CancellationToken cancellationToken = default)
    {
        if (!Known(channel))
        {
            return NotFound;
        }

        return await PreviewOfAsync(channel, NoticeSourceRules.ParsePasted(text), MarketplaceNoticeSourceList.Pasted, null, cancellationToken);
    }

    /// <summary>
    /// "Sincronizar": lê a página oficial do canal e devolve a prévia. A página recusar (o Mercado Livre responde 403 a leitura automática) ou não trazer
    /// endereço nenhum vira mensagem clara com o caminho de colar à mão; nada é gravado.
    /// </summary>
    public async Task<Result<NoticeSourcePreview>> SyncAsync(Guid adminId, string channel, CancellationToken cancellationToken = default)
    {
        if (!Known(channel))
        {
            return NotFound;
        }

        if (channels.NoticeSourcesUrl(channel) is not { } url)
        {
            return Error.Conflict("notice_sources_no_official_list", "Este canal não publica a lista de origens. Cole a lista à mão.");
        }

        if (!syncGuard.TryAcquire(adminId))
        {
            return Error.TooManyRequests("notice_sources_sync_limit", $"Muitas leituras da página oficial: no máximo {NoticeSourceSyncGuard.SyncPerMinute} por minuto. Espere um pouco ou cole a lista à mão.");
        }

        var fetched = await fetcher.FetchAsync(url, cancellationToken);
        if (fetched.RefusedStatus is { } status)
        {
            return Error.Unavailable("notice_sources_sync_refused",
                $"A página oficial do canal recusou a leitura automática (HTTP {status}). Abra a página, copie a lista de IPs e cole aqui.");
        }

        if (fetched.Failed || fetched.Text is null)
        {
            return Error.Unavailable("notice_sources_sync_failed", "Não foi possível ler a página oficial do canal agora. Tente de novo ou cole a lista à mão.");
        }

        if (NoticeSourceRules.ExtractFromPage(fetched.Text) is not { } parsed)
        {
            // A leitura da página passou do tempo (página enorme ou estranha): é falha de leitura, não "página sem endereço".
            return Error.Unavailable("notice_sources_sync_failed", "Não foi possível ler a página oficial do canal agora. Tente de novo ou cole a lista à mão.");
        }

        if (parsed.Entries.Count == 0)
        {
            return Error.Unavailable("notice_sources_sync_empty", "A página oficial não trouxe nenhum endereço reconhecível. Confira a página e cole a lista à mão.");
        }

        return await PreviewOfAsync(channel, parsed, MarketplaceNoticeSourceList.Synced, syncGuard.Seal(channel, parsed.Entries), cancellationToken);
    }

    private async Task<NoticeSourcePreview> PreviewOfAsync(string channel, NoticeSourceParse parsed, string method, string? syncToken, CancellationToken cancellationToken)
    {
        var current = await db.MarketplaceNoticeSources.AsNoTracking().Where(s => s.Channel == channel).Select(s => s.Entries).FirstOrDefaultAsync(cancellationToken) ?? [];
        var (added, removed, kept) = NoticeSourceRules.Diff(current, parsed.Entries);
        return new NoticeSourcePreview(channel, method, parsed.Entries, added, removed, kept, parsed.Problems, parsed.TooMany, MarketplaceNoticeSourceList.MaxEntries, syncToken);
    }

    /// <summary>
    /// "Salvar lista": confere tudo antes do 2FA (erro de digitação não gasta código), recusa lista igual à gravada e grava com a versão lida (outra edição
    /// no meio vira 409). Lista vazia é aceita: a recepção do canal fica desligada. Auditado no catálogo com o que entrou e o que saiu.
    /// </summary>
    public async Task<Result<NoticeSourceRow>> SaveAsync(Guid adminId, string channel, NoticeSourceInput input, string? ip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Known(channel))
        {
            return NotFound;
        }

        var list = await db.MarketplaceNoticeSources.FirstOrDefaultAsync(s => s.Channel == channel, cancellationToken);
        if ((list?.Version ?? 0) != input.Version)
        {
            return Error.Conflict("concurrency_conflict", "A lista mudou desde que você abriu. Recarregue e confira a prévia de novo.");
        }

        var parsed = NoticeSourceRules.ParsePasted(input.Text);

        // "Como chegou" vai para a auditoria: só é "sincronizada" a lista idêntica à que o "Sincronizar" selou; qualquer outra é "colada".
        var method = syncGuard.Matches(channel, parsed.Entries, input.SyncToken) ? MarketplaceNoticeSourceList.Synced : MarketplaceNoticeSourceList.Pasted;
        if (parsed.TooMany)
        {
            return Invalid($"A lista passou do teto de {MarketplaceNoticeSourceList.MaxEntries} entradas. Use faixas (CIDR) para juntar endereços.");
        }

        if (parsed.Problems.Count > 0)
        {
            return Invalid("Confira a lista: " + string.Join("; ", parsed.Problems.Take(5).Select(p => p.Value.Length > 0 ? p.Value + " — " + p.Message : p.Message)));
        }

        var current = list?.Entries ?? [];
        var (added, removed, kept) = NoticeSourceRules.Diff(current, parsed.Entries);
        if (added.Count == 0 && removed.Count == 0 && list is not null)
        {
            return Invalid("A lista é igual à gravada. Nada a salvar.");
        }

        if ((await auth.VerifyStepUpAsync(adminId, input.TotpCode, SaveAction, ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        var now = clock.GetUtcNow();
        var created = list is null;
        list ??= new MarketplaceNoticeSourceList { Channel = channel, CreatedAt = now };
        list.Entries = [.. parsed.Entries];
        list.Method = method;
        list.UpdatedAt = now;
        list.UpdatedByAdminId = adminId;
        if (created)
        {
            db.MarketplaceNoticeSources.Add(list);
        }

        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "MarketplaceNoticeSources",
            EntityId = channel,
            Action = created ? "MarketplaceNoticeSourcesCreated" : "MarketplaceNoticeSourcesUpdated",
            UserId = adminId,
            At = now,
            Ip = ip,
            Origin = "Plataforma",
            Changes = JsonSerializer.Serialize(new { channel, method, added, removed, kept, total = parsed.Entries.Count }),
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("concurrency_conflict", "A lista mudou enquanto você confirmava. Recarregue e confira a prévia de novo.");
        }
        catch (DbUpdateException ex) when (created && DbErrors.IsUniqueViolation(ex, ChannelIndex))
        {
            return Error.Conflict("concurrency_conflict", "Outra pessoa gravou a lista deste canal agora. Recarregue e confira a prévia de novo.");
        }

        cache.Invalidate();
        return await RowAsync(channel, list, cancellationToken);
    }

    private static Error Invalid(string message) => Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["text"] = [message] });

    private bool Known(string? channel) => MarketplaceAppRules.IsChannel(channel) && channels.IsRegistered(channel!);
}
