using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Help;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.SharedKernel;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace BemAqui.BuildingBlocks.Integration.Overview;

/// <summary>Um passo do roteiro: o texto da ajuda já com os termos do perfil, a situação de hoje e, se houver, quem faz e o que a fonte diz.</summary>
public sealed record IntegrationRoadmapStep(int Order, string Text, string Situation, IReadOnlyList<string> Details);

/// <summary>
/// O que vai no PDF do roteiro (ITG-06). Só sai daqui o que a Central já mostra a quem baixa: nome da integração, conta (o apelido, como a tela), chip, próximo
/// passo, passos, Marque/Não marque, o texto de cobrança (quando o prazo pede) e as datas da parte funcionando. Nunca segredo, client id, certificado, quem
/// autorizou, telefone ou e-mail.
/// </summary>
public sealed record IntegrationRoadmapModel(
    string Integration,
    string? Subject,
    string Label,
    string NextStep,
    bool Simulated,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<IntegrationRoadmapStep> Steps,
    IReadOnlyList<string> Mark,
    IReadOnlyList<string> DontMark,
    string? ChaseText,
    IReadOnlyList<(string Label, string Value)> Facts);

/// <summary>O arquivo pronto: o PDF e o nome sanitizado.</summary>
public sealed record IntegrationRoadmapFile(byte[] Content, string FileName);

/// <summary>Regras puras do roteiro em PDF (ITG-06): o texto da ajuda, a situação de cada passo, Marque/Não marque e o nome do arquivo.</summary>
public static partial class IntegrationRoadmapRules
{
    /// <summary>Cartões com checklist (decisão 3 do PO): Inter (um por conta), fiscal, Conecta e WhatsApp.</summary>
    public static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.Ordinal)
    {
        IntegrationCatalog.Inter, IntegrationCatalog.Fiscal, IntegrationCatalog.Conecta, IntegrationCatalog.WhatsApp,
    };

    /// <summary>Quem emite no rodapé: o arquivo vai ser repassado (gerente do banco, contadora), então não leva o nome de quem baixou (decisão 2 do PO).</summary>
    public const string Issuer = "Central de integrações do BemAqui";

    public const string MarkPrefix = "Marque";

    public const string DontMarkPrefix = "Não marque";

    public const string ChasePrefix = "Texto para cobrar";

    /// <summary>Markdown da ajuda como texto simples: tira negrito e código; link vira "rótulo (endereço)".</summary>
    public static string Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return LinkPattern().Replace(text, "$1 ($2)").Replace("**", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal).Trim();
    }

    /// <summary>Itens de lista ("- ") de uma seção da ajuda, como o front lê (<c>sectionItems</c>).</summary>
    public static IReadOnlyList<string> Items(string? body) =>
        body is null
            ? []
            : [.. body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("- ", StringComparison.Ordinal) || l.StartsWith("* ", StringComparison.Ordinal))
                .Select(l => Plain(l[2..]))];

    /// <summary>Corpo da primeira seção cujo título começa com <paramref name="prefix"/> (ex.: "Marque no Inter").</summary>
    public static string? Section(HelpDocument? help, string prefix) =>
        help?.Sections.FirstOrDefault(s => s.Title.StartsWith(prefix, StringComparison.Ordinal))?.Body;

    /// <summary>"Feito em 02/12/2026", "Feito", "A fazer", "Fora do sistema" ou "Não se aplica" (os rótulos da Central).</summary>
    public static string Situation(IntegrationStepState step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Done switch
        {
            true => step.DoneOn is { } on ? "Feito em " + PdfTheme.Date(on) : "Feito",
            false => step.Origin == IntegrationStepOrigin.Outside ? "A fazer (fora do sistema)" : "A fazer",
            null => step.Origin == IntegrationStepOrigin.Outside ? "Fora do sistema" : "Não se aplica",
        };
    }

    /// <summary>Linhas abaixo do passo: quem faz, quantos faltam, a situação dita pela fonte e o prazo do banco.</summary>
    public static IReadOnlyList<string> Details(IntegrationStepState step)
    {
        ArgumentNullException.ThrowIfNull(step);
        var lines = new List<string>();
        if (step.Who is { Length: > 0 } who)
        {
            lines.Add("Quem faz: " + who + ".");
        }

        if (step.Pending is { } pending && pending > 0)
        {
            lines.Add(pending == 1 ? "Falta 1 item." : "Faltam " + pending.ToString(CultureInfo.InvariantCulture) + " itens.");
        }

        // Revisão de segurança M1: o texto da tela pode trazer o motivo livre da recusa; o arquivo usa o texto fixo da fonte.
        if ((step.FileNote ?? step.Note) is { Length: > 0 } note)
        {
            lines.Add(note);
        }

        if (step.Wait is { } wait)
        {
            var days = wait.BusinessDays == 1 ? "1 dia útil" : wait.BusinessDays.ToString(CultureInfo.InvariantCulture) + " dias úteis";
            lines.Add("Prazo: pedido há " + days + "; o banco informa até " + wait.Limit.ToString(CultureInfo.InvariantCulture) + " dias úteis."
                + (wait.Overdue ? " O prazo passou." : wait.Chase ? " Já vale cobrar." : string.Empty));
        }

        return lines;
    }

    /// <summary>Passos com o texto da seção "Passos na Central" (um item por passo, na ordem); sem o item, o código do passo fica no lugar.</summary>
    public static IReadOnlyList<IntegrationRoadmapStep> Steps(IReadOnlyList<IntegrationStepState> steps, HelpDocument? help)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var texts = Items(help?.Sections.FirstOrDefault(s => s.Title == IntegrationCatalog.StepsSection)?.Body);
        return [.. steps.Select((s, i) => new IntegrationRoadmapStep(i + 1, i < texts.Count ? texts[i] : s.Code, Situation(s), Details(s)))];
    }

    /// <summary>O texto pronto para cobrar o banco, com a data do pedido, só quando algum passo já pede a cobrança (ITG-03 CA 3).</summary>
    public static string? Chase(IReadOnlyList<IntegrationStepState> steps, HelpDocument? help)
    {
        ArgumentNullException.ThrowIfNull(steps);
        if (!steps.Any(s => s.Wait is { Chase: true }) || Section(help, ChasePrefix) is not { Length: > 0 } template)
        {
            return null;
        }

        var text = Plain(template);
        var requested = steps.FirstOrDefault(s => s.Code == IntegrationCatalog.InterBankRequest)?.DoneOn;
        return requested is { } on ? text.Replace("__/__/____", PdfTheme.Date(on), StringComparison.Ordinal) : text;
    }

    /// <summary>Ajuda com os termos do perfil do tenant (<c>{{chave|Padrão}}</c>, PERF-03), como o <c>HelpAccess</c> entrega à tela.</summary>
    public static HelpDocument? Localize(HelpDocument? help, IReadOnlyDictionary<string, string> vocabulary)
    {
        ArgumentNullException.ThrowIfNull(vocabulary);
        return help is null
            ? null
            : help with
            {
                Title = BusinessVocabulary.Apply(help.Title, vocabulary),
                Sections = [.. help.Sections.Select(s => new HelpSection(BusinessVocabulary.Apply(s.Title, vocabulary), BusinessVocabulary.Apply(s.Body, vocabulary)))],
            };
    }

    /// <summary>Monta o modelo a partir do cartão da Central (o mesmo retrato já filtrado para quem baixa) e, no Inter, da linha da conta.</summary>
    public static IntegrationRoadmapModel Model(IntegrationCard card, IntegrationItem? item, HelpDocument? help, bool simulated, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(card);
        var steps = item?.Steps ?? card.Steps;
        var facts = (item?.Facts ?? []).Select(f => (f.Label, f.Code == "certificate_not_after" ? PdfTheme.Date(DateOnly.FromDateTime(BusinessTime.ToBusiness(f.At).DateTime)) : PdfTheme.DateTime(f.At))).ToList();
        // Revisão de segurança M1: o texto da tela pode trazer o motivo livre da recusa ou da suspensão; o arquivo usa o texto fixo (File*) da fonte.
        var next = item is { Detail: not null } ? item.FileDetail ?? item.Detail : card.FileNextStep ?? card.NextStep;
        return new IntegrationRoadmapModel(card.Name, item?.Name, item?.Label ?? card.Label, next, simulated,
            now, Steps(steps, help), Items(Section(help, MarkPrefix)), Items(Section(help, DontMarkPrefix)), Chase(steps, help), facts);
    }

    /// <summary>Decisão 2 do PO: o arquivo é repassado; o cabeçalho fica sem o telefone e o e-mail da empresa e o rodapé sem o nome de quem baixou.</summary>
    public static PdfFrame SafeFrame(PdfFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return frame with { Company = frame.Company with { Contact = null }, IssuedBy = Issuer, PartyLogo = null };
    }

    /// <summary>"roteiro-inter-conta-principal-2026-12-18.pdf": só letras sem acento, dígitos e hífen (nada do nome vira cabeçalho quebrado).</summary>
    public static string FileName(string key, string? subject, DateOnly today)
    {
        var parts = new[] { "roteiro", Slug(key), subject is null ? null : Slug(subject) }.Where(p => !string.IsNullOrEmpty(p));
        return string.Join('-', parts) + "-" + today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".pdf";
    }

    public static string Slug(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var lower = char.ToLowerInvariant(c);
            builder.Append(lower is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? lower : '-');
        }

        var slug = DashesPattern().Replace(builder.ToString(), "-").Trim('-');
        return slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }

    [GeneratedRegex(@"\[([^\]]+)\]\((https?://[^)\s]+)\)")]
    private static partial Regex LinkPattern();

    [GeneratedRegex("-{2,}")]
    private static partial Regex DashesPattern();
}

/// <summary>
/// Roteiro de integração em PDF (ITG-06), no modelo único (ADR 0045 §1): a situação de hoje com a data e a hora de São Paulo, os passos numerados com a
/// situação, Marque/Não marque e o texto de cobrança. O cabeçalho do frame traz a empresa (razão social e CNPJ); o contato da empresa e o nome de quem baixou
/// não vão (o arquivo é repassado).
/// </summary>
public sealed class IntegrationRoadmapDocument : PdfDocumentFrame
{
    private readonly IntegrationRoadmapModel _model;

    public IntegrationRoadmapDocument(PdfFrame frame, IntegrationRoadmapModel model)
        : base(frame, new PdfDocumentHeader("Roteiro de integração: " + (model ?? throw new ArgumentNullException(nameof(model))).Integration)) =>
        _model = model;

    protected override void ComposeContent(IContainer container) => container.Column(col =>
    {
        var model = _model;
        col.Spacing(6);
        col.Item().Element(c => Fields(c, 2,
            ("Integração", model.Integration),
            ("Conta", model.Subject),
            ("Situação de hoje", model.Label),
            ("Situação em", PdfTheme.DateTime(model.GeneratedAt) + " (horário de Brasília)")));
        col.Item().Text(model.NextStep);
        if (model.Simulated)
        {
            col.Item().Text("Empresa de teste: a situação é simulada.").FontColor(PdfTheme.Muted);
        }

        col.Item().Element(c => Section(c, "Passos"));
        foreach (var step in model.Steps)
        {
            col.Item().BorderBottom(0.5f).BorderColor(PdfTheme.Surface).PaddingVertical(3).Row(row =>
            {
                row.ConstantItem(18).Text(step.Order.ToString(CultureInfo.InvariantCulture) + ".").SemiBold();
                row.RelativeItem().Column(text =>
                {
                    text.Item().Text(step.Text);
                    foreach (var detail in step.Details)
                    {
                        text.Item().Text(detail).FontSize(PdfTheme.SmallFontSize).FontColor(PdfTheme.Muted);
                    }
                });
                row.ConstantItem(130).AlignRight().Text(step.Situation).SemiBold();
            });
        }

        if (model.Mark.Count > 0)
        {
            col.Item().Element(c => Section(c, "Marque"));
            foreach (var line in model.Mark)
            {
                col.Item().Text("• " + line);
            }
        }

        if (model.DontMark.Count > 0)
        {
            col.Item().Element(c => Section(c, "Não marque"));
            foreach (var line in model.DontMark)
            {
                col.Item().Text("• " + line);
            }
        }

        if (model.ChaseText is { } chase)
        {
            col.Item().Element(c => Section(c, "Texto pronto para cobrar o banco"));
            col.Item().Background(PdfTheme.Surface).Padding(6).Text(chase);
        }

        if (model.Facts.Count > 0)
        {
            col.Item().Element(c => Section(c, "Funcionando"));
            foreach (var (label, value) in model.Facts)
            {
                col.Item().Text(label + ": " + value);
            }
        }

        col.Item().PaddingTop(6).Text("Este roteiro não traz chave, senha, client id, certificado nem dado de contato. Esses itens entram só pela tela do sistema.")
            .FontSize(PdfTheme.SmallFontSize).FontColor(PdfTheme.Muted);
    });
}

/// <summary>
/// "Baixar roteiro" (ITG-06): gera o PDF a partir do cartão da Central de quem baixa (<see cref="IIntegrationOverviewService.ForUserAsync"/>), então valem as
/// mesmas três camadas e o mesmo filtro por usuário do cartão. Sem o cartão, 404; no Inter, a conta precisa ser uma linha do cartão (conta 077 ativa do
/// próprio tenant), senão 404 (IDOR).
/// </summary>
public sealed class IntegrationRoadmapService(IIntegrationOverviewService overview, HelpCatalog help, TenantContextHolder tenant, PdfFrameFactory frames, IPdfRenderer renderer,
    TimeProvider clock)
{
    public const string RateLimitPolicy = "integration-roadmap-pdf";

    /// <summary>Gerar o PDF custa a Central inteira e o QuestPDF: 10 por minuto por usuário e empresa.</summary>
    public const int PerMinute = 10;

    public const string NotFoundMessage = "Roteiro não encontrado.";

    public async Task<Result<IntegrationRoadmapFile>> PdfAsync(string key, Guid? subjectId, CancellationToken cancellationToken = default)
    {
        if (!IntegrationRoadmapRules.Keys.Contains(key) || (subjectId is not null && key != IntegrationCatalog.Inter))
        {
            return Error.NotFound(Error.Codes.NotFound, NotFoundMessage);
        }

        var view = await overview.ForUserAsync(false, cancellationToken);
        var card = view.Cards.FirstOrDefault(c => c.Key == key);
        if (card is null)
        {
            return Error.NotFound(Error.Codes.NotFound, NotFoundMessage);
        }

        if (card.State == IntegrationCardState.Locked)
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, "Funcionalidade não liberada nessa versão do sistema.");
        }

        if (card.State == IntegrationCardState.Failed)
        {
            return Error.Unavailable("integration_status_unavailable", IntegrationOverviewRules.FailureMessage(card.Name));
        }

        IntegrationItem? item = null;
        if (key == IntegrationCatalog.Inter)
        {
            var accounts = card.Items.Where(i => i.SubjectId is not null).ToList();
            if (subjectId is { } id)
            {
                item = accounts.FirstOrDefault(i => i.SubjectId == id);
                if (item is null)
                {
                    return Error.NotFound(Error.Codes.NotFound, NotFoundMessage);
                }
            }
            else if (accounts.Count > 1)
            {
                return Error.Validation("bank_account_required", "Escolha a conta do Banco Inter: o roteiro é por conta.");
            }
            else
            {
                item = accounts.FirstOrDefault();
            }
        }

        var vocabulary = tenant.Resolved?.Vocabulary ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var document = IntegrationRoadmapRules.Localize(help.Find(card.HelpKey), vocabulary);
        var now = clock.GetUtcNow();
        var model = IntegrationRoadmapRules.Model(card, item, document, view.Simulated, now);
        var frame = await frames.CreateAsync(cancellationToken);
        var bytes = await renderer.RenderAsync(new IntegrationRoadmapDocument(IntegrationRoadmapRules.SafeFrame(frame), model), cancellationToken);
        return new IntegrationRoadmapFile(bytes, IntegrationRoadmapRules.FileName(key, item?.Name, BusinessTime.Today(clock)));
    }
}
