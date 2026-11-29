using BemAqui.BuildingBlocks.Modules;

namespace BemAqui.BuildingBlocks.Terms;

/// <summary>Texto sugerido por perfil (COM-10a CA 4): nunca vira modelo sozinho; "Usar esta sugestão" abre um modelo novo preenchido.</summary>
public sealed record TermsSuggestion(string Key, string Profile, string DocumentType, string Name, string Text);

/// <summary>Sugestões por perfil de negócio, todas "a revisar pelo jurídico" (backlog COM-10). Só os campos do tipo; validadas em teste.</summary>
public static class TermsSuggestions
{
    public static IReadOnlyList<TermsSuggestion> All { get; } =
    [
        new("factory-quote", BusinessProfileCatalog.Factory, TermsDocumentTypes.Quote, "Condições gerais de fornecimento",
            """
            # Condições gerais de fornecimento
            ## Objeto
            Fabricação e fornecimento dos itens deste orçamento para **{cliente}**, CNPJ/CPF {cnpj}, por **{empresa}**.
            ## Preço e pagamento
            Valor total de **{valor}**, pago assim: {marcos}.
            ## Prazo
            Prazo de entrega: {prazo_entrega}. O prazo conta a partir da aprovação e do recebimento do sinal, quando houver.
            ## Validade
            Este orçamento vale até {validade}. Depois disso, preço e prazo podem mudar.
            """),
        new("factory-contract", BusinessProfileCatalog.Factory, TermsDocumentTypes.Contract, "Contrato de fabricação, instalação e garantia",
            """
            # Contrato de fabricação, instalação e garantia
            ## Partes
            Contratante: **{cliente}**, CNPJ/CPF {cnpj}. Contratada: **{empresa}**.
            ## Objeto
            Fabricação, entrega e instalação dos equipamentos descritos neste contrato.
            ## Preço e pagamento
            Valor total de **{valor}**, pago assim: {marcos}.
            ## Prazo de entrega
            {prazo_entrega}. Atrasos causados pela obra, pela falta de liberação do local ou por pagamento em atraso suspendem o prazo.
            ## Instalação
            A instalação pode ser feita por empresa terceirizada, sob responsabilidade da contratada perante a contratante.
            1. A contratante entrega o local limpo, com acesso e energia.
            2. A contratada informa a data da instalação com antecedência.
            ## Garantia
            Garantia contra defeitos de fabricação e de instalação pelo prazo informado na proposta, a contar da entrega. A garantia não cobre mau uso, falta de manutenção ou intervenção de terceiros não autorizados.
            ## Disposições gerais
            Mudanças neste contrato só valem por aditivo assinado pelas partes.
            """),
        new("services-quote", BusinessProfileCatalog.Services, TermsDocumentTypes.Quote, "Proposta de adesão",
            """
            # Proposta de adesão
            ## Objeto
            Prestação dos serviços desta proposta para **{cliente}**, CNPJ/CPF {cnpj}, por **{empresa}**.
            ## Valores
            Implantação: **{valor}**, paga assim: {marcos}.
            Mensalidade: **{mensalidade}**, com fidelidade de {fidelidade}.
            ## Validade
            Esta proposta vale até {validade}.
            """),
        new("services-contract", BusinessProfileCatalog.Services, TermsDocumentTypes.Contract, "Contrato de prestação de serviços e assinatura",
            """
            # Contrato de prestação de serviços e assinatura
            ## Partes
            Contratante: **{cliente}**, CNPJ/CPF {cnpj}. Contratada: **{empresa}**.
            ## Adesão e implantação
            A implantação custa **{valor}**, paga assim: {marcos}.
            ## Assinatura
            Mensalidade de **{mensalidade}**, com fidelidade de {fidelidade}. O valor é reajustado uma vez por ano pelo índice deste contrato.
            ## Nível de serviço (SLA)
            - Atendimento em dias úteis, em horário comercial.
            - Chamado crítico respondido em até 4 horas úteis.
            - Disponibilidade mensal mínima de 99%, salvo manutenção programada avisada com antecedência.
            ## Proteção de dados (LGPD)
            A contratada trata os dados pessoais só para executar este contrato, como operadora, seguindo as instruções da contratante, com medidas de segurança adequadas e aviso em caso de incidente. Ao fim do contrato, os dados são devolvidos ou eliminados.
            ## Cancelamento
            O cancelamento pede aviso prévio por escrito. Antes do fim da fidelidade, vale a multa prevista na proposta.
            ## Disposições gerais
            Mudanças neste contrato só valem por aditivo assinado pelas partes.
            """),
    ];
}
