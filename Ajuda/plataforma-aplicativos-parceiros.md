---
titulo: Aplicativos parceiros
rota: /plataforma/aplicativos-parceiros
aba:
padrao: true
modulo: plataforma
---

## Para que serve
Cadastrar os aplicativos de parceiros que podem conectar às empresas deste ambiente, acompanhar a situação de cada um e chegar ao que pede ação. Cada ambiente (o SaaS e cada ambiente dedicado) tem os seus aplicativos e as suas credenciais.

## Como usar
1. **Cadastrar** o aplicativo em **Novo aplicativo**. Ele nasce em **Rascunho**, sem credencial e sem empresa.
2. **Liberar para teste** e gerar a **credencial de teste**.
3. **Enviar para homologação** quando o parceiro terminar a integração.
4. Conferir o checklist na aba **Homologação** e **Promover a Homologado**, com o 2FA e uma observação do que foi conferido.
5. Gerar a **credencial de produção** e entregar o segredo ao parceiro por um canal combinado.
6. **Liberar para empresa**: o aplicativo passa a aparecer em Configurações → Integrações → Aplicativos dela.

## Situações
- **Rascunho**: cadastro em montagem. Só o rascunho que nunca saiu daqui pode ser descartado.
- **Em teste**: o parceiro está integrando com a credencial de teste.
- **Em homologação**: pede ação; confira e homologue ou volte para teste.
- **Homologado**: pode ganhar credencial de produção e ser liberado para empresas.
- **Suspenso**: pausado em todas as empresas. Os avisos ficam guardados até a volta.

## O que cada coluna diz
- **Aplicativo**: nome e logo (ou as iniciais).
- **Identificador** (`client_id`): o que o parceiro usa em toda chamada.
- **Situação**: o chip acima.
- **Empresas**: quantas empresas estão liberadas.

A lista põe na frente o que pede ação: **Suspenso** e **Em homologação**, depois por nome. A última chamada de cada aplicativo fica no detalhe, na aba **Empresas**.

## Para o parceiro
O guia do integrador, o OpenAPI `partner-finance-v1` para baixar e o changelog do contrato ficam públicos em `/developers`, no endereço desta plataforma (sem login e sem dado de empresa). Mande esse endereço ao contato técnico junto com a credencial de teste: ali estão a conexão, a idempotência, a fila de envio, o mapa de contas, a assinatura dos avisos, o ambiente de teste, os limites, os erros e o checklist de homologação.

## Perguntas frequentes
**Posso apagar um aplicativo?** Não. Só o rascunho que nunca saiu de Rascunho é descartado. Para tirar um aplicativo de uso, suspenda.
