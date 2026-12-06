namespace BemAqui.Marketplaces.Application.Links;

/// <summary>
/// Vínculo de um anúncio ou variação, como a tela mostra (MKT-00e2). <c>Status</c>: <c>Suggested</c> ou <c>Confirmed</c>; <c>Source</c>: <c>SkuMatch</c>,
/// <c>BarcodeMatch</c>, <c>SkuNormalized</c>, <c>Manual</c> ou <c>Spreadsheet</c>. <c>Reason</c> é o motivo da sugestão ("SKU igual", "Código de barras igual",
/// "Quase igual: confira"). <c>Issue</c> preenchido = pendência aberta ("Com erro"): o vínculo não vale até ser resolvido. Kit traz os componentes que a venda baixa.
/// </summary>
public sealed record ListingLinkDto(
    Guid Id, Guid ProductId, string ProductCode, string ProductName, bool ProductActive, bool IsKit, int UnitsPerSale, string Status, string Source, string? Reason,
    string? IssueKind, string? Issue, uint Version, IReadOnlyList<LinkKitComponent> KitComponents);

/// <summary>Contagens das quatro abas-filtro (CA 20), do servidor.</summary>
public sealed record LinkTabCounts(int Unlinked, int Suggested, int Linked, int WithIssue);

/// <summary>
/// O peso dos sem vínculo (CA 17): quantos anúncios estão na aba "Sem vínculo" e que parte das vendas dos últimos 30 dias da conta eles fazem, em percentual (0 a 100,
/// sem casas). Nulo quando a conta não tem dado de venda: a frase não aparece e a aba fica em ordem alfabética.
/// </summary>
public sealed record UnlinkedWeight(int Listings, int Percent);

/// <summary>Resumo do passo 2 do Primeiros passos (CA 22): as contagens de todas as contas, o peso e a conta para "Ver sugestões".</summary>
public sealed record LinkSummaryDto(LinkTabCounts Counts, UnlinkedWeight? Weight, Guid? SuggestionsAccountId, Guid? UnlinkedAccountId);

/// <summary>
/// Linha da prévia do lote de sugestões (CA 7). <c>Preselected</c>: só as exatas (SKU igual e código de barras igual). <c>Conflict</c> preenchido = linha sem caixa,
/// que nunca entra no lote. <c>Version</c> é a versão da sugestão lida na prévia: a gravação a confere (revisão de segurança B1). Os dois códigos ficam lado a lado (SKU do anúncio e código do produto) para conferir o "Quase igual".
/// </summary>
public sealed record SuggestionPreviewRow(
    Guid? LinkId, Guid ListingId, Guid? VariationId, string Title, string? VariationLabel, string? ListingSku, Guid? ProductId, string? ProductCode, string? ProductName,
    string? Source, string? Reason, bool Preselected, string? Conflict, uint? Version = null);

public sealed record SuggestionPreviewDto(IReadOnlyList<SuggestionPreviewRow> Rows, int Exact, int Near, int Conflicts, int MaxBatchItems);

/// <summary>Um anúncio que não pôde ser vinculado no lote, com o motivo (CA 8).</summary>
public sealed record LinkBatchFailure(Guid ListingId, Guid? VariationId, string Title, string Reason);

/// <summary>
/// Resultado de um lote (sugestões ou planilha): quantos vinculados, os que não puderam e até quando dá para "Desfazer". <c>BatchId</c> nulo = nada mudou (nada a
/// desfazer).
/// </summary>
public sealed record LinkBatchResult(Guid? BatchId, int Linked, IReadOnlyList<LinkBatchFailure> Failed, DateTimeOffset? UndoUntil);

public sealed record LinkUndoResult(int Reverted);

/// <summary>Produto da busca do painel "Vincular": código, nome, se é kit e em quantos anúncios já está vinculado (0 = oferece "Copiar o código para o SKU do anúncio").</summary>
public sealed record LinkProductOption(Guid ProductId, string Code, string Name, bool IsKit, int LinkedListings, IReadOnlyList<LinkKitComponent> KitComponents);

/// <summary>Quantos vínculos confirmados o produto tem (a tela do produto mostra "Copiar o código para o SKU do anúncio" quando é zero).</summary>
public sealed record ProductLinksDto(int LinkedListings);

/// <summary>
/// Linha da prévia da planilha (CA 16). <c>Action</c>: <c>Create</c> (vincula), <c>Swap</c> (troca) ou <c>Same</c> (não muda). <c>Version</c> é a versão do vínculo
/// (ou da sugestão) que a prévia leu; nula = não havia vínculo. A gravação devolve esse valor e responde 409 se o vínculo mudou depois (revisão de segurança B1).
/// </summary>
public sealed record SheetPreviewRow(
    int Line, Guid ListingId, Guid? VariationId, string Title, string? VariationLabel, Guid ProductId, string ProductCode, string ProductName, int UnitsPerSale, string Action,
    string? PreviousProductCode, uint? Version = null);

/// <summary>Linha da planilha com erro e o motivo, em PT-BR ("Linha 14: produto não encontrado").</summary>
public sealed record SheetPreviewError(int Line, string Message);

/// <summary>
/// Prévia da planilha (CA 16): nada foi gravado. <c>Rows</c> traz as linhas que vinculam ou trocam (as que não mudam só contam); a confirmação manda de volta só
/// esses itens, que o servidor confere de novo.
/// </summary>
public sealed record SheetPreviewDto(int Create, int Swap, int Same, int Ignored, IReadOnlyList<SheetPreviewRow> Rows, IReadOnlyList<SheetPreviewError> Errors);

/// <summary>Item a vincular (à mão ou pela planilha): o anúncio, a variação (obrigatória no anúncio com variações), o produto e a quantidade por unidade, como texto.</summary>
public sealed record LinkItemInput(Guid ListingId, Guid? VariationId, Guid ProductId, string? UnitsPerSale);
