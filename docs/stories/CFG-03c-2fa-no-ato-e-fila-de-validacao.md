# CFG-03c — Fila de validação na Minha pauta e avisos

| Campo | Valor |
|---|---|
| ID | CFG-03c |
| Título | Quem valida é avisado do memorial de cálculo que está esperando (sino e Minha pauta), e quem pediu é avisado quando ele é validado |
| Tamanho | P |
| Entrega | 2 |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §9.2 · [revisão](../produto/configurador/05-revisao.md) §2 (E-1, E-5) e §4 · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §8 · [Telas](../produto/configurador/04-telas.md) §5, §6 e §7 · DSH-04 (Minha pauta) |
| Dependências | Entrega 1 (CFG-03a: marcação "Pedir validação" e validação com 2FA no ato; CFG-03b: botão no item do orçamento) |
| Bloqueia | CFG-E2 |
| Repositórios | ERP |
| Ordem | Entrega 2, independente das demais |

> **O nome do arquivo ficou o original.** O 2FA recente em liberar revisão e em validar passou para a Entrega 1 (CFG-01b e CFG-03a, revisão E-1), e a marcação "Pedir validação" com o filtro "Pedidas" também (CFG-03a e CFG-03b, revisão E-5). Esta história ficou só com os avisos e a Minha pauta. Na interface vale o vocabulário da revisão §4 ("Memorial de cálculo").

## User story
Como **responsável técnico**, quero **ser avisado quando um memorial espera a minha validação e ver essa fila na Minha pauta**, para **nenhum orçamento ficar parado por falta de aviso**; e como **vendedor**, quero **saber na hora que o memorial foi validado**, para **enviar o orçamento**.

## Contexto (conferido no código em 02/12/2026)
- A Minha pauta (DSH-04) é montada por fontes `IAgendaSource`, uma por módulo, com categorias declaradas (`AgendaCategory`: código, módulo, permissão, nível, rótulo). A Produção, por exemplo, declara `production.quality_pending`.
- Na Entrega 1, "Pedir validação" já grava `validation_requested_at` e `validation_requested_by` no memorial e a lista "A validar" tem o filtro "Pedidas", **sem aviso**. Validar já pede 2FA recente.
- A trava padrão do orçamento é "Antes de enviar" (revisão E-8), então o vendedor depende da validação para enviar: o aviso encurta essa espera.

## Critérios de aceite

### Aviso a quem valida
1. **Dado** um memorial "Sugestão a validar" e `configurator.configure`, **quando** clico "Pedir validação", **então**, além da marcação da Entrega 1, quem tem `configurator.approve` recebe a notificação no sino, com o link direto para o memorial; pedir de novo em menos de 1 hora não gera outro aviso (teste: integração).
2. **[Segurança]** O aviso leva só número, produto e link; nada de cliente, valor ou custo no texto; o destinatário sem acesso ao orçamento chega ao memorial, não ao orçamento (teste: integração do conteúdo da notificação).

### Aviso de volta
3. **Dado** a validação concluída, **quando** ela é gravada, **então** quem pediu recebe o aviso "Memorial validado", com o link de volta ao orçamento; se a Engenharia ajustou a lista ou definiu o produto, o texto diz "validado com ajustes: atualize o item" (teste: integração).
4. **Dado** um memorial cancelado ou recalculado depois do pedido, **quando** isso acontece, **então** o pedido pendente é limpo e a categoria da pauta deixa de contá-lo (teste: integração).

### Minha pauta
5. **Dado** a categoria nova `configurator.validation_pending` (módulo `configurator`, permissão `configurator.approve`), **quando** há memoriais com validação pedida, **então** a Minha pauta de quem valida mostra o item "N memoriais a validar", com os mais antigos primeiro e o link para a lista já no filtro "Pedidas" (teste: integração da fonte).
6. **Dado** memoriais em sugestão **sem** pedido de validação, **quando** a pauta é montada, **então** eles não entram: a pauta mostra o que alguém está esperando, e não todo cálculo salvo (teste: integração).
7. **[Regressão]** **Dado** o módulo `configurator` não liberado no tenant, **quando** a pauta é montada, **então** a categoria não aparece nem para o Proprietário, e as demais categorias são as de hoje (teste: integração da pauta com e sem o módulo).

### Padrão
8. Ajuda atualizada (`configurador-memorial.md`, `configurador-memoriais.md`, `comercial-orcamento-itens.md`); próximo passo depois de pedir a validação: "Voltar ao orçamento"; próximo passo do aviso de volta: "Atualizar o item" ou "Enviar o orçamento" (teste: cobertura de ajuda; Vitest).

## Regras de negócio e técnicas
- A fonte da pauta fica no módulo `Configurator` (`ConfiguratorAgendaSource`), sem referência nova entre módulos. O link para o orçamento no aviso de volta é montado com o `quote_item_id` de origem do memorial; quem resolve a rota é o front.
- Nenhuma coluna nova: as de pedido já existem desde a CFG-03a.
- Esta história **não** mexe em 2FA: as rotas de liberar revisão e de validar já estão na lista versionada das rotas com TOTP recente desde a Entrega 1.

## O que muda
- Fonte nova da pauta (`configurator.validation_pending`) e dois tipos de notificação (pedido e validado).
- Antirrepetição de 1 hora por memorial no aviso de pedido.

## Telas e estados
Sino, Minha pauta e os próximos passos dos avisos ([Telas](../produto/configurador/04-telas.md) §5, §6 e §7). Nenhuma tela nova.

## Plano de testes
- **Integração (Testcontainers):** pedir validação com antirrepetição, conteúdo do aviso, aviso de volta (com e sem ajustes), limpeza do pedido, fonte da pauta com e sem o módulo e só com pedidos.
- **Vitest:** próximos passos dos avisos.

## Fora do escopo
2FA no ato (já na Entrega 1) e 2FA no ato para liberar BOM e estrutura padrão (decisão separada). Aviso por e-mail ou WhatsApp. Prazo de validação com escalonamento. E2E (CFG-E2).

## Pontos em aberto
- **Quem valida não pode ser quem configurou?** Premissa: sem segregação obrigatória (em fábrica pequena é a mesma pessoa); o memorial guarda os dois nomes. Se o PO quiser, vira parâmetro do tenant.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§7, §9.2), da ADR 0059 §6.2 e do adendo da ADR 0008. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): título passa a "Fila de validação na Minha pauta e avisos"; o 2FA recente saiu para a Entrega 1 (E-1: CFG-01b e CFG-03a) e a marcação "Pedir validação" com filtro também (E-5: CFG-03a e CFG-03b); ficaram a notificação, o aviso de volta e a Minha pauta; a pauta conta só memoriais com validação pedida (§8.4); fechada a D-06; vocabulário de tela (§4). | Claude |

## Decisões da implementação (05/12/2026, premissa mais conservadora)
- **Quem pediu não é avisado do próprio pedido**, e quem valida não recebe o aviso de volta de si mesmo (fábrica pequena, mesma pessoa).
- **Antirrepetição de 1 hora** pela data do pedido anterior (`validation_requested_at`) mais a chave curta `cfg-req:{id}:{hora}` no `NotifyOnceAsync` (a chave nunca passa de 200 caracteres; não precisou de hash).
- **Link do aviso de volta:** o Comercial passou a expor `IQuoteItemOrigins.QuoteIdAsync` (aditivo); com o orçamento, o link é `/app/orcamentos/{id}`, sem ele (memorial avulso ou de projeto) é o memorial. O aviso de pedido sempre leva ao memorial.
- **Pedido limpo** em `ApplyCalculation` (recalcular, revisar) e em `Cancel`, no domínio; a validação mantém quem pediu (histórico) e a pauta só conta memorial em sugestão.
- **"Voltar ao orçamento"** depois de pedir a validação usa o histórico do navegador (não há rota item para orçamento); os próximos passos "Atualizar o item" e "Enviar o orçamento" do aviso de volta estão descritos na ajuda e levam ao orçamento pelo link.
- Sem coluna nova, sem endpoint novo, sem mudança de OpenAPI.
