# ITG-99 — Fechamento: E2E do Inter ponta a ponta com liberação e rodada completa (P)

- Situação: implementada (18/12/2026), aguardando revisão e merge. A rodada completa do CI está registrada em **Rodada completa**, abaixo.
- Dependências: LIB-01, LIB-02, ITG-02 a ITG-06 (todas na `main`).
- Regra do `CLAUDE.md`: E2E é por feature. No fechamento do marco, um E2E por fluxo principal e a rodada completa do CI (`workflow_dispatch`: E2E e
  carga) verde antes do deploy de homologação do marco.

## Critérios de aceite
1. Um E2E por fluxo principal:
   - (a) pedir a liberação da cobrança real → a plataforma aprova → ativar o aviso de pagamento;
   - (b) checklist marcando sozinho na Central: os passos de dentro mudam conforme o dado, um passo de fora é anotado e desfeito, e "Baixar roteiro"
     baixa um PDF.
2. A rodada completa do CI (`workflow_dispatch`) fica verde.

## Como ficou
- **Spec novo:** `src/Web/e2e/integration-hub.spec.ts`, nos projetos `desktop` e `celular` do Playwright (1280 px e 400 px). Usa o `mockApi` de
  `e2e/mock-api.ts`, como os outros E2E do front: backend em memória, sem rede do Inter, sem dado real e sem segredo no spec. As regras do servidor
  (pré-condições, impressão digital, anotação, PDF sem segredo) continuam nos testes de integração .NET com o fake do Inter.
- **(a) Liberação e aviso de pagamento**, na conta do Inter (`/app/configuracoes/integracoes/inter/{conta}`) e na fila da plataforma
  (`/plataforma/liberacoes`):
  1. antes da liberação, o diálogo "Ativar aviso de pagamento" mostra a liberação como pré-condição (texto da ITG-01) e não confirma;
  2. o bloco "Cobrança real" mostra as pré-condições atendidas; "Pedir liberação da cobrança real" só confirma com a ciência marcada; o servidor pede o 2FA
     de novo, o passo do código abre sozinho e o pedido é repetido com o token da prova; o bloco fica "Aguardando o BemAqui", pedido nº 7;
  3. o super admin vê o pedido "Pendente" na fila, com as pré-condições do momento, e aprova com o código do autenticador (o corpo leva só o `totpCode`);
     o pedido fica "Aprovado";
  4. de volta à conta, o bloco diz "Liberada"; "Ativar aviso de pagamento" confirma, pede o 2FA de novo e mostra o endereço completo uma única vez.
- **(b) Checklist na Central** (`/app/configuracoes/integracoes`, cartão do Banco Inter, expansor **Passos**). Os textos dos passos, o "Marque" e o
  "Não marque" vêm do arquivo real `Ajuda/configuracoes-integracoes-inter.md` (lido pelo spec), então mudar a ajuda sem acompanhar a tela quebra o E2E:
  1. sem credencial: a conta 077 aparece feita, credencial e teste a fazer, o pedido ao Inter "Fora do sistema", com "Como pedir no Inter" (link do
     Internet Banking e "Não marque");
  2. "Marcar como feito" → "Salvar anotação" grava a data de hoje na conta da linha (`PUT .../outside-steps/bank_request` com `bankAccountId`); o passo
     fica "Pedi ao Inter em dd/mm/aaaa" e a aprovação mostra "Pedido ao Inter há 3 dias úteis; o Inter informa até 30."; "Desfazer" chama o `DELETE` com
     a conta e o passo volta a "Fora do sistema";
  3. na tela da conta, salvar a credencial e testar a conexão; de volta à Central, credencial e teste aparecem feitos e os passos de fora aparecem feitos
     sem data e sem "Marcar como feito" (a credencial prova os três), sem nenhuma anotação nova;
  4. "Baixar roteiro" baixa o PDF com o nome dado pelo servidor (`Content-Disposition`), pedido com o `subjectId` da conta.
- **E2E que quebrou com a ITG-02:** `e2e/integrations.spec.ts`, "com aviso parado abre em Parados", ainda abria `/app/configuracoes/integracoes` e
  esperava ir para os Eventos. Desde a ITG-02 essa rota é a Central; o teste passou a abrir `/app/configuracoes/integracoes/eventos`, que continua indo
  sozinho para "Parados". Ele falhava nas rodadas noturnas desde 17/12.

## Lacunas
- **Sem dublê do Inter no E2E:** o E2E do front é sempre contra a API simulada no navegador (ADR 0009); o fake do Inter só existe nos testes de
  integração .NET (`ProductionReleaseTests`, `Settings.InterChecklistTests`, `Settings.IntegrationRoadmapTests`). O conteúdo do PDF é conferido lá
  (PdfPig); aqui, só o download, o nome e a conta.
- **Liberação fiscal (LIB-02) e checklists do fiscal, do Conecta e do WhatsApp:** fora dos dois fluxos principais pedidos; cobertos por Vitest e pelos
  testes de integração das stories.

## Pendências registradas (follow-up, prioridade baixa)
- **ITG-05:** a nota "Suspensa" do cartão do WhatsApp é montada a partir do texto pronto; e o passo "número ativo" conta mensagens de uma conexão antiga.
- **ITG-03 e ITG-04:** os dias úteis não descontam feriado; e o envio do certificado A1 não invalida o cache da Central (o passo aparece em até 30 s).

## Testes
- E2E: `e2e/integration-hub.spec.ts` (2 testes × desktop e celular) e a correção de `e2e/integrations.spec.ts`.
- Nenhum teste de unidade ou integração novo: os fluxos já estão cobertos nas stories do épico.

## Rodada completa
- (preenchido depois da rodada do `workflow_dispatch` no branch do PR)
