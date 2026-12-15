# INT-12b — Sandbox: banco e emissor simulados, marca d'água e rotas de simulação por recurso

| Campo | Valor |
|---|---|
| ID | INT-12b (segunda de três: [INT-12a](INT-12a-sandbox-empresa-de-teste.md), [INT-12c](INT-12c-sandbox-zerar-cota-fila.md)) |
| Título | Na empresa de teste, o banco e o emissor fiscal deixam de ser barrados e passam a ser **simulados** (sem rede); artefatos simulados impagáveis e com marca d'água; `ISandboxBank`; rotas `pay`, `overdue` e `statement-lines` |
| Tamanho | M |
| Status | [x] Done (implementada em 07/12/2026; PR aberto) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §14, §18 · ADR 0032 · ADR 0027 · [plano](../integracoes/api-financeira/00-plano.md) R11 · INT-12a |
| Dependências | INT-12a; INT-07b e INT-08a (título por `externalId` e cobrança); INT-14a só para `statement-lines` (CA 11) |
| Bloqueia | INT-17 (checklist conferido no sandbox), INT-99 |
| Repositórios | ERP |
| Ordem | junto da INT-08a (M2); o CA 11 pode ser entregue com a INT-14a |

## User story
Como **desenvolvedor de um parceiro**, quero **simular o pagamento e o vencimento de um título e a chegada do extrato**, para **testar a minha integração de ponta a ponta sem banco nem prefeitura**.

## Contexto (conferido no código em 03/12/2026, main fed11618)
A INT-12a deixou banco e emissor **barrados** na empresa de teste. Aqui eles viram simulados. A revisão adversarial (B1) mostrou que trocar a implementação da porta **não basta**, porque quem decide vem antes dela:

| Ponto | O que faz hoje | O que muda |
|---|---|---|
| `FiscalEmitterAccess.CurrentAsync` (`FiscalEmitterAccess.cs:25-53`) | Recusa antes de chegar à fábrica: `ApiKeyCipher` nulo, integração não ativa, `Allows(None, …)` do `fiscal_environment_allowed`, `BaseUrl` | Em empresa de teste devolve o `SimulatedFiscalEmitter` **antes** de olhar configuração, chave e ambiente (CA 6) |
| `BankIntegrationService.InterAccountAsync` (`:115`) | Exige `BankCode` 077 | Caminho próprio para a integração Simulada (CA 1) |
| `BankEffectGuard` (`:189`) | Decide o efeito pelo `Environment` e pelo `bank_production_allowed` | `Simulated` é permitido **só** em empresa de teste (CA 1) |
| `Open()` (`:163-168`) | Decifra a credencial com `!` | Para `Simulated`, não decifra nada (CA 1) |
| `BankEnvironment.Sandbox` · `FiscalEnvironmentAllowance.Homologation` | Chamam o Inter e o Emissor **de verdade** | Não são usados na empresa de teste |

Outros fatos: a chave de acesso da NF-e **não tem campo de ambiente** (o `tpAmb` fica só no XML); vários PDFs não passam pelo `PdfDocumentFrame` (`DanfePreviewDocument`, `TermsPdf`, `TabularPdfDocument`, `CashSessionReport`).

## Critérios de aceite

### Banco simulado
1. [x] **[Segurança]** **Dado** o pacote de exemplo (versão nova), **então** a "Conta de exemplo" passa a ser **"Banco simulado"**, com a integração gravada assim: `Provider = Simulated` (valor novo), `Environment = Simulated` (valor novo de `BankEnvironment`; **não** `Sandbox`, que é o do Inter), `BankCode` **`999`** (fictício), sem client id, segredo nem certificado. E os três pontos de decisão tratam o caso de forma explícita:
   - `InterAccountAsync` não é chamado para `Simulated`: há um caminho próprio (`SimulatedAccountAsync`), que não exige 077;
   - `BankEffectGuard`/`EffectsAllowed`: `Simulated` é permitido **se e só se** a empresa é de teste; **não** olha `bank_production_allowed`; Inter (`Sandbox` ou `Production`) continua **barrado** em empresa de teste (INT-12a CA 11);
   - `Open()` devolve "sem credencial" para `Simulated`, **sem decifrar** nada.
   Em **empresa real**, `Provider` ou `Environment` `Simulated` é recusado na gravação e tratado como integração desligada na leitura: o simulado nunca "paga" título de verdade.
2. [x] **Dado** uma empresa de teste, **então** `IBankBillingProvider` e `IBankStatementProvider` resolvem para `SimulatedBankBillingProvider` e `SimulatedBankStatementProvider`, e o estado fica em tabelas novas do Finance (`finance.simulated_bank_slips`, `finance.simulated_statement_lines`; migration aditiva de tenant, vazias em empresa real). `IInterApiClient` continua recusando.
3. [x] **[Segurança]** **Dado** um boleto simulado, **então** é **impagável e não parece um boleto pagável** (I12): código de solicitação `sim-…`; linha digitável do banco `000` com dígitos verificadores inválidos; **sem a imagem do código de barras (ITF)** e **sem QR Code**; no lugar do Pix copia e cola, o texto `SIMULADO-…` (não é um BR Code); PDF com a marca d'água do CA 8. Teste de unidade: a linha digitável e o texto do Pix são reprovados pelos validadores de verdade.
4. [x] **Dado** o serviço `ISandboxBank` (`PayAsync`, `ExpireAsync`, `AddStatementLinesAsync`), **então** o pagamento simulado percorre **o mesmo caminho do aviso do Inter**: muda o estado no simulador e chama o tratador do aviso, que reconsulta (o simulador) e baixa pelo `BankPaymentService`. `SandboxGuard.Require()` na primeira linha de cada método.
5. [x] **Dado** os resultados previsíveis (T8), **então**: valor do título terminado em `,91` → o banco recusa a emissão; `,92` → banco indisponível (o ERP tenta de novo). Documentados no guia.

### Emissor simulado
6. [x] **[Segurança]** **Dado** uma empresa de teste, **então** `FiscalEmitterAccess.CurrentAsync` devolve o `SimulatedFiscalEmitter` **antes** de conferir `ApiKeyCipher`, situação da integração, `fiscal_environment_allowed` (que continua `None`, pelo `CHECK` da INT-12a) e `BaseUrl`. Substitui a recusa `live_only` da INT-12a CA 12 **só para emitir, consultar e cancelar**; gravar chave e enviar certificado continuam recusados (o middleware da INT-12a CA 12 não muda). `EmissorFiscalHttpEmitter` continua recusando.
7. [x] **[Segurança]** **Dado** uma nota simulada, **então** não passa por verdadeira (I12):
   - a **chave de acesso tem o dígito verificador inválido** e o CNPJ do emitente fictício do pacote (a chave não tem `tpAmb`; não dá para marcar o ambiente nela);
   - o XML leva `<tpAmb>2</tpAmb>`, **não tem assinatura** e leva o marcador de simulação; série `999`; protocolo `SIM…`;
   - DANFE e PDF de NFS-e com "SEM VALOR FISCAL — AMBIENTE DE TESTE";
   - `UploadCertificateAsync` do simulado sempre falha; `GetAccountAsync` devolve a conta simulada, sem certificado;
   - total terminado em `,81` → rejeição simulada (código 999); `,82` → `fiscal_unavailable`;
   - os avisos `invoice.authorized` e `invoice.rejected` saem pelo caminho de produção.
   O CNPJ sintético do emitente é o mesmo conferido na INT-12a (O3).

### Marca d'água
8. [x] **[Segurança]** **Dado** qualquer PDF gerado numa empresa de teste, **então** leva a marca d'água "AMBIENTE DE TESTE" (ou "SEM VALOR FISCAL — AMBIENTE DE TESTE" nos fiscais). Como nem todo documento passa pelo `PdfDocumentFrame`, a garantia é por **varredura de todo `IDocument` do QuestPDF**:
   - a marca é aplicada no ponto único de renderização (`IPdfRenderer`), e não em cada documento;
   - teste de arquitetura: todo tipo que implementa `IDocument` em `src/` só é renderizado por esse ponto (chamada direta de `GeneratePdf` fora dele falha o teste), com a lista conferida: `DanfePreviewDocument`, `TermsPdf`, `TabularPdfDocument`, `CashSessionReport` e os que usam o `PdfDocumentFrame`;
   - teste de integração: renderiza um exemplar de cada tipo em empresa de teste e acha o texto da marca; em empresa real, não acha.

### Rotas de simulação
9. [x] **Dado** um título de teste aberto, criado pelo aplicativo, **quando** ele chama `POST /integration/sandbox/receivables/{externalId}/pay` (corpo opcional: `amount`, `paidOn`; padrão: saldo, hoje), **então** o `ISandboxBank.PayAsync` registra o pagamento e o título é baixado pelo caminho do aviso do banco, com `receivable.settled` saindo como em produção. Já baixado: 409 `receivable_already_settled`. De outro aplicativo ou inexistente: 404 igual. Escopo `finance.create`.
10. [x] **Dado** `POST /integration/sandbox/receivables/{externalId}/overdue`, **então** o vencimento passa para ontem e a rotina de vencidos roda para ele, com `receivable.overdue`. Não mexe no relógio do sistema.
11. [x] **Dado** `POST /integration/sandbox/statement-lines` (`accountKey`, linhas com data, valor com sinal e descrição; no máximo 200 por chamada) (**depende da INT-14a**), **então** as linhas entram no extrato simulado e são importadas pelo caminho do extrato por API. `accountKey` sem mapa: 422 `unknown_account_key`.
12. [x] **Dado** a nota fiscal, **então** **não há rota de simulação**: o emissor simulado resolve na hora, pelas regras do CA 7. A ADR 0058 §18 cita "simular … nota"; o adendo da INT-12a registra que isso é atendido pelo simulador, sem rota. Se a FIS-07 precisar de autorização demorada, a rota entra lá.
13. [x] **[Segurança]** **Dado** as rotas acima, **então** herdam tudo do grupo da INT-12a: 404 em empresa real antes do 403/503 e da autenticação (a varredura passa a cobri-las sem teste novo), `Idempotency-Key`, limite de taxa do sandbox e auditoria do tenant (`SandboxPaymentSimulated`, `SandboxOverdueSimulated`, `SandboxStatementLinesAdded`).

### Tela e prova
14. [x] **Dado** a empresa de teste, **então** os cartões "Indisponível no ambiente de teste" viram **"Banco simulado"** e **"Emissor simulado"** (somente leitura, com o que simulam e como forçar erro), e a faixa passa a dizer "Ambiente de teste — nada aqui é real. Boleto, nota e e-mail são simulados."
15. [x] **[Segurança]** **Dado** o `SandboxEgressTests` da INT-12a, **então** os fluxos de banco e de nota deixam de esperar a recusa e passam a **completar** (emitir boleto, pagar, cancelar, extrato, emitir e cancelar NF-e, emitir NFS-e), ainda sem nenhuma chamada aos falsos do Inter, do Emissor e do SMTP. As listas do teste de arquitetura ganham os simuladores.

## Contrato da API
| Rota | Escopo |
|---|---|
| `POST /integration/sandbox/receivables/{externalId}/pay` · `/overdue` | `finance.create` |
| `POST /integration/sandbox/statement-lines` | `finance.create` |

Sem código de erro novo além dos do recurso. O contrato `integration-v1` não muda.

## Regras de negócio e técnicas
- Simulado é implementação local, sem rede. Não é o sandbox do Inter nem a homologação da SEFAZ.
- Finance: simuladores e `ISandboxBank`. Fiscal: `SimulatedFiscalEmitter`. Nenhum módulo lê tabela de outro.
- Migration: só de tenant, aditiva (duas tabelas do Finance). Valores novos de enum gravados como texto: **ordem de deploy** igual à do `ReleaseWithdrawn` da INT-11 (o binário novo em todos os processos antes de gravar o valor; roteiro de volta em `docs/operacao/deploy.md`).
- Sem cor literal; nome de parceiro fora de `src/` e de `Ajuda/`.

## Ajuda
Atualizar `Ajuda/plataforma-empresa-de-teste.md`, a do Banco Inter e a da integração fiscal ("Banco simulado", "Emissor simulado", valores que forçam erro). `<Dica>` em "Banco simulado" e "Emissor simulado". Conteúdo para o guia (INT-16): as três rotas e os valores previsíveis.

## Segurança (resumo para a revisão)
| Risco | Controle | CA |
|---|---|---|
| Simulador nunca é alcançado, ou o real é alcançado, por decisão antes da porta | Os três pontos do banco e o `FiscalEmitterAccess` tratam a empresa de teste de forma explícita | 1, 6 |
| Simulado "pagar" título de empresa real | `Simulated` recusado e tratado como desligado em empresa real; `SandboxGuard`; rotas 404 | 1, 4, 13 |
| Credencial decifrada à toa | `Open()` não decifra para `Simulated` | 1 |
| Boleto, Pix ou nota simulados usados em golpe | Sem ITF e sem QR; linha e Pix inválidos; chave com DV inválido; XML sem assinatura; marca d'água | 3, 7, 8 |
| PDF que escapa da marca d'água | Marca no ponto único de renderização; varredura de todo `IDocument` | 8 |
| Chave ou certificado real aceito "porque agora simula" | Gravar chave e enviar certificado continuam recusados | 6 |

## Plano de testes
`--filter-class "*Sandbox*"` e as classes de boleto e de nota tocadas. **Um Docker por vez.**
**Integração:** integração Simulada emite sem decifrar; em empresa real é tratada como desligada; Inter continua barrado em empresa de teste; pagar pelo `ISandboxBank` baixa o título e solta o aviso; `,91` e `,92`; emissor simulado autoriza, rejeita, fica indisponível e cancela; XML sem assinatura e com `tpAmb` 2; as três rotas (felizes, 409, 404 de outro aplicativo, idempotência); `SandboxEgressTests` completando os fluxos; marca d'água em cada tipo de PDF.
**Unidade:** validadores reais reprovam linha digitável, Pix e chave de acesso simulados; `BankEffectGuard` (tabela: tipo de empresa × `Environment`).
**Arquitetura:** `IDocument` só pelo ponto único.
**Vitest:** cartões "simulado"; texto da faixa.
**Sem E2E** (INT-99, que roda no sandbox).

## Decisões técnicas tomadas
| # | Dúvida | Decisão | Por quê |
|---|---|---|---|
| T4 | Estado do banco simulado | Tabelas próprias no Finance | Precisa sobreviver a reinício e a mais de um processo |
| T8 | Forçar erro | Pelos centavos do valor | Não cria campo que só existe em teste no contrato de produção |
| T15 | Como marcar a integração simulada | `Provider` e `Environment` com o valor `Simulated`, `BankCode` 999 | `Sandbox` já significa o sandbox do Inter; 077 é do Inter |
| T16 | Onde pôr a marca d'água | No ponto único de renderização | Quatro documentos não usam o `PdfDocumentFrame` |
| T17 | Nota simulada | Chave com DV inválido; `tpAmb` só no XML | A chave não tem campo de ambiente |

## Decisões do PO

**Decididas em 03/12/2026: o PO aprovou todas as recomendações.**
| # | Dúvida | Recomendação | Se decidir o contrário |
|---|---|---|---|
| **P11** | Botão "Simular pagamento" na tela do boleto, só em empresa de teste | **Não agora**; a simulação é pela API | Incluir aqui |
| **P16** | `statement-lines` nesta história ou na INT-14a | **Na INT-14a**, como CA dela, com o contrato fechado aqui | Segurar a INT-12b até o M3 |

## Pontos abertos
- **O10 — renderização única:** conferir na implementação se todo PDF já passa pelo `IPdfRenderer`; os que chamam o QuestPDF direto precisam ser trazidos para ele.
- **O5 — evidência da homologação** (INT-17): ver a INT-12c.

## Fora do escopo
Sandbox do Inter e homologação da SEFAZ; relógio de teste; simulação pela tela (P11); rota de simulação de nota (CA 12); zerar, cota e fila (INT-12c).

## Change Log
- 07/12/2026: **implementada** (todos os CAs marcados [x]). Notas da implementação: (1) a marca d'água é sobreposta pelo qpdf do QuestPDF no `IPdfRenderer` (agora por escopo); (2) a lista do CA 8 conferida no código: `TermsPdf` não é `IDocument` (é a seção de termos dentro de documentos do frame), o do caixa é o `CashSessionPdfDocument` (do frame) e há um tipo fora do frame não citado, o `AssetLabelPdfDocument`; o teste de arquitetura fixa a lista real; (3) `statement-lines` entregue aqui (a INT-14a não trouxe a rota); (4) pagar título sem boleto simulado emitido responde 409 `receivable_not_editable`; (5) `receivable_already_settled` entrou no catálogo de códigos da API (aditivo, já previsto no plano).
- 03/12/2026: PO aprovou todas as recomendações.
- 03/12/2026: **criada na divisão da INT-12** (revisão adversarial, I14), Rascunho. Incorpora **B1** (o emissor simulado é devolvido pelo `FiscalEmitterAccess` antes da configuração; a integração Simulada tem `Environment` e `BankCode` próprios e os três pontos do banco a tratam sem decifrar) e **I12** (chave de acesso com DV inválido e `tpAmb` só no XML; boleto sem ITF e sem QR; marca d'água por varredura de todo `IDocument`). O CA 41 da versão única (sem rota de nota) virou o CA 12, com o registro no adendo da ADR.
