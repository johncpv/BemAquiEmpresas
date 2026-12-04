# CFG-03d — Especificação no PDF do orçamento e no contrato

| Campo | Valor |
|---|---|
| ID | CFG-03d |
| Título | A especificação do memorial de cálculo vira um bloco próprio do PDF do orçamento e do PDF do contrato; o snapshot do contrato guarda a raiz, a revisão e o hash do memorial vendido; na aprovação, o Comercial informa ao Configurador o projeto e o item do projeto |
| Tamanho | M |
| Entrega | 1 |
| Status | Done (em produção no SaaS e na Konebras em 04/12/2026, 69970c17) |
| Requisitos | [Plano do configurador](../produto/configurador/00-plano.md) §6 · [revisão](../produto/configurador/05-revisao.md) §2 (E-8, E-9), §4, §5 (A-4, A-10), §7 (S-5, S-7, S-9) · [modelo de dados](../produto/configurador/02-modelo-de-dados.md) §3 e §4 · [telas](../produto/configurador/04-telas.md) §5 · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §4 · ADR 0006 (chamada por contrato compartilha a transação) · stories COM-03, COM-04a, COM-10a |
| Dependências | CFG-03b |
| Bloqueia | CFG-04a |
| Repositórios | ERP |
| Ordem | 9 da Entrega 1 |

> **Texto de tela e de documento.** No código o nome continua `configuration`. Na interface e nos PDFs vale o vocabulário da revisão §4 ("Memorial de cálculo", "Especificação técnica", "Estimado").

## User story
Como **vendedor**, quero **que o orçamento e o contrato saiam com a especificação técnica do que foi configurado, sem eu redigitar**, para **o cliente assinar exatamente o que a Engenharia calculou e a fábrica saber depois o que foi vendido**.

## Contexto (conferido no código em 02/12/2026)
- **Não há campo de termos que sirva.** O `TermsDocumentTypes` declara uma lista de campos **estática e igual para todo tenant** (`{cliente}`, `{cnpj}`, `{empresa}`, `{valor}`, `{marcos}`, `{mensalidade}`, `{fidelidade}`, `{validade}`, `{prazo_entrega}`), e o valor de um campo no `TermsMarkup` é **texto de uma linha**. Um campo `{especificacao}` de várias linhas, condicionado ao módulo, não cabe: se sumisse com o módulo desligado, os modelos que o usam ficariam inválidos. Por isso a especificação é um **bloco próprio do documento**, fora dos termos (A-10).
- O PDF do orçamento é o `QuotePdfDocument`, montado do modelo `QuotePdf` (`Documents/QuotePdfModel.cs`, COM-03). O PDF do contrato é o `ContractPdfDocument`, montado por `ContractPdf.Build` a partir do contrato e do **snapshot** (`ContractDocumentService`), com teto de 300 linhas (`ContractPdf.MaxLines`).
- A aprovação (`QuoteApprovalService`) cria contrato, marcos, projeto, itens do projeto e orçamento por natureza **numa transação** e grava o snapshot `v1` pelo `ContractSnapshots` (aditivo: chaves novas opcionais já entraram antes, como `subscriptions`, `stages` e `executionKind`). O snapshot é `[AuditOnCreateOnly]` e só muda por aditivo.
- O `ProjectItem` guarda `QuoteItemId`, `Quantity`, `ItemId` e `RoutingTemplateId`.
- Pela ADR 0006, chamada síncrona por contrato participa da transação do chamador (um `TenantDbContext`); evento pelo outbox é para reação.
- A CFG-03b grava no item do orçamento a raiz, a revisão e o `result_hash` aplicados; a CFG-03a entrega o `validated_hash` e as colunas `project_id` e `project_item_id` do memorial.

## Glossário
- **Especificação:** as perguntas e os cálculos do configurador marcados "Aparece na especificação", com rótulo, valor e unidade.
- **Memorial vendido:** a raiz, a revisão e o hash do memorial que estavam aplicados ao item na aprovação.
- **Estimado:** medida de Engenharia que ficou no valor inicial.

## Critérios de aceite

### Regressão: sem memorial, documentos idênticos
1. **Dado** um tenant sem o módulo `configurator`, ou um orçamento sem item configurado, **quando** gero o PDF do orçamento, aprovo e gero o PDF do contrato, **então** os dois PDFs e o snapshot do contrato são **idênticos aos de hoje**: byte a byte no JSON do snapshot e no texto extraído dos PDFs onde já existe teste de retrato, sem bloco, sem chave nova e sem linha em branco a mais (teste: retratos existentes de `QuoteApprovalTests` e dos PDFs, antes e depois, no perfil `factory`).
2. **Dado** os modelos de termos existentes de qualquer tenant, **quando** esta história sobe, **então** continuam válidos: a lista de campos do `TermsDocumentTypes` **não muda** e não existe campo `{especificacao}` (A-10) (teste: unidade da lista de campos; regressão de `TermsMarkup`).

### PDF do orçamento
3. **Dado** um orçamento com item configurado, **quando** gero o PDF, **então** o item ganha o bloco **"Especificação técnica"**, logo abaixo da linha do item, com as linhas "rótulo: valor unidade" da especificação do memorial **aplicado** (a revisão gravada no item, e não a mais nova), na ordem do configurador; opção sai pelo rótulo da opção e sim/não por extenso (teste: integração com texto extraído do PDF).
4. **Dado** medidas "Estimado" na especificação, **quando** o PDF é gerado, **então** cada uma leva a marca "(estimado)" e o bloco termina com "N medidas são estimativas e serão confirmadas na visita técnica: …" (S-7) (teste: integração).
5. **Dado** o memorial aplicado **não validado**, **quando** o PDF é gerado, **então** o bloco leva "Especificação sujeita à validação técnica" e, junto ao preço do item, a linha **"Preço sujeito à validação técnica"** (E-8); com o memorial validado e aplicado, as duas linhas somem e o bloco diz "Validado por {nome} em {data}", com o registro profissional quando houver (teste: integração nos dois estados).
6. **Dado** o bloco, **quando** é montado, **então** o rodapé dele leva o **aviso de responsabilidade completo** do configurador (texto do tenant). O PDF **nunca** leva a lista de materiais, quantidade de material, custo, explicação nem constante técnica (teste: varredura do texto do PDF por código de item de material e por nomes de constante do configurador fictício).
7. **[Segurança]** **Dado** rótulos, opções, unidades e o aviso de responsabilidade (textos do tenant), **quando** vão para o PDF, **então** são tratados como texto puro, sem marcação interpretada, com tamanho limitado (rótulo até 80, valor até 120, aviso até 500) (S-9) (teste: unidade com rótulo contendo marcação e caracteres de controle).
8. **Dado** um orçamento com dois ou mais itens configurados, **quando** gero o PDF, **então** cada item tem o seu bloco; o total de linhas do documento respeita o teto do PDF, e acima dele a resposta é a recusa clara que o orçamento já usa (teste: integração com três itens).

### Snapshot e PDF do contrato
9. **Dado** a aprovação de um orçamento com item configurado, **quando** o snapshot `v1` é gravado, **então** o item leva a chave opcional `configuration` com `rootId`, `number`, `revision`, `resultHash`, `validatedHash` (nulo se a trava permitiu aprovar sem validar), a revisão do configurador e a especificação (rótulo, valor, unidade, `estimated`); item sem memorial não leva a chave (S-5) (teste: integração lendo o snapshot).
10. **Dado** o snapshot gravado, **quando** o memorial ganha revisão depois, **então** o snapshot **não muda**: ele é a prova do que foi vendido, e só um aditivo o altera (teste: integração revisando o memorial depois da aprovação).
11. **Dado** um contrato cujo snapshot tem `configuration`, **quando** gero o PDF do contrato, **então** cada item leva o mesmo bloco "Especificação técnica", montado **do snapshot** (nunca do memorial atual), com as marcas "(estimado)" e o aviso de responsabilidade; a contagem de linhas do contrato (`ContractPdf.Lines`) inclui as do bloco e respeita o teto de 300 (teste: integração com texto extraído; unidade da contagem).
12. **Dado** um contrato antigo, sem a chave, **quando** leio o snapshot ou gero o PDF, **então** tudo funciona como hoje (chave ausente = sem especificação) (teste: leitura de snapshot no formato anterior).
13. **[Segurança]** **Dado** a leitura do snapshot pela API, **quando** o usuário não tem `projects.view_cost`, **então** a chave `configuration` vem (é especificação, não custo) e nada de custo é acrescentado por ela (teste: integração).

### Projeto e item do projeto no memorial
14. **Dado** a aprovação, **quando** contrato, projeto e itens do projeto são criados, **então**, **na mesma transação**, o Comercial chama o contrato `IProductConfigurations.AttachProjectAsync(rootId, quoteItemId, projectId, projectItemId)` para cada item configurado, e o memorial passa a ter `project_id` e `project_item_id` (A-4). É chamada por contrato, e não evento: se falhar, a aprovação inteira desfaz (ADR 0006) (teste: integração conferindo o memorial depois da aprovação e o rollback com falha simulada).
15. **[Segurança]** **Dado** o `AttachProjectAsync`, **quando** o memorial da raiz não tem aquele `quoteItemId` como origem, **então** recusa (422) e a aprovação desfaz; o Configurador confere a origem gravada (teste: integração).
16. **Dado** o módulo `configurator` desligado e um item que tem memorial, **quando** a aprovação roda, **então** vale a trava da CFG-03b (recusa); com a trava em "Só antes da BOM", a aprovação segue, o snapshot leva a especificação já gravada no item e o vínculo com o projeto fica pendente, refeito por um job do tenant quando o módulo volta (teste: integração nos dois caminhos).
17. **Dado** o item do projeto criado, **quando** leio `IProjects.ItemsAsync`, **então** ele traz `ConfigurationRootId`, para a CFG-04a (teste: integração).

### Estados e ajuda
18. **Dado** a prévia do PDF no orçamento e no contrato, **então** os estados de carregando e erro são os de hoje; `Ajuda/comercial-orcamento-pdf.md` e a ajuda do contrato explicam o bloco, "(estimado)" e "Preço sujeito à validação técnica"; `<Dica>` em "Especificação técnica" no item do orçamento (teste: cobertura de ajuda).

## Regras de negócio e técnicas
- **Bloco de documento, não campo de termos.** A especificação é renderizada pelo `QuotePdfDocument` e pelo `ContractPdfDocument`. O `TermsMarkup` e a lista de campos ficam intocados.
- **A fonte do orçamento é o memorial aplicado; a do contrato é o snapshot.** Assim o PDF do contrato é reproduzível para sempre, mesmo com o módulo desligado depois.
- **Para montar o bloco do orçamento**, o Comercial lê a especificação pelo `IProductConfigurations.SpecificationAsync(rootId, revision)` (só rótulo, valor, unidade, `estimated`, situação e quem validou); com o módulo desligado o contrato responde vazio e o PDF do orçamento sai sem bloco, com a trava da CFG-03b impedindo o envio.
- **Para não depender do módulo no envio**, a especificação aplicada é também copiada para o item do orçamento em "Aplicar ao item" e "Atualizar o item" (`quote_items.configuration_spec`, jsonb sem custo), e é essa cópia que o snapshot congela.
- **Sem dado pessoal novo** além do nome e do registro profissional de quem validou, que já constam do memorial.

## O que muda
- **Coluna** (aditiva) em `commercial.quote_items`: `configuration_spec` (jsonb null). Em `commercial.project_items`: `configuration_root_id` (uuid null).
- **Snapshot do contrato `v1`:** chave opcional `configuration` por item (aditiva; ausente sem memorial).
- **Contrato** (`Configurator.Contracts`): `SpecificationAsync` (leitura) e `AttachProjectAsync` (escrita, recusa com o módulo desligado).
- **Documentos:** bloco "Especificação técnica" no `QuotePdfDocument` e no `ContractPdfDocument`; linha de preço sujeito à validação no orçamento; contagem de linhas dos dois.
- **Commercial:** `QuoteApprovalService` (snapshot e vínculo), `IProjects.ItemsAsync` devolvendo a raiz; job do tenant para refazer vínculo pendente.

## Telas e estados
Nenhuma tela nova. Prévia do PDF do orçamento e do contrato com o bloco; no item do orçamento, a `<Dica>` de "Especificação técnica".

## Plano de testes
- **Unidade:** montagem das linhas do bloco (tipos de pergunta, estimado, texto puro, limites), contagem de linhas dos dois PDFs, leitura de snapshot sem a chave.
- **Integração (Testcontainers):** `QuoteConfigurationDocumentsTests` com um configurador fictício: PDF do orçamento com memorial sugerido e validado, com estimativas, com dois itens; aprovação gravando snapshot e vínculo; PDF do contrato pelo snapshot depois de revisar o memorial; rollback da aprovação; módulo desligado; varredura do PDF.
- **Regressão:** retratos de PDF e de snapshot sem memorial; `QuoteApprovalTests`, testes de `TermsMarkup` e de `TermsDocumentTypes`.
- **Arquitetura:** referência do Comercial só ao `Configurator.Contracts`.

## Fora do escopo
- Um campo de termos por pergunta (`{config.chave}`) ou um campo `{especificacao}`: descartados (A-10).
- Comparar o memorial vigente com o vendido e avisar na BOM: **CFG-04a**. Fluxo de revisão pós-visita e aditivo: **CFG-04b** (Entrega 2).
- Checklist de Qualidade gerado da especificação: **CFG-04c** (Entrega 2).
- Especificação no PDF da OS, do romaneio e na API de integração.
- E2E: **CFG-E1**.

## Pontos em aberto
- **Cópia da especificação no item (`configuration_spec`).** Premissa: existe, para o snapshot e o PDF não dependerem do módulo ligado. A alternativa (ler sempre do Configurador) é mais simples e deixa o contrato sem especificação se o módulo for desligado antes da aprovação.
- **Texto do aviso em documento entregue ao cliente (D-14).** Premissa: o texto é do tenant, editável por configurador; a revisão jurídica é dele.
- **Vínculo pendente com o módulo desligado (CA 16).** Premissa: job do tenant refaz quando o módulo volta; a alternativa é exigir o módulo ligado para aprovar qualquer orçamento com memorial.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.2 | História criada na revisão independente (segurança, UX, arquitetura), separada da CFG-03b (E-9): especificação como bloco próprio dos PDFs, fora do `TermsMarkup` (A-10); snapshot com raiz, revisão e hashes do memorial vendido (S-5); vínculo com projeto e item do projeto por contrato, na transação da aprovação (A-4, ADR 0006); "(estimado)" (S-7); "Preço sujeito à validação técnica" (E-8); texto puro nos documentos (S-9). | Claude |
| 04/12/2026 | 1.0 | Implementada. Contrato `IProductConfigurations`: `SpecificationsAsync`/`SpecificationAsync` (só rótulo, valor, unidade, estimado, situação, validador e aviso; pendência vira "A definir pela Engenharia"), `AttachProjectAsync` (confere a origem gravada, 422, idempotente, sem gravar: compartilha a transação da aprovação), `GetForProjectItemAsync` e `SaveAsync` com origem projeto habilitado (projeto e item do projeto conferidos pela porta `IProjectItemOrigins`, implementada pelo Comercial). Colunas aditivas: `quote_items.configuration_spec`, `project_items.configuration_root_id` e `configuration_linked_at` (marca do vínculo; pendente = raiz sem data). Bloco "Especificação técnica" (texto puro, limpo e limitado) nos PDFs; snapshot `v1` com a chave opcional `configuration`; job horário `configuration-project-link` refaz o vínculo pendente. Decisões: a cópia do item nunca conta como validada (falha fechada: módulo desligado = "sujeita à validação técnica"); orçamento aprovado lê o PDF do snapshot; o teto de linhas do PDF do orçamento conta o bloco; a ajuda do PDF do orçamento e do contrato ficou nas abas "documentos" (não existe `comercial-orcamento-pdf.md`). | Claude |
| 04/12/2026 | 1.1 | Correções da revisão de segurança. (1) A leitura viva do memorial só vale quando o hash do cálculo dela é igual ao `AppliedResultHash` do item (não nulo); senão vale a cópia gravada na aplicação, que nunca conta como validada (memorial em sugestão recalculado na mesma revisão e clone de cópia, que nasce sem hash aplicado). O snapshot grava o `AppliedResultHash` do item. (2) LGPD: o snapshot do contrato guarda nome e registro do validador (documento técnico; base legal de execução de contrato, art. 7º V); **decisão: manter na anonimização**, mas declarar: a exportação do titular (usuário, pelo nome completo gravado no snapshot) lista os contratos em que ele validou o memorial e o plano de anonimização traz o item `Keep` "Contratos com a especificação validada: nome e registro do validador mantidos" (`commercial.contracts.snapshot`), no provedor do Comercial (dono da tabela). (3) O job do vínculo guarda tentativas e a última recusa em `project_items` (`configuration_link_attempts`, `configuration_link_refusal`, na migration `ConfiguratorCfg03d`), tenta os menos tentados primeiro e, após 24 tentativas (um dia de rodadas horárias), para e registra um aviso uma vez. (4) A recusa do vínculo na aprovação diz a sequência do item ("O item N tem um memorial que não pode ser ligado ao projeto: ..."). (5) A porta `IProjectItemOrigins` confere também que o projeto não está encerrado nem cancelado. (6) **Decisão:** `quote_items.configuration_spec` continua `[NotAudited]` (texto derivado, volumoso e repetido a cada aplicação); a trilha fica nos hashes aplicados (`applied_result_hash` e `applied_content_hash`, auditados) e no próprio memorial, que é auditado. | Claude |
