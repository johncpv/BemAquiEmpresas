# BNK-04 — Conta de gateway: tipo de conta, saldo, extrato por arquivo e transferência para o banco

| Campo | Valor |
|---|---|
| ID | BNK-04 |
| Título | Tipo de conta "Conta de pagamento (gateway)" no cadastro de contas: entra no saldo, no fluxo de caixa e na conciliação; extrato por OFX ou CSV no modelo; repasse para o banco como transferência (par de lançamentos fora da DRE); sem banco, agência, Banco Inter, boleto nem pagamento |
| Tamanho | P |
| Status | Done |
| Requisitos | R-FIN-2 · R-FIN-8 · R-PRP-3 · API financeira de parceiro (ADR 0058, M3 "Caixa") |
| Dependências | Nenhuma (reaproveita CAD-05b, FIN-04, BNK-03a e BNK-03b) |
| Bloqueia | INT-14a (lote de liquidação diário conciliado com o extrato), SQD-00a |
| Ordem de execução | 11 |

## User story
Como **financeiro**, quero **cadastrar a conta do gateway de pagamento como conta financeira**, para **ver o saldo parado lá e conciliar o que ele repassa**.

## Critérios de aceite
1. **Dado** o cadastro de contas, **quando** escolho o tipo "Conta de pagamento (gateway)", **então** a conta entra no saldo, no fluxo de caixa e na conciliação (nenhuma consulta filtra por tipo; só Caixa tem contrato próprio do PDV).
2. **Dado** a conta, **quando** importo o extrato por arquivo (OFX ou CSV no modelo `data;descricao;valor;id`), **então** as linhas entram como no banco: mesma triagem de anexo (antivírus, extensão, magic bytes), mesmo lote com SHA-256 (arquivo repetido recusado), sem duplicar por id, aviso ao Proprietário e conciliação. O CSV vale só para conta de gateway; arquivo com linha fora do modelo é recusado inteiro. O OFX não confere banco e conta, que o gateway não tem.
3. **Dado** uma transferência do gateway para o banco, **então** é o par de lançamentos de sempre (sai de uma, entra na outra), fora da DRE.
4. **Dado** a conta de gateway, **então** não há integração de cobrança nem de pagamento: informar banco, agência ou conta é recusado (422); salvar integração com o Banco Inter, emitir boleto ou pagar pelo banco nela é recusado com `gateway_account_no_integration`; a conta com integração não vira gateway; a tela esconde essas opções.

## Decisões técnicas
- `BankAccountKind.Gateway` (coluna `kind` já é texto, sem migration). Linhas importadas por CSV usam `source = Ofx` ("importação por arquivo"), para manter as regras de segurança da conciliação sobre linhas de arquivo.
- `StatementCsvParser` devolve o mesmo `OfxStatement`; `ImportFileAsync` é o caminho único de OFX e CSV.
- Endpoint novo `POST /bank-accounts/{id}/statement-lines/import-csv` (`finance.edit`); `BankStatementView.accountKind`.

## Permissões, auditoria e ajuda
- As do cadastro de contas e do extrato (`finance.edit` para importar e salvar, `finance.view` para ver). Nenhuma ação nova. Auditoria: a do cadastro de contas e a dos lotes.
- Ajuda: `Ajuda/financeiro-contas.md` (rota `/app/financeiro/contas`, onde ficam as contas bancárias) e `Ajuda/financeiro-contas-extrato-banco.md`.

## Não faz
API de gateway nenhum; split.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 05/12/2026 | 1.0 | Implementada | Claude Code |
| 07/12/2026 | 1.1 | Teste de integração do repasse de ponta a ponta (saldo, extrato por arquivo dos dois lados, conciliação, caixa e DRE sem dupla contagem); backlog marcado | Claude Code |
