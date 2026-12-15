using System.Text.RegularExpressions;

namespace BemAqui.BuildingBlocks.Modules;

/// <summary>Áreas do dock (CLAUDE.md, Interface): todo módulo pertence a uma.</summary>
public static class ModuleAreas
{
    public const string Overview = "Visão geral";
    public const string Commercial = "Comercial";

    /// <summary>Área do varejo (PERF-03): recebe os módulos do PDV (Catálogo, Vendas e Caixa). Sem módulo, some do dock.</summary>
    public const string Store = "Loja";

    /// <summary>Estoque e Compras: "Fábrica" no perfil fábrica e "Retaguarda" nos demais (rótulo pelo vocabulário, ADR 0046 §6).</summary>
    public const string Factory = "Fábrica";
    public const string Financial = "Financeiro";
    public const string People = "Pessoas";
    public const string Dedicated = "Telas dedicadas";
    public const string System = "Sistema";

    public static readonly string[] All = [Overview, Commercial, Store, Factory, Financial, People, Dedicated, System];
}

/// <summary>Ações padrão (CLAUDE.md, camada 3). Ações específicas são snake_case e só existem com necessidade real (ADR 0003).</summary>
public static class StandardActions
{
    public const string View = "view";
    public const string Create = "create";
    public const string Edit = "edit";
    public const string Approve = "approve";
    public const string Delete = "delete";

    public static readonly string[] All = [View, Create, Edit, Approve, Delete];

    public static string Label(string action) => action switch
    {
        View => "Ver",
        Create => "Criar",
        Edit => "Editar",
        Approve => "Aprovar",
        Delete => "Excluir",
        _ => action,
    };
}

public sealed record ModuleAction(string Code, string Label, string Description);

/// <summary>Grupo sugerido pelo sistema (não criado sozinho): chave, nome, descrição e as permissões <c>modulo.acao</c> do catálogo.</summary>
public sealed record SuggestedGroup(string Key, string Name, string Description, IReadOnlyList<string> Permissions);

/// <summary>Um módulo do catálogo: o que o super admin libera, o grupo habilita e a ação marca.</summary>
public sealed record ModuleDefinition(
    string Code,
    string Name,
    string Area,
    int Phase,
    int Order,
    string Description,
    IReadOnlyList<string> Standard,
    IReadOnlyList<ModuleAction> Specific,
    string? ApproveMeaning = null)
{
    /// <summary>
    /// Módulo liberado só por exceção manual do tenant (ADR 0046, ADR 0059 §1): nunca entra em <c>plan_modules</c> nem em perfil de negócio.
    /// Plano novo não o recebe (<see cref="ModuleCatalog.PlanEligible"/>).
    /// </summary>
    public bool ManualOnly { get; init; }

    public IEnumerable<string> Actions => Standard.Concat(Specific.Select(s => s.Code));

    public bool HasAction(string action) => Actions.Contains(action, StringComparer.Ordinal);
}

/// <summary>
/// Fonte única dos módulos e ações (FND-06, ADR 0003 e ADR 0010 item 1). Lido pelo seed do tenant, pela policy de
/// permissão, pela matriz de grupos, pelo menu e pela ajuda. Permissão é sempre <c>modulo.acao</c>, em dois níveis.
/// </summary>
public static partial class ModuleCatalog
{
    private static readonly string[] Crud = [StandardActions.View, StandardActions.Create, StandardActions.Edit, StandardActions.Delete];
    private static readonly string[] CrudApprove = [StandardActions.View, StandardActions.Create, StandardActions.Edit, StandardActions.Approve, StandardActions.Delete];

    public static IReadOnlyList<ModuleDefinition> All { get; } =
    [
        new("dashboard", "Painel do proprietário", ModuleAreas.Overview, 4, 10, "Indicadores de caixa, margem e produção num só lugar.", [StandardActions.View], []),
        new("quotes", "Orçamentos", ModuleAreas.Commercial, 2, 20, "Orçamentos com custo e margem, até virar contrato.", CrudApprove,
            [new("view_cost", "Ver custo e margem", "Ver custo e margem do orçamento: composição, custo unitário, markup e margem (sigilo comercial, D7).")], "gerar o contrato"),
        new("projects", "Projetos", ModuleAreas.Commercial, 2, 30, "Contratos e projetos, com etapas e aditivos.", CrudApprove,
            [
                new("view_cost", "Ver custo e margem", "Ver orçado, custo lançado e margem do projeto (sigilo comercial, D7)."),
                // COM-09 (PO 15/11/2026, ADR 0003 adendo de 15/11/2026): edição direta do orçado, separada de editar o projeto e de aprovar aditivo.
                // Nenhum seed patch a concede: nasce só com o Proprietário, e o tenant concede a quem também tem "Ver custo e margem".
                new("edit_budget", "Editar custo orçado", "Editar custo orçado: informar ou corrigir o custo orçado do projeto por natureza, com motivo. Muda a margem orçada; exige também Ver custo e margem."),
                // EXE-01a (ADR 0003: segregação entre quem entrega e quem atesta o aceite). Sem seed patch: nasce só com o Proprietário, que delega
                // (ADR 0008). Está em TwoFactorActions: quem a tem precisa de 2FA no login.
                new("register_acceptance", "Registrar aceite do cliente", "Registrar aceite do cliente: registrar e desfazer o aceite do cliente no projeto de serviço; pode liberar parcela."),
                // EXE-04a: o consultor lança as próprias horas sem poder editar o projeto. O seed patch projects-log-time a concede à Engenharia do seed
                // (ADR 0016); grupo do tenant com projects.edit já lança para qualquer funcionário.
                new("log_time", "Lançar horas", "Lançar horas: lançar e corrigir as próprias horas nas etapas dos projetos de serviço, no prazo retroativo."),
                // INT-07b (ADR 0058 §6, ADR 0003): registrar contrato e projeto de serviço vindos de aplicativo parceiro, sem orçamento. Separada de criar projeto
                // e de aprovar orçamento. Sem seed patch: nasce só com o Proprietário, que delega (ADR 0008); só aplicativo parceiro a usa pela API.
                new("register_external", "Registrar contrato de aplicativo", "Registrar contrato de aplicativo: um aplicativo parceiro cria e atualiza contrato e projeto de serviço, sem orçamento, pela API."),
            ], "aditivos de contrato"),
        // PRC-01 (ADR 0055): política de preço e, nas próximas stories, ficha de custo e custo de referência. Ver = ver custo e margem (D7). Em todos
        // os perfis, aguardando configuração (fora do menu) até alguém com pricing.edit gravar a política.
        new("pricing", "Precificação", ModuleAreas.Commercial, 12, 35, "Política de preço: markup ou margem, impostos, comissão e despesas no preço, arredondamento e margem mínima.",
            [StandardActions.View, StandardActions.Edit], []),
        // REC-01a (ADR 0056): planos mensais vendidos no orçamento; o Commercial é dono da assinatura e o Finance cobra (REC-01b). Nos perfis com orçamento
        // (Fábrica e Serviços), fora do menu até existir a primeira assinatura. cancel é específica (segregação: quem cancela não é quem vende; REC-01e).
        new("subscriptions", "Assinaturas", ModuleAreas.Commercial, 12, 36, "Planos mensais vendidos no orçamento: condições, contrato e situação da assinatura.",
            [StandardActions.View, StandardActions.Edit, StandardActions.Approve],
            [new("cancel", "Cancelar assinatura", "Cancelar assinatura: encerrar a assinatura antes do fim, com a multa de rescisão do contrato.")],
            "reajuste e aditivo da assinatura"),
        new("parties", "Cadastros", ModuleAreas.Commercial, 1, 40, "Clientes, fornecedores e instaladores.", Crud, []),
        // CAT-01 (PDV, ADR 0046 e 0047): área Loja, só nos perfis de comércio; para a fábrica (Konebras) fica oculto. edit_price separa quem
        // cadastra de quem muda preço; view_cost guarda custo e margem.
        new("catalog", "Catálogo", ModuleAreas.Store, 10, 45, "Produtos à venda: código de barras, preço, categoria e grade.", Crud,
            [
                new("edit_price", "Alterar preço", "Alterar preço: mudar o preço de venda na tabela de preço; a versão da tabela sobe e o histórico guarda quem e quando."),
                new("view_cost", "Ver custo e margem", "Ver o custo médio do item e a margem sobre o preço de venda (sigilo comercial)."),
            ]),
        // VND-01 (Fase 10 do PDV): núcleo de vendas de todos os canais. Fica na área "Loja" (PERF-03). Fora do perfil Fábrica
        // (oculto para a Konebras). Aprovar = cancelar venda com pagamento capturado (estorno, rascunho C §7).
        new("sales", "Vendas", ModuleAreas.Store, 10, 46, "Vendas do balcão, da loja virtual e das OS, com pagamentos, baixa de estoque e recebíveis.", CrudApprove,
            [
                new("view_cost", "Ver custo e margem", "Ver o custo da baixa de estoque e a margem de cada venda."),
                // PDV-07 (revisão de segurança, LGPD, ADR 0003): CPF/CNPJ inteiro do consumidor. Nenhum seed patch a concede: nasce só com o Proprietário.
                new("view_customer_document", "Ver CPF/CNPJ do consumidor", "Ver o CPF ou CNPJ inteiro do consumidor no detalhe da venda; cada leitura fica na auditoria. Sem esta ação, o documento aparece mascarado."),
            ], "cancelar venda com pagamento capturado"),
        // PDV-01 (Fase 11, PRD do PDV §6.3): tela dedicada do caixa, na área "Loja"; só no perfil Comércio (oculto para a Konebras). Criar = vender.
        // As ações restritas abrem "Chamar supervisor" no balcão (PIN do supervisor, PP-11); manage_devices registra e bloqueia os aparelhos.
        new("pos", "Caixa (PDV)", ModuleAreas.Store, 11, 47, "Tela de venda do balcão nos aparelhos registrados da loja. Criar = vender.", [StandardActions.View, StandardActions.Create],
            [
                new("discount", "Desconto acima do limite", "Desconto acima do limite: dar desconto maior que o limite do operador definido na loja."),
                new("change_price", "Alterar preço na venda", "Alterar preço na venda: mudar o preço de um item no caixa, fora da tabela de preço."),
                new("cancel_item", "Cancelar item", "Cancelar item: tirar um item já registrado da venda em andamento."),
                new("cancel_sale", "Cancelar venda", "Cancelar venda: cancelar uma venda concluída no caixa (e a NFC-e, quando houver)."),
                new("return", "Devolução e troca", "Devolução e troca: receber mercadoria de volta e gerar vale-troca ou estorno."),
                new("cash_out", "Sangria", "Sangria: retirar dinheiro do caixa para o cofre."),
                new("cash_in", "Suprimento", "Suprimento: colocar dinheiro no caixa (troco)."),
                new("open_drawer", "Abrir gaveta sem venda", "Abrir gaveta sem venda: abrir a gaveta do caixa sem registrar venda; fica registrado."),
                new("skip_fiscal", "Vender sem NFC-e", "Vender sem NFC-e: concluir a venda só com cupom não fiscal numa loja que emite NFC-e."),
                new("manage_devices", "Registrar aparelhos", "Registrar aparelhos: registrar e bloquear os aparelhos (caixas) da loja; registrar pede a confirmação do código do aplicativo autenticador."),
            ]),
        // MKT-00a (ADR 0060 §1): contas de marketplace, conector por canal e, nas histórias seguintes, pedidos, estoque, preço e repasse. Área Loja, fora de todos
        // os perfis e de todos os planos (ManualOnly): liberado por empresa só por exceção manual (ADR 0046), como o conecta. view_buyer_data (LGPD) e ship
        // (etiqueta e endereço de entrega, U-3) nascem só com o Proprietário, sem seed patch; approve = confirmar o repasse e liberar publicação retida.
        new("marketplaces", "Canais de venda", ModuleAreas.Store, 12, 48, "Canais de venda conecta a sua conta de marketplace, traz os pedidos para o sistema e mantém estoque e preço.", CrudApprove,
            [
                new("view_buyer_data", "Ver dados do comprador", "Ver documento, nome completo e endereço do comprador de um pedido de canal; cada leitura fica na auditoria. Sem esta ação, o comprador aparece mascarado."),
                new("ship", "Imprimir etiqueta e corrigir o endereço de entrega", "Imprimir a etiqueta de envio e corrigir o endereço de entrega de um pedido de canal, com o documento do comprador ainda mascarado."),
                // MKT-06a (P6-01): publicar é oferta pública com preço. Nasce só com o Proprietário, sem seed patch; nunca vai a aplicativo conectado (ADR 0008).
                new("publish", "Publicar e encerrar anúncio", "Publicar anúncio a partir da ficha, enviar alterações, pausar, reativar e encerrar anúncio no canal. Criar e editar a ficha seguem com Editar."),
            ], "confirmar o repasse e liberar publicação retida") { ManualOnly = true },
        // MKT-01a (ADR 0060 §1, A-11, D-02): módulo do canal Mercado Livre. Só view e edit (o dono do provedor de avisos exige as duas); fora de todos os perfis e
        // dos planos (ManualOnly), liberado por empresa só por exceção manual. Sem item de menu: as rotas de negócio continuam exigindo as ações do marketplaces.
        new(MercadoLivreCode, "Mercado Livre", ModuleAreas.Store, 12, 49, "Liga a conta de vendedor do Mercado Livre aos Canais de venda.", [StandardActions.View, StandardActions.Edit], [])
            { ManualOnly = true },
        new("engineering", "Engenharia", ModuleAreas.Factory, 3, 50, "Estrutura de produto (BOM) e roteiros de fabricação.", CrudApprove, [], "liberar a BOM da OS e a estrutura padrão"),
        // PRD-05 (D6, ADR 0003 adendo de 21/10/2026): a decisão de qualidade sai da production.approve para a ação específica,
        // usável por PIN (ADR 0026 §2); a production.approve fica com a conclusão da OS e a aprovação de etapa.
        new("production", "Produção", ModuleAreas.Factory, 3, 60, "Ordens de serviço, Kanban, apontamentos e qualidade.", CrudApprove,
            [new("approve_quality", "Aprovar ou reprovar a qualidade", "Aprovar ou reprovar a qualidade: decidir a etapa de qualidade da OS, sem concluir a OS nem liberar parcela.")],
            "concluir a OS e aprovar etapas"),
        new("inventory", "Estoque", ModuleAreas.Factory, 3, 70, "Itens, saldos, reservas e movimentos.", CrudApprove,
            [new("adjust", "Ajustar estoque", "Lançar ajuste de inventário, que muda o saldo sem documento de origem.")], "ajuste de inventário"),
        // CMP-01 CA 1 (D8, ADR 0003 adendo de 21/10/2026, ADR 0024 §5): receber o pedido aprovado é ação própria, separada de pedir e
        // aprovar; usada na CMP-04. Concedível pela regra de delegação da ADR 0008.
        new("purchasing", "Compras", ModuleAreas.Factory, 3, 80, "Solicitações, cotações, pedidos e recebimento.", CrudApprove,
            [new("receive", "Registrar recebimento", "Registrar recebimento: dar entrada no estoque do que chegou de um pedido de compra aprovado.")], "pedido de compra dentro da alçada"),
        new("assets", "Patrimônio", ModuleAreas.Factory, 6, 90, "Bens, QR code e manutenção.", Crud, []),
        new("finance", "Caixa e pagamentos", ModuleAreas.Financial, 2, 100, "Contas a receber e a pagar, ordens de pagamento e fluxo de caixa.", CrudApprove,
            [new("pay", "Pagar", "Dar baixa de pagamento: registra a saída de caixa de uma ordem aprovada.")], "ordem de pagamento, dentro da alçada"),
        // FIS-02a (D12, ADR 0003 e 0008 adendos de 21/10/2026): fiscal.approve cancela ou inutiliza nota e ativa regra fiscal, reservada ao
        // Proprietário (só um membro dele concede; quem a tem precisa de 2FA); fiscal.import_incoming importa a nota de entrada (FIS-04a).
        new("fiscal", "Fiscal", ModuleAreas.Financial, 5, 110, "Notas fiscais de saída e de entrada.", [StandardActions.View, StandardActions.Create, StandardActions.Edit, StandardActions.Approve],
            [new("import_incoming", "Importar nota de entrada", "Importar nota fiscal de entrada: ler o XML ou o PDF da nota do fornecedor e dar entrada no recebimento.")],
            "cancelar ou inutilizar nota fiscal e ativar regra fiscal"),
        // CAD-04c1b (PO 22/10/2026, ADR 0003 adendo de 21/10/2026): o dado de saúde sai da hr.view_sensitive para a ação própria;
        // uma não implica a outra. A RH-01b usa a mesma ação para o atestado.
        new("hr", "RH", ModuleAreas.People, 6, 120, "Funcionários, cargos, ponto e folha.", CrudApprove,
            [
                new("view_sensitive", "Ver dados sensíveis", "Ver salário, documentos e dados pessoais protegidos pela LGPD."),
                new("view_health", "Ver dados de saúde", "Ver atestados e dados de saúde: o tipo Doença ou Acidente de trabalho dos afastamentos, com o motivo, e o atestado médico."),
            ], "ajustes de ponto, revisão da conta de salário e fechamento da folha"),
        // PNL-01a (D11, ADR 0003 adendo de 21/10/2026, ADR 0030 §4): kiosk.delete revoga a tela; criar e editar exigem também production.view.
        new("kiosk", "Painel da TV", ModuleAreas.Dedicated, 4, 130,
            "Painéis de fábrica na TV, sem login. Criar = gerar o link de uma tela (exige ver a produção). Excluir = revogar uma tela: desliga a TV na hora.",
            [StandardActions.View, StandardActions.Create, StandardActions.Delete], []),
        new("shopfloor", "App do operador", ModuleAreas.Dedicated, 3, 140, "Fila do operador e apontamento das etapas. Criar = apontar.", [StandardActions.View, StandardActions.Create], []),
        new("identity", "Usuários e acessos", ModuleAreas.System, 0, 150, "Usuários, grupos e permissões.", Crud, []),
        new("settings", "Configurações", ModuleAreas.System, 0, 160, "Parâmetros da empresa: segurança, numeração, IA e mais.", [StandardActions.View, StandardActions.Edit], []),
        // CFG-01a (ADR 0059 §1): configurador de produto. Fora de todos os perfis e de todos os planos (ManualOnly): liberado por empresa só por
        // exceção manual (ADR 0046). "configure" responde às perguntas e calcula sem alterar as regras; liberar a revisão e validar o memorial é
        // approve. Sem seed patch: nasce só com o Proprietário.
        new("configurator", "Configurador de produto", ModuleAreas.Factory, 12, 55,
            "Perguntas, tabelas e regras de cálculo que geram o memorial de cálculo e a lista de materiais de um produto sob medida.", CrudApprove,
            [new("configure", "Configurar", "Responder às perguntas de um configurador e calcular o memorial, sem alterar as regras.")],
            "liberar a revisão do configurador e validar o memorial de cálculo") { ManualOnly = true },
        // INT-01 (ADR 0052 §6 e 0053 §12): liga o ERP ao Conecta. Fora de todos os perfis, liberado por empresa só por exceção manual. Conectar,
        // autorizar e desconectar exigem settings.edit (Proprietário); conecta.edit (não reservada) é dos avisos e do segredo (INT-02).
        // INT-04 (ADR 0053 §5 adendo, ADR 0003): send_whatsapp é o escopo do aplicativo para os avisos do ERP pelo WhatsApp do Conecta (não há módulo
        // whatsapp). Sem seed patch: nasce só com o Proprietário, que autoriza o Conecta.
        new(ConectaCode, "Conecta", ModuleAreas.System, 12, 170, "Liga o ERP ao Conecta: vender, cobrar e avisar o cliente pelo WhatsApp.", [StandardActions.View, StandardActions.Edit],
            [new("send_whatsapp", "Mandar WhatsApp pelo Conecta", "Mandar WhatsApp pelo Conecta: permitir que o Conecta envie os avisos do ERP (cobrança, pedido) pelo WhatsApp da empresa.")]),
        // INT-06a-2 (ADR 0058 §4): aplicativos parceiros cadastrados pela plataforma. Fora de todos os perfis, liberado por empresa só por exceção manual
        // (ADR 0046), como o conecta; é o RequiredModule de todo aplicativo parceiro. Sem seed patch: o Proprietário o recebe como todo módulo liberado.
        // INT-18 (ADR 0003): set_limits muda o teto de baixas automáticas do aplicativo; nunca vai a aplicativo (ConnectedAppScopes). Só o Proprietário nasce com ela.
        new(PartnerAppsCode, "Aplicativos parceiros", ModuleAreas.System, 12, 175, "Liga o ERP a aplicativos parceiros homologados pela plataforma, com escopos e avisos próprios.",
            [StandardActions.View, StandardActions.Edit],
            [new("set_limits", "Alterar limites de baixa", "Alterar limites de baixa: ligar, desligar e mudar o teto de baixas automáticas do aplicativo (com 2FA).")]),
    ];

    /// <summary>Código do módulo dos aplicativos parceiros (ADR 0058 §4): o <c>RequiredModule</c> de todo parceiro vindo do catálogo.</summary>
    public const string PartnerAppsCode = "partner_apps";

    /// <summary>Código do módulo do canal Mercado Livre (MKT-01a): o <c>RequiredModule</c> do conector desse canal.</summary>
    public const string MercadoLivreCode = "marketplace_mercadolivre";

    /// <summary>
    /// Ações específicas que, como <c>*.approve</c> e <c>*.pay</c>, exigem 2FA no login de quem as tem (EXE-01a CA 26; regra
    /// <c>ApproverRequiresTwoFactorRule</c>): liberam dinheiro sem terminar em <c>.approve</c>.
    /// </summary>
    public static IReadOnlySet<string> TwoFactorActions { get; } = new HashSet<string>(StringComparer.Ordinal) { "projects.register_acceptance" };

    /// <summary>
    /// Código do módulo <c>conecta</c> (ADR 0053 §12): o das telas do Conecta no ERP (Integrações → Conecta, avisos de saída e WhatsApp) e o que o
    /// Conecta exige como <c>RequiredModule</c>. O de outro aplicativo vem da definição dele (<c>IAppDefinitions</c>), nunca desta constante.
    /// </summary>
    public const string ConectaCode = "conecta";

    /// <summary>
    /// Ações reservadas (ADR 0008): nunca concedidas a aplicativo conectado (<c>ConnectedAppScopes</c>) e que impedem o PIN (<c>PinProfile</c>). Fonte
    /// única; <c>*.approve</c> e <c>TwoFactorActions</c> somam-se a ela onde a regra pede.
    /// </summary>
    public static IReadOnlyList<string> ReservedActions { get; } = ["finance.pay", "hr.view_sensitive", "hr.view_health", "identity.edit", "settings.edit", "marketplaces.view_buyer_data"];

    /// <summary>
    /// Grupos que o sistema <b>sugere</b> e não cria sozinho (MKT-00o CA 2, U-3): a tela leva a Usuários e acessos com o grupo preenchido, e quem cria precisa ter
    /// as ações (ninguém concede o que não tem, ADR 0008). "Expedição": separa e despacha os pedidos dos canais, imprime a etiqueta e corrige o endereço de
    /// entrega, sem <c>marketplaces.view_buyer_data</c> (o documento do comprador segue mascarado).
    /// </summary>
    public static IReadOnlyList<SuggestedGroup> SuggestedGroups { get; } =
    [
        new("expedicao", "Expedição", "Separa e despacha os pedidos dos canais de venda: imprime a etiqueta e corrige o endereço de entrega, sem ver o documento do comprador.",
            ["marketplaces.view", "marketplaces.ship", "sales.view", "sales.edit", "inventory.view"]),
    ];

    /// <summary>Módulos que um plano novo recebe: todos, menos os de exceção manual (<see cref="ModuleDefinition.ManualOnly"/>, S-10).</summary>
    public static IEnumerable<ModuleDefinition> PlanEligible => All.Where(m => !m.ManualOnly);

    public static ModuleDefinition? Find(string code) => All.FirstOrDefault(m => string.Equals(m.Code, code, StringComparison.Ordinal));

    /// <summary>Permissão válida: <c>modulo.acao</c> com módulo e ação do catálogo. Três níveis nunca valem.</summary>
    public static bool IsKnownPermission(string permission)
    {
        ArgumentNullException.ThrowIfNull(permission);
        var parts = permission.Split('.');
        return parts.Length == 2 && Find(parts[0]) is { } module && module.HasAction(parts[1]);
    }

    public static IEnumerable<string> AllPermissions => All.SelectMany(m => m.Actions.Select(a => m.Code + "." + a));

    [GeneratedRegex("^[a-z][a-z0-9]*(_[a-z0-9]+)*$")]
    public static partial Regex SnakeCase();
}
