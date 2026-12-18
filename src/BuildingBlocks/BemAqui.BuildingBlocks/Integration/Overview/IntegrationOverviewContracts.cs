using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Identity;

namespace BemAqui.BuildingBlocks.Integration.Overview;

/// <summary>
/// Tom do chip de situação do cartão na Central de integrações (ITG-02 CA 2). A ordem é a dos cartões na tela: crítico, alerta, informativo, ok e "não
/// começou" (parecer de UX). A cor vem do front pelo tom (StatusChip); nunca cor literal.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<IntegrationTone>))]
public enum IntegrationTone
{
    Critical = 1,
    Warning = 2,
    Info = 3,
    Ok = 4,
    NotStarted = 5,
}

/// <summary>Como o cartão chegou: com a situação calculada, com cadeado (módulo no perfil e fora do plano, ADR 0046) ou com falha da fonte.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<IntegrationCardState>))]
public enum IntegrationCardState
{
    Ready = 1,
    Locked = 2,
    Failed = 3,
}

/// <summary>De onde vem a situação de um passo (ITG-02 CA 3): do dado do sistema ou de fora (pedido ao banco, contadora). O de fora é anotado por quem edita (ITG-03).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<IntegrationStepOrigin>))]
public enum IntegrationStepOrigin
{
    Data = 1,
    Outside = 2,
}

/// <summary>
/// Um passo declarado no catálogo: código estável e a origem da situação. O texto do passo vem da ajuda (seção "Passos na Central", CA 4). <see cref="Who"/>
/// diz quem faz o passo quando não é a empresa (ITG-04 CA 3: a chave do Emissor é gerada pelo suporte do BemAqui).
/// </summary>
public sealed record IntegrationStepDefinition(string Code, IntegrationStepOrigin Origin, string? Who = null);

/// <summary>
/// Uma integração do catálogo (ITG-02 CA 3, como o <c>ModuleCatalog</c>): chave, módulo dono (camada 1 e ADR 0046), nome, a tela de detalhe, a chave da
/// ajuda (<c>Ajuda/&lt;chave&gt;.md</c>, onde está o texto dos passos), as leituras que deixam ver o cartão (qualquer uma), os passos e se ela pode
/// "parar" (entra na pauta do Proprietário, CA 7).
/// </summary>
public sealed record IntegrationDefinition(
    string Key,
    string Module,
    string Name,
    string DetailsLink,
    string HelpKey,
    IReadOnlyList<string> ViewPermissions,
    IReadOnlyList<IntegrationStepDefinition> Steps,
    bool CanStall = false);

/// <summary>
/// Espera de um passo de fora (ITG-03 CA 3): há quantos dias úteis o pedido foi anotado, o prazo que o banco informa, se já vale cobrar o banco (texto
/// pronto da ajuda) e se o prazo passou (alerta e pauta). Dias úteis de segunda a sexta, sem feriado.
/// </summary>
public sealed record IntegrationStepWait(int BusinessDays, int Limit, bool Chase, bool Overdue);

/// <summary>
/// Situação de um passo agora: <see cref="Done"/> nulo para o que não se aplica (empresa de teste) e para o passo de fora que a integração ainda não anota.
/// No passo de fora anotável (ITG-03), falso é "a anotar" e verdadeiro traz <see cref="DoneOn"/> (a data informada por quem anotou; nula quando o sistema
/// deduziu do dado, ex.: credencial já salva). <see cref="Wait"/> só no passo que espera o banco.
/// ITG-04: <see cref="Who"/> (quem faz, do catálogo), <see cref="Pending"/> (quantos itens faltam, ex.: campos a conferir com a contadora) e
/// <see cref="Note"/> (a situação do passo dita pela fonte, ex.: "Aguardando a chave do suporte do BemAqui"). Todos opcionais e sem segredo.
/// ITG-06: <see cref="FileNote"/> é o texto do PDF repassado quando <see cref="Note"/> traz texto livre de pessoa (ver <see cref="IntegrationFileText"/>).
/// </summary>
public sealed record IntegrationStepState(string Code, IntegrationStepOrigin Origin, bool? Done, DateOnly? DoneOn = null, IntegrationStepWait? Wait = null,
    string? Who = null, int? Pending = null, string? Note = null, [property: JsonIgnore] string? FileNote = null);

/// <summary>Um dado da parte já funcionando (ITG-03 CA 7): validade do certificado, último aviso, última conferência. Só a data, sem segredo.</summary>
public sealed record IntegrationFact(string Code, string Label, DateTimeOffset At);

/// <summary>
/// Botão do cartão (parecer de UX): o verbo e a tela onde a ação acontece. Nunca é a ação em si (2FA e confirmação ficam na tela de destino).
/// <see cref="OwnerOnly"/>: só para o Proprietário (pedir a liberação). <see cref="RequestsRelease"/>: pede liberação, some na empresa de teste.
/// </summary>
public sealed record IntegrationAction(string Label, string Link, bool OwnerOnly = false, bool RequestsRelease = false);

/// <summary>
/// Uma parte da integração mostrada no expansor do cartão (decisão 6: uma linha por conta do Inter; por aplicativo ou conta de canal). Sem segredo, sem
/// fim de client id, sem titular de certificado e sem URL de aviso: só nome, situação, datas e contagens. <see cref="FileDetail"/>: o texto do PDF quando
/// <see cref="Detail"/> traz texto livre de pessoa (ITG-06, <see cref="IntegrationFileText"/>).
/// </summary>
public sealed record IntegrationItem(
    string Name,
    IntegrationTone Tone,
    string Label,
    string? Detail,
    string? Link,
    IReadOnlyList<IntegrationStepState> Steps,
    Guid? SubjectId = null,
    IReadOnlyList<IntegrationFact>? Facts = null,
    [property: JsonIgnore] string? FileDetail = null);

/// <summary>Motivo de uma integração parada (CA 7): certificado vencendo, liberação recusada ou suspensa, aviso de pagamento sem chegar.</summary>
public sealed record IntegrationStall(string Code, string Title, string Why, string Link);

/// <summary>
/// O que a fonte calcula para uma chave do catálogo: o chip, o próximo passo numa linha, o resumo, o botão, os passos, as partes e as paradas.
/// <see cref="FileNextStep"/>: o texto do PDF quando <see cref="NextStep"/> traz texto livre de pessoa (ITG-06, <see cref="IntegrationFileText"/>).
/// </summary>
public sealed record IntegrationStatus(
    string Key,
    IntegrationTone Tone,
    string Label,
    string NextStep,
    string? Summary,
    IntegrationAction? Action,
    IReadOnlyList<IntegrationStepState> Steps,
    IReadOnlyList<IntegrationItem> Items,
    IReadOnlyList<IntegrationStall> Stalls,
    string? FileNextStep = null);

/// <summary>Um cartão da Central (resposta de <c>GET /api/v1/settings/integrations/overview</c>).</summary>
public sealed record IntegrationCard(
    string Key,
    string Module,
    string Name,
    string DetailsLink,
    string HelpKey,
    IntegrationCardState State,
    IntegrationTone Tone,
    string Label,
    string NextStep,
    string? Summary,
    IntegrationAction? Action,
    IReadOnlyList<IntegrationStepState> Steps,
    IReadOnlyList<IntegrationItem> Items,
    IReadOnlyList<IntegrationStall> Stalls,
    [property: JsonIgnore] string? FileNextStep = null);

/// <summary>
/// Textos fixos do PDF repassado (ITG-06, revisão de segurança M1). O motivo da recusa ou da suspensão da liberação é texto livre do analista da plataforma
/// (até 300 caracteres) e pode trazer nome, telefone ou e-mail, que o arquivo não leva (decisão 2 do PO). A tela continua mostrando o motivo; a fonte põe
/// estes textos nos campos <c>File*</c> do contrato (fora do JSON da Central), e o PDF usa o <c>File*</c> quando existe.
/// </summary>
public static class IntegrationFileText
{
    public const string Refused = "Recusada pelo BemAqui: veja o motivo na Central.";

    public const string Suspended = "Suspensa pelo BemAqui: veja o motivo na Central.";

    /// <summary>O texto fixo da liberação recusada ou suspensa; nulo nas outras situações (o texto da tela não leva texto livre).</summary>
    public static string? ForRelease(ProductionReleaseSnapshot? release) => release?.State switch
    {
        ProductionReleaseStateCodes.Refused => Refused,
        ProductionReleaseStateCodes.Suspended => Suspended,
        _ => null,
    };
}

/// <summary>
/// A Central de integrações: os cartões já ordenados, se a empresa é de teste (chip "Simulado" em todos, sem pedir liberação; decisão 7) e se quem vê pode
/// agir (CA 6: quem só vê Configurações enxerga a situação; as ações são de <c>settings.edit</c>, o Proprietário).
/// </summary>
public sealed record IntegrationOverview(bool Simulated, bool CanAct, IReadOnlyList<IntegrationCard> Cards);

/// <summary>Pedido a uma fonte: quem pede, as permissões efetivas, as chaves que ela deve calcular, o "hoje" de negócio, se é empresa de teste e se só interessam as paradas.</summary>
public sealed record IntegrationStatusRequest(Guid UserId, EffectivePermissions Permissions, IReadOnlySet<string> Keys, DateOnly Today, bool Simulated, bool StallsOnly = false)
{
    public bool Wants(string key) => Keys.Contains(key);
}

/// <summary>
/// Fonte da situação de uma ou mais integrações (ITG-02), no padrão de <c>IAgendaSource</c>: implementada no módulo dono, registrada com
/// <c>TryAddEnumerable</c>, lendo só as tabelas do próprio módulo e os contratos dos outros. <see cref="Keys"/> é declaração estática (chaves do
/// <see cref="IntegrationCatalog"/>). O agregador só chama com o módulo liberado e a leitura do cartão; devolve um <see cref="IntegrationStatus"/> por chave pedida.
/// </summary>
/// <remarks>
/// O resultado é guardado por 30 s (<see cref="IntegrationOverviewCache"/>). Fonte por tenant (padrão) recebe <see cref="IntegrationStatusRequest.UserId"/> vazio e
/// <see cref="Identity.EffectivePermissions.None"/>: calcula só o dado do tenant, nunca o do usuário. A que depende de quem pede marca <see cref="UserScoped"/>.
/// </remarks>
public interface IIntegrationStatusSource
{
    IReadOnlyList<string> Keys { get; }

    /// <summary>A situação depende de quem pede (lista filtrada pela permissão dele): recebe a identidade e fica no cache por tenant e usuário.</summary>
    bool UserScoped => false;

    Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default);
}

/// <summary>A Central do usuário do request; <paramref name="stallsOnly"/> pede só as integrações que podem parar (a pauta, CA 7).</summary>
public interface IIntegrationOverviewService
{
    Task<IntegrationOverview> ForUserAsync(bool stallsOnly = false, CancellationToken cancellationToken = default);
}

/// <summary>Situação da liberação de um tipo (cobrança real ou emissão fiscal) para o tenant do request, sem segredo: os mesmos códigos da tela da LIB-01.</summary>
public static class ProductionReleaseStateCodes
{
    public const string NotReleased = "NotReleased";
    public const string Pending = "Pending";
    public const string Released = "Released";
    public const string ReleasedWithoutRequest = "ReleasedWithoutRequest";
    public const string Refused = "Refused";
    public const string Suspended = "Suspended";

    public static bool IsReleased(string state) => state is Released or ReleasedWithoutRequest;
}

/// <summary>Retrato da liberação: a situação, o motivo (recusa ou suspensão, escrito pelo BemAqui) e quando mudou.</summary>
public sealed record ProductionReleaseSnapshot(string Kind, string State, string? Reason, DateTimeOffset? ChangedAt);

/// <summary>
/// Leitura da liberação do tenant do request (ADR 0064), implementada pela Plataforma (o catálogo é dela). O Financeiro e o Fiscal usam para o cartão da
/// Central sem ler o catálogo.
/// </summary>
public interface IProductionReleaseSnapshots
{
    Task<ProductionReleaseSnapshot> CurrentAsync(string kind, CancellationToken cancellationToken = default);
}
