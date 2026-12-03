# INT-06b — Integrações: lista de aplicativos e página por aplicativo

| Campo | Valor |
|---|---|
| ID | INT-06b |
| Título | Configurações → Integrações passa a listar os aplicativos liberados para a empresa; cada aplicativo parceiro tem a sua página com conectar, consentimento com os escopos dele, eventos enviados, autorizar de novo e desconectar; a página do Conecta não muda |
| Tamanho | M |
| Status | Draft (aguarda a INT-06a e a revisão de UX) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §3 a §6 · [ADR 0053](../adr/0053-aplicativos-conectados.md) §9 e §10 · [INT-01](INT-01-aplicativos-conectados.md) CA 20 · [INT-02](INT-02-webhooks-de-saida.md) · ADR 0044 (layout) · [plano](../integracoes/api-financeira/00-plano.md) §4.1 |
| Dependências | INT-06a-2 |
| Bloqueia | INT-13, INT-15 |
| Repositórios | ERP |
| Ordem | 2 (marco M1) |

## User story
Como **Proprietário**, quero **ver os aplicativos disponíveis para a minha empresa e conectar cada um sabendo o que ele poderá fazer**, para **decidir com segurança quem acessa o meu financeiro e poder desligar a qualquer hora**.

## Contexto (conferido no código em 01/12/2026)
- Hoje Configurações → Integrações tem a página do Conecta (`/app/configuracoes/integracoes/conecta`), com pareamento, "Autorizar de novo", eventos enviados e "Desconectar" (INT-01 CA 20, INT-02, INT-04).
- O consentimento (`/oauth/authorize`) já mostra os escopos em português pelo `ConnectedAppScopes.Text` e pede o 2FA de novo.
- Não existe lista de aplicativos: a navegação leva direto ao Conecta.

## Critérios de aceite

### Lista
1. **Dado** `partner_apps.view` ou `conecta.view`, **quando** abro Configurações → Integrações, **então** vejo um cartão por aplicativo liberado para a empresa (o Conecta, se o módulo `conecta` está liberado; cada aplicativo parceiro, se `partner_apps` está liberado e o aplicativo foi liberado para o tenant), com logo, nome, descrição curta e a situação em chip: **Não conectado**, **Conectado** ("em dd/mm por Fulano"), **Suspenso** (com o motivo em linguagem simples) ou **Precisa autorizar de novo**.
2. **Dado** nenhum aplicativo liberado, **quando** a lista abre, **então** mostra o vazio "Nenhum aplicativo disponível para a sua empresa. Fale com o suporte do BemAqui."; carregando e erro ("Não consegui carregar os aplicativos. Tentar de novo") seguem o padrão.
3. **Dado** um aplicativo "Em teste" ou "Em homologação", **quando** o tenant é real, **então** o aplicativo não aparece; em tenant de teste aparece com o chip **Em teste**.
4. **Dado** um usuário só com `conecta.view`, **quando** abre a lista, **então** vê só o Conecta; só com `partner_apps.view`, só os parceiros.

### Página do aplicativo parceiro
5. **Dado** um aplicativo não conectado, **quando** abro a página dele (`/app/configuracoes/integracoes/aplicativos/{clientId}`), **então** vejo o que o aplicativo faz, a lista do que ele **vai pedir** em português (os escopos permitidos dele) e o botão **Conectar**, habilitado só para o Proprietário com `partner_apps.edit`; para os outros, desabilitado com o motivo "Só o Proprietário pode conectar um aplicativo."
6. **[Segurança]** **Dado** "Conectar", **quando** o Proprietário segue, **então** o fluxo é o da INT-01: intenção de 10 min e uso único, consentimento com a lista "Será concedido" e "Não será concedido porque você não tem", e **2FA de novo**; a volta é para a página do aplicativo com "Conectado".
7. **Dado** um aplicativo conectado, **quando** abro a página, **então** vejo: "Conectado em dd/mm por Fulano", validade ("Autorização vale até dd/mm"), escopos concedidos, a aba **Eventos enviados** (registro de entregas da INT-02, filtrado pelo aplicativo) e o botão **Desconectar**.
8. **Dado** o aplicativo ganhou escopo ou tipo de aviso que a conexão não tem, **quando** abro a página, **então** vejo "O {aplicativo} pode ganhar" com a lista e **Autorizar de novo** (regra da INT-04).
9. **[Segurança]** **Dado** "Desconectar", **quando** confirmo ("O {aplicativo} para de enviar e de ler dados agora. O que já entrou no ERP continua."), **então** a conexão é revogada, o aviso `app.disconnected` sai, a tela confirma "Desconectado" e oferece "Conectar de novo".
10. **Dado** conexão suspensa, **quando** abro a página, **então** o motivo aparece em linguagem simples (autorizador desativado, autorização vencida, aplicativo suspenso pelo BemAqui) com a ação que resolve.
11. **Dado** um `clientId` que não existe ou não está liberado, **quando** abro a rota, **então** vejo a tela de não encontrado, igual para os dois casos.

### Regressão e padrão
12. **Dado** a página do Conecta, **quando** abro, **então** rota, pareamento, textos e comportamento são os de hoje (teste Vitest existente sem alteração de expectativa).
13. **Dado** o módulo `partner_apps` não liberado, **quando** abro a rota de um aplicativo parceiro, **então** vejo a tela padrão `ModuleNotReleased`.
14. **Dado** a busca e o menu, **quando** `partner_apps` está fora de todos os perfis do tenant e sem exceção, **então** nada dele aparece (regra de módulo oculto, ADR 0046).

## Regras de negócio e técnicas
- Cliente TS gerado pelo Orval; nenhuma chamada `fetch` à mão.
- A lista vem de uma rota só (`GET /api/v1/settings/integrations/apps`), que já aplica as três camadas e a liberação por tenant.
- Logo do aplicativo: imagem do cadastro da plataforma, servida pelo ERP (nunca URL externa na tela).
- Nenhuma cor literal; chips pelos tokens de estado.
- Textos de escopo: a fonte é o `ConnectedAppScopes.Text`; escopos novos do contrato financeiro ganham texto próprio (plano §4.1).

## Telas e estados
- **Lista:** cartões, com os três estados.
- **Página do aplicativo:** cabeçalho com situação; abas "Visão geral" e "Eventos enviados". As abas "Mapa de contas" (INT-13) e "Saúde" (INT-15) entram depois.
- **Consentimento:** a tela `/oauth/authorize` existente, com o nome e o logo do aplicativo.

## Ajuda
- `Ajuda/configuracoes-integracoes.md` atualizada (a lista).
- `Ajuda/configuracoes-integracoes-aplicativo.md` nova, com as abas.
- `<Dica>` em "Escopos" e em "Autorizar de novo".

## Plano de testes
- Integração: lista por permissão e por liberação; aplicativo de teste oculto em tenant real; desconectar publica `app.disconnected`.
- Vitest: lista (três estados), página (não conectado, conectado, suspenso, pode ganhar), botão desabilitado com motivo.
- Sem E2E (fica na INT-99).

## Fora do escopo
- Cadastro do aplicativo e credencial (INT-11).
- Mapa de contas (INT-13) e saúde (INT-15).
- Mudar a página do Conecta.

## Pontos em aberto
- A página do Conecta entra na mesma rota `…/aplicativos/conecta` com redirecionamento da antiga, ou fica como está? Proposta: fica como está nesta story.

## Change Log
- 01/12/2026: criada (Draft), a partir da ADR 0058.
