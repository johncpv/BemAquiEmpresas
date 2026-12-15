# COM-10a — Modelos de termos e condições: cadastro, editor, orçamento e contrato (com o congelamento)

| Campo | Valor |
|---|---|
| ID | COM-10a |
| Título | Cadastro de modelos de termos em Configurações (por tipo de documento e perfil de negócio, um padrão por tipo), editor com formatação simples e campos automáticos, escolha e ajuste no orçamento (termos do orçamento e cláusulas do contrato), congelamento na aprovação e saída no PDF |
| Tamanho | M |
| Status | Done |
| Requisitos | Backlog "Pós-go-live: melhorias", COM-10 e decisão do PO de 27/11/2026 ("editor com formatação simples e campos automáticos; congelam na aprovação") · PRD §5.4 (orçamento e contrato) · ADR 0006 (módulos) · ADR 0045 (modelo único de PDF) · ADR 0046 (perfis) |
| Dependências | COM-01a/b, COM-03, COM-04a, EXP-04, REC-01a (campos de assinatura) |
| Bloqueia | COM-10b (demais documentos) |

## Divisão (revisão de 29/11/2026)
A COM-10 ficou grande demais para uma story: o editor, o cadastro e o congelamento já são uma story M sozinhos, e cada documento de outro módulo (aditivo, pedido de venda, pedido de compra, cotação, OS de instalação e de manutenção) tem o seu PDF, a sua tela e o seu momento de congelar. Ficou assim:
- **COM-10a (esta):** o bloco de construção (modelo, editor, campos, sanitização, PDF), o cadastro em Configurações e os dois documentos do Comercial que nascem juntos: **orçamento** e **contrato**, com o congelamento na aprovação.
- **COM-10b:** aditivo, pedido de venda, pedido de compra, cotação de compra, OS de instalação e OS de manutenção, reaproveitando o mesmo bloco (cada módulo grava o próprio texto; ver Dev Notes).

## User story
Como **dono ou vendedor**, quero **escrever uma vez os termos e as cláusulas que uso nos orçamentos e contratos, com os dados do cliente entrando sozinhos**, para **mandar documentos completos sem digitar tudo de novo e sem correr o risco de o texto mudar depois que o cliente aprovou.**

## Critérios de aceite

**Cadastro de modelos (Configurações → Termos e condições)**
1. **Dado** `settings.edit`, **quando** crio um modelo, **então** informo tipo de documento (Orçamento ou Contrato nesta story), nome (até 120 caracteres, único por tipo), perfil de negócio (opcional, só os perfis do tenant; vazio = todos) e o texto; o modelo nasce na revisão 1 e cada alteração sobe a revisão.
2. **Dado** um tipo, **quando** marco um modelo como **padrão**, **então** o padrão anterior do mesmo tipo deixa de ser (um só padrão por tipo, garantido também por índice único parcial).
3. **Dado** um modelo, **quando** o excluo, **então** ele some da lista (exclusão lógica) e os documentos que já o usaram não mudam (cada documento guarda a própria cópia do texto).
4. **Dado** a tela, **quando** abro "Sugestões", **então** vejo os textos sugeridos para os perfis do tenant (fábrica: fabricação, instalação e garantia; serviços/software: adesão, assinatura, SLA e LGPD), marcados **"A revisar pelo jurídico"**, e "Usar esta sugestão" abre um modelo novo preenchido. **Nenhuma sugestão vira modelo sozinha.**
5. **Dado** `settings.view` sem `settings.edit`, **quando** abro a tela, **então** vejo os modelos só para consulta; sem `settings.view`, 403.

**Editor e campos automáticos**
6. **Dado** o editor, **quando** uso a barra, **então** tenho **Título**, **Cláusula** (numerada sozinha: 1., 2., 3.), **Negrito**, **Lista** e **Lista numerada**; o texto é gravado num formato simples de marcação (`#`, `##`, `**`, `-`, `1.`), nunca HTML.
7. **Dado** a lista de campos do tipo, **quando** clico num campo, **então** ele entra no cursor como `{campo}`. Campos: `{cliente}`, `{cnpj}`, `{empresa}`, `{valor}`, `{marcos}`, `{mensalidade}`, `{fidelidade}`, `{validade}`, `{prazo_entrega}`.
8. **[Segurança]** **Dado** um texto com campo desconhecido (`{senha}`), chave solta, negrito sem fechar, tag HTML (`<script>`, `<b>`, `<img …>`), caractere de controle ou mais de 20.000 caracteres, **quando** salvo (modelo ou documento), **então** 422 com a mensagem em PT-BR e a linha; nada é gravado.
9. **[Segurança]** **Dado** um valor de campo que contém marcação (cliente chamado `**ACME** {valor} <b>`), **quando** o texto é montado, **então** o valor entra como texto literal: não vira negrito, não expande campo e não vira HTML (o campo é trocado depois da leitura da marcação, e a tela e o PDF só desenham texto).
10. **Dado** o editor, **quando** digito, **então** a **prévia** ao lado (abaixo no celular) mostra o texto formatado: em Configurações com dados de exemplo; no orçamento com os **dados reais** do orçamento. Campo sem valor no documento (ex.: `{mensalidade}` sem plano) aparece como "—" e a prévia avisa "Sem valor neste documento: {mensalidade}".

**No orçamento**
11. **Dado** um modelo padrão do tipo Orçamento e/ou Contrato, **quando** crio um orçamento, **então** ele nasce com o texto do padrão (termos do orçamento e cláusulas do contrato). Sem padrão, nasce sem texto.
12. **Dado** um orçamento `Draft` e `quotes.edit`, **quando** abro a aba **Termos**, **então** escolho o modelo (o padrão vem sugerido), ajusto o texto e salvo; "Trocar modelo" substitui o texto só depois de confirmar ("Substituir o texto pelo modelo {nome}?"). Fora do `Draft`, a aba é só leitura.
13. **Dado** uma nova revisão ou uma cópia do orçamento, **quando** ela nasce, **então** leva os textos da origem.
14. **Dado** o PDF do orçamento com termos, **quando** gero, **então** sai a seção **"Termos e condições"** com o texto montado, depois das observações.

**Congelamento e contrato**
15. **Dado** "Aprovar e gerar contrato", **quando** aprovo, **então**, na mesma transação, os dois textos são montados com os dados daquele momento e **congelados**: os termos no orçamento aprovado e as cláusulas no contrato (com o modelo e a revisão de origem). Mudar o modelo, o cadastro do cliente ou o orçamento depois não muda o texto congelado.
16. **Dado** um contrato com cláusulas, **quando** abro a aba **Termos** ou baixo o PDF, **então** vejo as cláusulas congeladas (seção "Cláusulas" antes das assinaturas), só leitura, com o aviso "Mudança só por aditivo."
17. **[Regressão Konebras]** **Dado** um tenant sem nenhum modelo (a Konebras hoje), **quando** crio, aprovo e gero os PDFs do orçamento e do contrato, **então** nada muda: sem texto, sem seção nova nos PDFs, sem coluna preenchida.

**Segurança e auditoria**
18. **[Segurança]** O modelo é do tenant (banco do tenant); id de modelo inexistente ou excluído no orçamento → 422 "Escolha um modelo de termos ativo."; modelo de outro tipo → 422. Orçamento de outro tenant → 404 (padrão do módulo).
19. Toda alteração de modelo fica no histórico (`IAuditable`); o texto congelado do contrato é auditado só na criação.

## Permissões, eventos e tabelas
- **Permissões:** cadastro com `settings.view` e `settings.edit` (módulo `settings`, como os parâmetros comerciais); no orçamento, `quotes.view` e `quotes.edit`. **Nenhuma ação nova** no `ModuleCatalog` (o cadastro é configuração da empresa; quem escolhe e ajusta no documento é quem edita o documento).
- **Tabelas:** `shared.terms_templates` (nova, BuildingBlocks); `commercial.quotes` + `terms_template_id`, `terms_template_revision`, `terms_text`, `contract_terms_template_id`, `contract_terms_template_revision`, `contract_terms_text`, `terms_frozen`; `commercial.contracts` + `terms`, `terms_template_id`, `terms_template_revision`. Migration aditiva (colunas nulas).
- **Eventos:** nenhum.

## Telas e estados
- **Configurações → Termos e condições** (`/app/configuracoes/termos`): lista por tipo com chip "Padrão", perfil e revisão; vazio "Nenhum modelo ainda. Sem modelo, os documentos saem como hoje." com "Novo modelo" e "Ver sugestões"; carregando e erro com "Tentar de novo". Editor num painel com barra de formatação, campos clicáveis e prévia.
- **Orçamento → aba Termos:** duas seções ("Termos do orçamento" e "Cláusulas do contrato"), cada uma com o modelo, o editor e a prévia com dados reais; vazio "Sem termos. O PDF sai sem esta seção." com "Usar o modelo {padrão}" ou "Cadastrar modelo" (com `settings.edit`).
- **Contrato → aba Termos:** cláusulas congeladas, só leitura; a aba só aparece com cláusulas.
- **Celular:** barra de formatação rola na horizontal; prévia abaixo do editor; botões ≥ 44px.
- **Ajuda:** `configuracoes-termos.md`, `comercial-orcamento-termos.md`, `comercial-contrato-termos.md`; `<Dica>` em "Campos automáticos" e em "Cláusula".

## Plano de testes
- **Unidade (`TermsMarkupTests`):** leitura de cada bloco, numeração das cláusulas e listas, negrito, campo conhecido/desconhecido, chave solta, negrito sem fechar, HTML, controle, tamanho; valor com marcação entra literal (CA 9); campo sem valor vira "—" e entra na lista de faltantes; ida e volta do JSON congelado.
- **Integração (`TermsTemplateTests`):** criar, padrão único por tipo, excluir, nome repetido, campo desconhecido 422, sugestões só dos perfis do tenant, sem `settings.edit` 403 (regra própria: leitura com `settings.view`).
- **Integração (`QuoteTermsTests`):** orçamento nasce com o padrão; editar em `Draft`; 409/422 fora do `Draft`; modelo de outro tipo 422; prévia com dados reais; aprovação congela no orçamento e no contrato e mudar o modelo/cliente depois não muda; PDF com a seção; **regressão Konebras** (tenant sem modelo: textos nulos e o PDF igual ao de antes, comparado por texto).

## Tarefas
- [x] BuildingBlocks/Terms: catálogo de tipos e campos, `TermsMarkup` (validar, ler, montar, JSON), `TermsTemplate`, serviço, sugestões, rotas `/settings/terms-templates`
- [x] `TermsPdf` (QuestPDF) no modelo único
- [x] Commercial: colunas, prefill na criação, cópia na revisão/cópia, rotas `/quotes/{id}/terms`, congelamento na aprovação, PDF do orçamento e do contrato, aba no contrato
- [x] Migration aditiva
- [x] Front: tela de Configurações, editor reutilizável, aba Termos no orçamento e no contrato
- [x] Ajuda (3 arquivos) e `<Dica>`
- [x] Testes de unidade e integração

## Dev Notes
- **Onde mora (revisão de arquitetura):** o modelo é usado por vários módulos (Commercial, Sales, Purchasing, Production/Instalação), então mora no **BuildingBlocks** (`BemAqui.BuildingBlocks.Terms`), como os anexos e os webhooks: tabela `shared.terms_templates`, serviço `TermsTemplateService`, rotas em Configurações. Cada módulo **guarda a própria cópia do texto** na própria tabela (o orçamento em `commercial.quotes`, o contrato em `commercial.contracts`; na COM-10b, o pedido de compra em `purchasing.*` etc.) e lê o modelo só pelo serviço (`ForDocumentAsync`, `GetForDocumentAsync`), nunca pela tabela. Nenhum módulo lê tabela de outro; o BuildingBlocks não conhece nenhum módulo além do catálogo de tipos (como o `ModuleCatalog`).
- **Formato:** marcação mínima por linha (`# título`, `## cláusula`, `- item`, `1. item`, `**negrito**`, `{campo}`), lida por um analisador próprio que só reconhece isso. O resultado é uma lista de blocos (`TermsBlock`: tipo, número, trechos com negrito). A tela desenha os blocos como texto React (sem `dangerouslySetInnerHTML`) e o PDF com QuestPDF. O texto congelado é o JSON dos blocos já montados.
- **Campos:** trocados **depois** da leitura da marcação, trecho a trecho: o valor nunca é relido como marcação (CA 9). Lista fechada por tipo em `TermsDocumentTypes`; campo fora da lista é recusado no salvar.
- **Valores:** `{cliente}` razão social; `{cnpj}` documento do cadastro; `{empresa}` razão social da empresa; `{valor}` total do orçamento (à vista/marcos); `{marcos}` "30% (R$ 3.000,00) na assinatura do contrato; …"; `{mensalidade}` e `{fidelidade}` dos planos de assinatura (REC-01a; mais de um plano: separados por "; "); `{validade}` data; `{prazo_entrega}` "N dias corridos após a aprovação" ou "a combinar".
- **COM-10b:** os tipos novos entram no `TermsDocumentTypes` com os campos de cada um; cada módulo cria as próprias colunas e chama `TermsMarkup.Render` no momento de congelar (aprovação do pedido, emissão da OS).

## Fora do escopo
- Os documentos da COM-10b; assinatura eletrônica; versão do modelo com diff; texto do aditivo (COM-10b).

## Change Log
| Data | Autor | Mudança |
|---|---|---|
| 29/11/2026 | Claude (dev) | Story escrita a partir do backlog (COM-10) e dividida em COM-10a e COM-10b (ver "Divisão"). |
| 29/11/2026 | Claude (revisão de arquitetura) | Modelo no BuildingBlocks (`shared.terms_templates`), não no Commercial: Purchasing e Production também vão usar e não devem depender do Commercial. Contrato para os módulos = o serviço do BuildingBlocks + o analisador puro; cada módulo guarda o texto do seu documento na sua tabela. Congelado como JSON dos blocos montados (não como marcação), para o valor do campo nunca ser relido como marcação. |
| 29/11/2026 | Claude (revisão de segurança) | Allowlist por construção: o analisador só reconhece 5 marcações e o resto é texto; mesmo assim, tag HTML, caractere de controle e texto acima de 20.000 caracteres são recusados com 422 (defesa em profundidade e mensagem clara). Sem HTML em nenhum ponto: tela desenha texto, PDF desenha texto. Injeção de campo: troca depois da leitura e lista fechada por tipo. IDOR: modelo só do banco do tenant; orçamento pelo `EditableAsync` de sempre (404 de outro tenant); modelo de outro tipo recusado. Auditoria: `TermsTemplate` é `IAuditable`; colunas novas do orçamento entram no histórico; texto congelado do contrato com `[AuditOnCreateOnly]`. |
| 29/11/2026 | Claude (revisão de UX) | Editor de texto com barra (não um editor rico de terceiros): menos risco e funciona no celular; prévia ao vivo com dados reais no orçamento; aviso de campo sem valor; trocar modelo pede confirmação; estados de vazio/carregando/erro; ajuda e `<Dica>`. |
| 29/11/2026 | Claude (benchmark) | Omie: proposta com "modelos" e variáveis do cliente/valor no texto; Conta Azul: "termos e condições" e observações padrão por venda/orçamento, texto livre; Bling: observações e condições na proposta comercial, com texto padrão. Piso de mercado = texto padrão reutilizável por documento + variáveis + sair no PDF; a COM-10a cobre isso e vai além no congelamento na aprovação e nas cláusulas numeradas. (Levantamento de memória da documentação pública, sem acesso às contas.) |
| 29/11/2026 | Claude (decisão sem o PO, opção mais segura) | (1) Sugestões por perfil **não** são gravadas como modelos: ficam como "Usar esta sugestão", para a Konebras (e todo tenant) continuar sem texto até alguém escolher. (2) Um padrão **por tipo** (não por tipo e perfil); o perfil é etiqueta para organizar. (3) O orçamento leva **dois** textos: termos do orçamento (vão no PDF do orçamento) e cláusulas do contrato (congeladas no contrato), porque o contrato nasce na aprovação e não há outro momento de ajustar antes de congelar. (4) Cadastro com `settings.edit` (sem ação nova). (5) Campo sem valor sai "—" em vez de bloquear a aprovação. |
| 29/11/2026 | Claude (dev) | Implementada. Rebase sobre a main (EXE-06 e ATD-06a): conflitos só de "manter os dois" no `BemAquiDbContext`, no `Program.cs` e no `router.tsx`; o Designer da migration `TermsTemplates` foi alinhado ao snapshot depois do rebase (o `dotnet ef` local ficou bloqueado pelo Smart App Control após a queda de energia). A prévia usa o mesmo analisador do servidor (rota `POST .../preview`, só leitura). |
