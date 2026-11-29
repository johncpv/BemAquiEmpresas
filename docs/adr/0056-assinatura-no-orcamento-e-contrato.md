# ADR 0056 — Assinatura (plano mensal) no orçamento e no contrato

- **Status:** Aceita (REC-01a, 28/11/2026). Pontos marcados "confirmar com o PO" seguem como decisão do maintainer até a revisão.
- **Contexto:** o PO (27/11/2026) pediu para vender plano mensal no orçamento: contrato só de mensalidade sem projeto; plano = item de Serviço recorrente; 1º mês cheio ou proporcional; reajuste por índice. A REC-01 foi dividida em 01a a 01f; esta ADR fixa o modelo que as próximas usam.

## Decisões
1. **Dono:** o Commercial é dono da assinatura (`commercial.quote_subscriptions` e `commercial.contract_subscriptions`); o Finance só cobra, pelo contrato público `Commercial.Contracts` (REC-01b). Sem projeto de módulo próprio: módulo de permissão `subscriptions` (view, edit, approve e a específica `cancel`) dentro das cinco camadas do Commercial.
2. **Plano:** item do Estoque do tipo Serviço com `items.is_recurring` (sem movimento de estoque). A linha do orçamento ligada a ele é "Assinatura": não é um quarto `kind`, continua `Service`, com quantidade 1 e o preço = mensalidade. As condições ficam em tabela própria, uma por linha; vários planos no mesmo orçamento viram várias assinaturas, cobradas por título próprio.
3. **Totais:** a mensalidade fica fora de `total_price`, `total_cost`, da margem e dos marcos. Os marcos fecham 100% do não recorrente; a tela e o PDF mostram "à vista/marcos" e "mensalidade" separados.
4. **Aprovação:** só planos → contrato (mesma numeração) sem projeto, sem orçado, sem marco e sem `ContractSigned`; misto → projeto e marcos como antes, e as assinaturas junto. Os planos congelam no snapshot (`subscriptions`, aditivo ao v1, ausente sem plano) e saem dos itens do snapshot, do projeto e do orçado.
5. **Início:** na aprovação (data de hoje), numa data (ativa na aprovação se já chegou; senão o job da REC-01b) ou num evento do projeto do contrato (entrega, aceite, conclusão de etapa; mesmas regras da EXE-05a). Ativa uma vez só (`Scheduled → Active`), idempotente; publica `SubscriptionActivated` sem dado pessoal.
6. **Conclusão do contrato:** sem projeto aberto e com todas as assinaturas `Ended`/`Cancelled`; contrato sem assinatura conclui como antes. Cancelar o contrato cancela a assinatura que não acabou (sem multa nem título nesta fase).
7. **Menu:** o módulo entra nos perfis com orçamento (Fábrica e Serviços) e em todos os planos, mas fica fora do menu (o painel é da REC-01f); as telas ficam no orçamento, no contrato e no item.
8. **Valores restritos:** as rotas de assinatura exigem `subscriptions.view`/`edit`; sem `view`, os planos saem do snapshot do contrato.

## Pendências (confirmar com o PO / jurídico)
- Dia de vencimento de 1 a 28; um título por plano; multa sugerida de 30% "a confirmar com o jurídico".
- Mensalidade sugerida pela tabela padrão do Catálogo (não existe tabela por cliente ainda); a sugestão pela ficha é da PRC-03.

## Consequências
- Konebras (Fábrica, sem item recorrente) não muda: tela, PDF, eventos e números iguais.
- REC-01b a 01f partem destas tabelas e do evento `SubscriptionActivated`.
