using System.Globalization;
using System.IO.Compression;
using BemAqui.BuildingBlocks.Export;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Links;

/// <summary>Arquivo pronto para baixar.</summary>
public sealed record LinkSheetFile(byte[] Content, string FileName);

/// <summary>
/// "Vincular pela planilha" (MKT-00e2 CA 15 e 16). A planilha é entrada não confiável, na ida e na volta: na exportação, toda célula de texto que começa com
/// <c>= + - @</c>, tabulação ou retorno sai neutralizada (título e SKU vêm do canal); na importação, o arquivo é conferido (tipo xlsx, tamanho, conteúdo
/// descompactado e número de linhas), fórmula nunca é avaliada (célula com fórmula é erro da linha), tudo é lido como texto e nada é gravado antes de
/// "Vincular {N} anúncios". O arquivo é lido em memória pelo servidor (nunca é aberto fora do processo nem usa o nome que veio); o limite de tamanho vale na rota, antes da leitura, e o ASP.NET
/// pode guardar um arquivo acima de 64 KB num temporário que ele mesmo apaga ao fim da requisição.
/// </summary>
public sealed class LinkSheetService(
    IMarketplacesDb db, LinkCatalog catalog, ListingLinkService links, IAuditWriter audit, IOptions<ListingLinkOptions> options)
{
    public const string SheetName = "Vínculos";
    public const string InvalidFileCode = "link_sheet_invalid_file";
    public const string AuditEntity = "ChannelAccountLinks";

    public const string AccountHeader = "Conta";
    public const string ListingHeader = "Código do anúncio";
    public const string TitleHeader = "Título do anúncio";
    public const string VariationHeader = "Código da variação";
    public const string VariationNameHeader = "Variação";
    public const string SkuHeader = "SKU do anúncio";
    public const string ProductHeader = "Código do produto";
    public const string UnitsHeader = "Quantidade por unidade vendida";
    public const string StatusHeader = "Situação do vínculo";
    public const string SuggestedHeader = "Produto sugerido (confira e copie)";

    private static readonly string[] Headers = [AccountHeader, ListingHeader, TitleHeader, VariationHeader, VariationNameHeader, SkuHeader, ProductHeader, UnitsHeader, StatusHeader, SuggestedHeader];
    private const int MaxCell = 200;

    private ListingLinkOptions Settings => options.Value;

    /// <summary>"Exportar vínculos" (CA 15): uma linha por anúncio sem variações ou por variação, com o vínculo (ou a sugestão). Auditado; o limite de taxa é da rota.</summary>
    public async Task<Result<LinkSheetFile>> ExportAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        var listings = await db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && l.RemovedAt == null)
            .Select(l => new { l.Id, l.ExternalId, l.Title, l.SellerSku, l.HasVariations, Variations = l.Variations.Where(v => v.RemovedAt == null).Select(v => new { v.Id, v.ExternalId, v.SellerSku, v.Attributes }).ToList() })
            .OrderBy(l => l.Title).ThenBy(l => l.ExternalId).ToListAsync(cancellationToken);
        var all = await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId).ToListAsync(cancellationToken);
        var byTarget = all.GroupBy(k => (k.ListingId, k.VariationId)).ToDictionary(g => g.Key, g => g.First());
        var withIssue = (await db.ListingLinkIssues.AsNoTracking().Where(i => i.ResolvedAt == null && db.ListingLinks.Any(k => k.Id == i.LinkId && k.AccountId == accountId))
            .Select(i => i.LinkId).ToListAsync(cancellationToken)).ToHashSet();
        var products = await catalog.FindAsync(all.Select(k => k.ProductId).ToList(), cancellationToken);
        var accountName = account.DisplayName;

        using var workbook = XlsxTabularExporter.NewWorkbook();
        var sheet = workbook.Worksheets.Add(SheetName);
        for (var c = 0; c < Headers.Length; c++)
        {
            sheet.Cell(1, c + 1).Value = Headers[c];
            sheet.Cell(1, c + 1).Style.Font.Bold = true;
            sheet.Column(c + 1).Style.NumberFormat.Format = "@";
            sheet.Column(c + 1).Width = Math.Max(14, Headers[c].Length + 4);
        }

        sheet.SheetView.FreezeRows(1);
        var row = 2;
        void Write(Guid listingId, string externalId, string title, string? variationId, string? variationName, string? sku, Guid? variationKey)
        {
            byTarget.TryGetValue((listingId, variationKey), out var link);
            var code = link is not null && products.TryGetValue(link.ProductId, out var p) ? p.Code : null;
            var status = link is null ? "Sem vínculo" : withIssue.Contains(link.Id) ? "Com erro" : link.IsConfirmed ? "Vinculado" : "Sugestão de vínculo";
            Text(sheet.Cell(row, 1), accountName);
            Text(sheet.Cell(row, 2), externalId);
            Text(sheet.Cell(row, 3), title);
            Text(sheet.Cell(row, 4), variationId);
            Text(sheet.Cell(row, 5), variationName);
            Text(sheet.Cell(row, 6), sku);
            Text(sheet.Cell(row, 7), link is { IsConfirmed: true } ? code : null);
            Text(sheet.Cell(row, 8), link is { IsConfirmed: true } ? link.UnitsPerSale.ToString(CultureInfo.InvariantCulture) : null);
            Text(sheet.Cell(row, 9), status);
            Text(sheet.Cell(row, 10), link is { IsConfirmed: false } ? code : null);
            row++;
        }

        foreach (var l in listings)
        {
            if (!l.HasVariations)
            {
                Write(l.Id, l.ExternalId, l.Title, null, null, l.SellerSku, null);
                continue;
            }

            foreach (var v in l.Variations.OrderBy(v => v.ExternalId, StringComparer.Ordinal))
            {
                Write(l.Id, l.ExternalId, l.Title, v.ExternalId, LinkSuggester.VariationLabel(v.Attributes, v.ExternalId), v.SellerSku, v.Id);
            }
        }

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        await audit.RecordExportAsync(AuditEntity, accountId.ToString("D"), "xlsx", row - 2, cancellationToken);
        return new LinkSheetFile(output.ToArray(), "vinculos-anuncios.xlsx");
    }

    /// <summary>
    /// "Importar vínculos" (CA 16): confere o arquivo e devolve a prévia, <b>sem gravar nada</b>. Linha sem código do produto é ignorada; linha com erro vem com o
    /// motivo; a confirmação manda de volta só os itens que vinculam ou trocam.
    /// </summary>
    public async Task<Result<SheetPreviewDto>> PreviewAsync(Guid accountId, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var account = await links.WritableAccountAsync(accountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        var read = Read(content, Settings);
        if (read.IsFailure)
        {
            return read.Error!;
        }

        var errors = new List<SheetPreviewError>();
        var ignored = 0;
        var listingIds = read.Value.Select(r => r.ListingCode).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var listings = await db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && listingIds.Contains(l.ExternalId))
            .Select(l => new { l.Id, l.ExternalId, l.Title, l.HasVariations, Variations = l.Variations.Select(v => new { v.Id, v.ExternalId, v.Attributes }).ToList() })
            .ToDictionaryAsync(l => l.ExternalId, StringComparer.Ordinal, cancellationToken);
        var byCode = await catalog.ByCodesAsync(read.Value.Select(r => r.ProductCode).OfType<string>().ToList(), cancellationToken);
        var items = new List<(int Line, LinkItemInput Item, string Title, string? VariationLabel, LinkProduct Product)>();
        foreach (var line in read.Value)
        {
            if (line.Formula)
            {
                errors.Add(new SheetPreviewError(line.Line, $"Linha {line.Line}: a planilha tem fórmula nesta linha. Digite o valor, sem fórmula."));
                continue;
            }

            if (line.ProductCode is null && line.Units is null)
            {
                ignored++;
                continue;
            }

            if (line.ListingCode is null || !listings.TryGetValue(line.ListingCode, out var listing))
            {
                errors.Add(new SheetPreviewError(line.Line, $"Linha {line.Line}: anúncio não encontrado nesta conta."));
                continue;
            }

            Guid? variationId = null;
            string? variationLabel = null;
            if (line.VariationCode is { } variationCode)
            {
                var variation = listing.Variations.FirstOrDefault(v => v.ExternalId == variationCode);
                if (variation is null)
                {
                    errors.Add(new SheetPreviewError(line.Line, $"Linha {line.Line}: variação não encontrada neste anúncio."));
                    continue;
                }

                variationId = variation.Id;
                variationLabel = LinkSuggester.VariationLabel(variation.Attributes, variation.ExternalId);
            }
            else if (listing.HasVariations)
            {
                errors.Add(new SheetPreviewError(line.Line, $"Linha {line.Line}: este anúncio tem variações; preencha a linha de cada variação."));
                continue;
            }

            if (line.ProductCode is null)
            {
                errors.Add(new SheetPreviewError(line.Line, $"Linha {line.Line}: informe o código do produto."));
                continue;
            }

            if (!byCode.TryGetValue(line.ProductCode, out var found) || found.Count == 0)
            {
                errors.Add(new SheetPreviewError(line.Line, $"Linha {line.Line}: produto não encontrado."));
                continue;
            }

            var active = found.Where(p => p.IsActive).ToList();
            if (active.Count != 1)
            {
                errors.Add(new SheetPreviewError(line.Line, active.Count == 0 ? $"Linha {line.Line}: produto inativo." : $"Linha {line.Line}: mais de um produto com este código."));
                continue;
            }

            items.Add((line.Line, new LinkItemInput(listing.Id, variationId, active[0].ProductId, line.Units ?? "1"), listing.Title, variationLabel, active[0]));
        }

        var applied = await links.ApplyItemsAsync(accountId, items.Select(i => i.Item).ToList(), ListingLinkSource.Spreadsheet, batchId: null, replaceConfirmed: true, cancellationToken);
        if (applied.IsFailure)
        {
            return applied.Error!;
        }

        // A prévia não grava. O conferidor mexeu em entidades rastreadas (troca, pendência fechada, vínculo novo): as versões são lidas antes e tudo é descartado já,
        // para nenhum SaveChanges futuro desta requisição gravar a prévia (revisão de segurança B5).
        var versions = applied.Value.Links.ToDictionary(k => k, k => db.Entry(k).State == EntityState.Added ? (uint?)null : k.Version);
        db.ChangeTracker.Clear();
        foreach (var error in applied.Value.Errors)
        {
            var line = items[error.Index].Line;
            errors.Add(new SheetPreviewError(line, $"Linha {line}: {LowerFirst(error.Error.Message)}"));
        }

        var swapped = applied.Value.Swapped.ToDictionary(s => s.Link, s => s.PreviousProductId);
        var previous = await catalog.FindAsync(swapped.Values.ToList(), cancellationToken);
        var rows = new List<SheetPreviewRow>();
        var failedIndexes = applied.Value.Errors.Select(e => e.Index).ToHashSet();
        var changed = applied.Value.Links.ToDictionary(k => (k.ListingId, k.VariationId));
        for (var i = 0; i < items.Count; i++)
        {
            var (line, item, title, label, product) = items[i];
            if (failedIndexes.Contains(i) || !changed.TryGetValue((item.ListingId, item.VariationId), out var link))
            {
                continue;
            }

            var isSwap = swapped.TryGetValue(link, out var previousId);
            rows.Add(new SheetPreviewRow(line, item.ListingId, item.VariationId, title, label, product.ProductId, product.Code, product.Name, link.UnitsPerSale, isSwap ? "Swap" : "Create",
                isSwap ? previous.GetValueOrDefault(previousId)?.Code : null, versions[link]));
        }

        return new SheetPreviewDto(rows.Count(r => r.Action == "Create"), rows.Count(r => r.Action == "Swap"), applied.Value.Same, ignored, rows, errors.OrderBy(e => e.Line).ToList());
    }

    /// <summary>"Vincular {N} anúncios" da planilha (CA 16): confere tudo de novo e grava como um lote, com "Desfazer" e auditoria.</summary>
    public async Task<Result<LinkBatchResult>> ApplyAsync(
        Guid accountId, IReadOnlyList<LinkItemInput> items, IReadOnlyList<uint?>? versions = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var account = await links.WritableAccountAsync(accountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        if (items.Count == 0 || items.Count > Settings.MaxSheetRows)
        {
            return Error.Validation(Error.Codes.Validation, $"Envie de 1 a {Settings.MaxSheetRows} anúncios por vez.");
        }

        // Versão lida na prévia (B1): se o vínculo daquele anúncio mudou, nasceu ou sumiu depois dela, nada é gravado e a tela refaz a prévia.
        if (versions is not null)
        {
            if (versions.Count != items.Count)
            {
                return Error.Validation(Error.Codes.Validation, "Refaça a prévia da planilha.");
            }

            var listingIds = items.Select(i => i.ListingId).Distinct().ToList();
            var current = (await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId && listingIds.Contains(k.ListingId)).ToListAsync(cancellationToken))
                .GroupBy(k => (k.ListingId, k.VariationId)).ToDictionary(g => g.Key, g => g.First().Version);
            for (var i = 0; i < items.Count; i++)
            {
                var seen = current.TryGetValue((items[i].ListingId, items[i].VariationId), out var v) ? (uint?)v : null;
                if (seen != versions[i])
                {
                    return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code,
                        "Algum vínculo mudou depois da prévia. Recarregue a prévia, refaça o envio da planilha e confira de novo.");
                }
            }
        }

        var batchId = Guid.CreateVersion7();
        var applied = await links.ApplyItemsAsync(accountId, items, ListingLinkSource.Spreadsheet, batchId, replaceConfirmed: true, cancellationToken);
        if (applied.IsFailure)
        {
            return applied.Error!;
        }

        var titles = await db.Listings.AsNoTracking().Where(l => l.AccountId == accountId).Where(l => items.Select(i => i.ListingId).Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.Title, cancellationToken);
        var failed = applied.Value.Errors.Select(e => new LinkBatchFailure(
            titles.ContainsKey(e.Item.ListingId) ? e.Item.ListingId : Guid.Empty, e.Item.VariationId, titles.GetValueOrDefault(e.Item.ListingId) ?? string.Empty, e.Error.Message)).ToList();
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ListingLink.TargetIndex))
        {
            return ListingLinkService.AlreadyLinked();
        }

        await links.LinksChangedAsync(accountId, cancellationToken);
        var count = applied.Value.Links.Count;
        await audit.RecordImportAsync(AuditEntity, accountId.ToString("D"), "xlsx", items.Count, count, cancellationToken);
        var now = applied.Value.Links.FirstOrDefault()?.BatchAt;
        return new LinkBatchResult(count > 0 ? batchId : null, count, failed, now?.AddMinutes(Settings.UndoMinutes));
    }

    internal sealed record SheetLine(int Line, string? ListingCode, string? VariationCode, string? ProductCode, string? Units, bool Formula);

    /// <summary>
    /// Lê a planilha: tamanho e conteúdo descompactado conferidos antes de abrir, aba "Vínculos" (ou a primeira com o cabeçalho), colunas pelo cabeçalho, linhas não
    /// vazias até o teto. Célula com fórmula marca a linha (nunca é avaliada); tudo é texto.
    /// </summary>
    internal static Result<IReadOnlyList<SheetLine>> Read(byte[] content, ListingLinkOptions settings)
    {
        if (content.Length == 0 || content.Length > settings.MaxSheetBytes)
        {
            return Error.Validation(InvalidFileCode, $"A planilha passa de {settings.MaxSheetBytes / (1024 * 1024)} MB. Divida em arquivos menores.");
        }

        if (!IsZip(content, settings.MaxSheetUncompressedBytes, out var tooBig))
        {
            return tooBig ? Error.Validation(InvalidFileCode, "A planilha é grande demais para ler. Divida em arquivos menores.") : Unreadable();
        }

        XLWorkbook workbook;
        try
        {
            workbook = XlsxTabularExporter.OpenWorkbook(new MemoryStream(content, writable: false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Unreadable();
        }

        using (workbook)
        {
            var ordered = workbook.Worksheets.OrderBy(w => string.Equals(w.Name.Trim(), SheetName, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(w => w.Position);
            foreach (var sheet in ordered)
            {
                var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var lastColumn = Math.Min(sheet.Row(1).LastCellUsed()?.Address.ColumnNumber ?? 0, 30);
                for (var c = 1; c <= lastColumn; c++)
                {
                    var header = sheet.Cell(1, c).HasFormula ? null : Text(sheet.Cell(1, c));
                    if (header is not null)
                    {
                        map.TryAdd(header, c);
                    }
                }

                if (!map.ContainsKey(ListingHeader) || !map.ContainsKey(ProductHeader))
                {
                    continue;
                }

                var last = sheet.LastRowUsed()?.RowNumber() ?? 1;
                if (last - 1 > settings.MaxSheetRows)
                {
                    return Error.Validation(InvalidFileCode, $"A planilha passa de {settings.MaxSheetRows} linhas. Divida em arquivos menores.");
                }

                var lines = new List<SheetLine>();
                for (var r = 2; r <= last; r++)
                {
                    string? Cell(string header, out bool formula)
                    {
                        formula = false;
                        if (!map.TryGetValue(header, out var column))
                        {
                            return null;
                        }

                        var cell = sheet.Cell(r, column);
                        if (cell.HasFormula)
                        {
                            formula = true;
                            return null;
                        }

                        return Text(cell);
                    }

                    var listing = Cell(ListingHeader, out var f1);
                    var variation = Cell(VariationHeader, out var f2);
                    var product = Cell(ProductHeader, out var f3);
                    var units = Cell(UnitsHeader, out var f4);
                    var formula = f1 || f2 || f3 || f4;
                    if (listing is null && product is null && units is null && !formula)
                    {
                        continue;
                    }

                    lines.Add(new SheetLine(r, listing, variation, Unneutralize(product), units, formula));
                }

                return lines;
            }

            return Error.Validation(InvalidFileCode, $"A planilha não está no modelo: não achamos as colunas \"{ListingHeader}\" e \"{ProductHeader}\". Use \"Exportar vínculos\" e preencha a planilha baixada.");
        }
    }

    private static Error Unreadable() =>
        Error.Validation(InvalidFileCode, "Não conseguimos ler a planilha. Envie o arquivo .xlsx baixado em \"Exportar vínculos\", salvo como \"Pasta de Trabalho do Excel (.xlsx)\".");

    /// <summary>É zip (o xlsx é) e o conteúdo descompactado cabe no teto. Arquivo de outro tipo (CSV, PDF, texto) não é zip.</summary>
    private static bool IsZip(byte[] content, long maxUncompressed, out bool tooBig)
    {
        tooBig = false;
        if (content.Length < 4 || content[0] != 'P' || content[1] != 'K')
        {
            return false;
        }

        try
        {
            using var zip = new ZipArchive(new MemoryStream(content, writable: false), ZipArchiveMode.Read);
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                total += entry.Length;
                if (total > maxUncompressed)
                {
                    tooBig = true;
                    return false;
                }
            }

            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Texto da célula (nunca avalia nada): número inteiro sem casas, decimal com ponto; corta em 200 caracteres.</summary>
    private static string? Text(IXLCell cell)
    {
        var value = cell.Value;
        string? text;
        if (value.IsBlank)
        {
            text = null;
        }
        else if (value.IsNumber)
        {
            var number = value.GetNumber();
            text = Math.Abs(number) < 1e15 && number == Math.Floor(number) ? ((long)number).ToString(CultureInfo.InvariantCulture) : number.ToString(CultureInfo.InvariantCulture);
        }
        else if (value.IsText)
        {
            text = value.GetText();
        }
        else
        {
            text = value.ToString(CultureInfo.InvariantCulture);
        }

        text = text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > MaxCell ? text[..MaxCell] : text;
    }

    /// <summary>O apóstrofo que a exportação pôs na frente de um código perigoso sai na volta.</summary>
    private static string? Unneutralize(string? text) => text is { Length: > 1 } && text[0] == '\'' && ListingLinkRules.IsDangerousCell(text[1..]) ? text[1..] : text;

    private static void Text(IXLCell cell, string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        cell.SetValue(ListingLinkRules.NeutralizeCell(text));
    }

    private static string LowerFirst(string text) => text.Length == 0 ? text : char.ToLower(text[0], CultureInfo.GetCultureInfo("pt-BR")) + text[1..];
}
