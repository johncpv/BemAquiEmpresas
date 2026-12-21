# Revisão do PDV e da retaguarda de varejo (20/12/2026)

Pedido do PO depois de usar a demo do supermercado: tornar funcional, para uso real, a frente de caixa (`/pdv`) e a retaguarda do varejo (supermercado, loja, lanchonete, restaurante). Diretriz: **ajuste fino no que já existe**. Nada de tela nova, fluxo trocado ou módulo novo. O que pede mudança grande fica na lista "para depois".

Este pedido é exceção explícita à decisão de 16/12 (lacuna vista em demo vai para levantamento): aqui é para revisar **e** ajustar.

## 1. Resumo

O caixa já é maduro: leitor reconhecido em qualquer campo, `3*código`, pesável com 3 casas, espera, desconto, troca de preço, remoção e cancelamento com PIN do supervisor conferido no servidor, abertura com fundo de troco, sangria, suprimento, fechamento cego e tudo isso sem internet. O que o PO viu são arestas de uso, não falta de estrutura:

| # | O que o PO viu | Causa | O que fazemos | Story |
|---|---|---|---|---|
| 1 | Código de barras não aparece em Estoque → Itens | O código é do produto do catálogo; a lista de itens do estoque não o mostra nem busca por ele | Coluna "Código de barras" na lista, busca pelo código, e os códigos no cadastro do item com atalho para editar | PDV-17 |
| 2 | Caixa não achou "00611" (código MB00611) | O caixa só procura pelo código de barras; o código interno nem desce ao aparelho | Enter procura código de barras, depois PLU, depois código interno; trecho do código entra nas sugestões | PDV-17 |
| 3 | Só apita quando não acha | Só existia o som de erro | Bip curto e agudo a cada item lançado; som grave e duplo no erro; liga e desliga por aparelho | PDV-16 |
| 4 | Sem tela cheia | Não havia o botão | Botão "Tela cheia" na barra do caixa (sai pelo botão ou segurando o Esc); a preferência fica no aparelho | PDV-16 |
| 5 | "Pede para baixar um aplicativo" | É o aviso "O navegador pode apagar dados deste caixa. Instale o aplicativo.", fixo no topo, sem botão e sem explicar | Aviso vira uma linha discreta com "Instalar" (um clique) e "Agora não"; a instalação também fica em Ajustes | PDV-16 |
| 6 | Gestão do caixa (abrir, fechar, sangria, cancelamento com supervisor, ver caixas abertos) | Funciona, com buracos de operação e de visibilidade (seção 4) | Ajustes finos e testes que faltavam | CX-04 |

## 2. Benchmark curto

Fonte: `docs/pdv/00-benchmark-mercado.md` e `docs/demo/01-lacunas-por-ramo.md` (pesquisa de 14/12/2026), mais o comportamento comum das frentes de caixa de supermercado no Brasil (Hiper, Omie PDV, SysPDV, Linx, GDOOR, MarketUP, VR, Bluesoft). Os itens abaixo são conhecimento de domínio, não página de fornecedor: **a confirmar com um lojista** antes de usar em material de venda.

| Prática comum da frente de caixa | Temos? |
|---|---|
| Bip a cada item registrado e som diferente no erro | Faltava o bip de sucesso → PDV-16 |
| Foco sempre no campo de leitura; leitor funciona com o cursor em qualquer lugar | Sim (PDV-02) |
| Quantidade antes do código (`3*código` ou tecla de multiplicar) | Sim |
| Busca por código de barras, código interno, PLU e descrição | Faltava código interno e PLU no Enter → PDV-17 |
| Teclas de função para tudo (F2 a F11) | Sim |
| Tela cheia ou atalho que abre o caixa como programa | Faltava o botão → PDV-16; instalado como aplicativo, abre em janela própria por ícone na área de trabalho |
| Cancelar item e cancelar cupom com senha do fiscal de caixa | Sim (PDV-04): último item livre (configurável por loja), o resto com permissão ou PIN do supervisor |
| Abertura com fundo de troco, sangria, suprimento, fechamento cego | Sim (CX-01 a 03) |
| Fiscal fecha o caixa de quem foi embora | Faltava → CX-04 |
| Retaguarda vê caixas abertos, quebras, sangrias e cancelamentos | Sim, com lacunas de visibilidade → CX-04 |
| Código de barras visível e pesquisável no cadastro | Só na tela de Produtos; faltava em Itens → PDV-17 |
| Consulta de preço sem lançar | Não. Para depois (seção 6) |
| NFC-e, TEF, balança, etiqueta de balança e de gôndola | Frentes próprias já planejadas (NFCE, PAG-03, IMP-04 a 06, CAT-04). Fora desta revisão |

## 3. Decisão sobre "baixar o aplicativo" e tela cheia

O aviso que o PO viu não é propaganda: sem instalar, o Chrome pode apagar os dados guardados no aparelho quando o disco enche, e com eles vendas feitas sem internet que ainda não subiram. Instalado, o caixa ganha armazenamento garantido, ícone na área de trabalho (os "dois cliques" que o PO sugeriu) e janela própria, sem barra de endereço.

Decisão:
- **Instalar é recomendado, nunca obrigatório.** O aviso deixa de ser uma faixa fixa e passa a ser uma linha com o motivo em linguagem simples, o botão **Instalar** (abre a instalação do próprio navegador, um clique) e **Agora não** (some até o próximo dia). O convite automático do navegador é suprimido: instalar só sob demanda.
- **Ajustes do caixa** ganha "Instalar como aplicativo" (quando o navegador permite) e o liga-desliga do som.
- **Tela cheia** é um botão na barra do caixa, ao lado de Ajustes. Sai pelo mesmo botão ou segurando o Esc. O navegador só entra em tela cheia depois de um clique, por regra dele; por isso, se o aparelho ficou em tela cheia da última vez, o primeiro toque na tela volta a ela.
- F11 continua sendo "Trocar preço" (já está na ajuda e no treino dos operadores); não reaproveitamos a tecla.

## 4. Gestão do caixa

Auditoria do código e dos testes em 20/12. O servidor **não confia no aparelho**: toda remoção, desconto, troca de preço e cancelamento é refeita no servidor quando sobe; aprovação de supervisor é presa à loja, ao caixa, à venda, à linha, ao operador, aos valores ao centavo, vale 10 minutos e uma vez só. O que não fecha cai em Loja → Pendências (quarentena).

| Fluxo | Situação | Onde se vê na retaguarda | Prova | Ajuste |
|---|---|---|---|---|
| Abrir o caixa com fundo de troco | Funciona | Loja → Caixas | `PosTests.Cash` (uma sessão por caixa, fundo zero), `cash-session.test` | — |
| Fechamento cego, contagem e quebra | Funciona | Loja → Caixas (esperado e quebra só para quem aprova) | `PosTests.Closing`, `CashClosingUnitTests`, `CashCountScreen.test`, E2E `pdv-caixa` | — |
| Reabrir pela retaguarda | Funciona | Loja → Caixas → Reabrir | `PosTests.Closing`, `cash-session.test` | — |
| Turno abandonado (operador foi embora sem fechar, ou aparelho trocado) | **Faltava**: ninguém fechava, nem no caixa nem na retaguarda. **Resolvido na PDV-18** (decisão do PO de 21/12, ADR 0065) | Loja → Caixas → **Encerrar turno** (quem aprova vendas); no caixa, **Encerrar turno com o supervisor** (PIN, contagem cega e motivo); a aprovação em Loja → Aprovações | `PosTests.EndShift`, `cash-session.test`, `CashArea.test`, `EndShiftForm.test` | PDV-18: aprovação presa ao turno e a um evento; aprovação presa também à contagem; quem abriu não encerra nem pede; todo encerramento por outra pessoa vai à conferência e quem encerrou não aprova (exceto o Proprietário); o aparelho novo não abre turno por cima do aberto |
| Sangria e suprimento | Funciona | Detalhe do turno em Loja → Caixas | `PosTests.Cash`, `PosTests.Sync`, `CashArea.test` | CX-04: teste do servidor recusando quem não tem a permissão |
| Aviso de sangria e teto de dinheiro | Funciona no aparelho | Loja → Lojas e caixas | `cash-session.test`, `CashArea.test` | Teto conferido também no servidor: para depois |
| Remover item (último livre, os outros com permissão ou supervisor) | Funciona | Trilha da venda | `PosSyncUnitTests`, `PosTests.Sync`, `sale-register.test` | CX-04: teste de integração do operador sem permissão; quem autorizou e o motivo na trilha |
| Diminuir a quantidade de linha antiga | Funciona com ressalva: recusava e mandava chamar o supervisor, sem abrir o pedido | Trilha da venda | `sale-register.test` | CX-04: abre "Chamar supervisor" direto |
| Cancelar venda concluída com PIN do supervisor | Funciona | Loja → Aprovações, detalhe da venda, aviso ao Proprietário | `PosTests.Supervisor` | CX-04: teste da recusa sem `pos.cancel_sale` |
| Quem liberou fica auditado | Funciona com ressalva: sem o número da venda nas aprovações; sem quem autorizou quando não houve PIN | Loja → Aprovações | `PosTests.Supervisor` | CX-04: número e link da venda; autorizador e motivo na trilha |
| Ver caixas abertos agora | Funciona com ressalva: o card não dizia quem | Início → Caixas abertos; Loja → Caixas | `VendasDaLoja.test` | CX-04: operador e desde quando no card; filtro de período em Caixas |
| Histórico de turnos com diferença | Funciona | Loja → Caixas, CSV e PDF | `PosTests.Closing` | — |
| Lista única de sangrias de todos os turnos | Falta | Só dentro de cada turno | — | Para depois (tela nova) |
| Lista de descontos dados dentro do limite | Falta | Só por venda | — | Para depois (tela nova) |
| Descartar a venda inteira antes de pagar | Funcionava **sem pedir permissão**. **Resolvido na PDV-19** (decisão do PO de 21/12): com mais que o último item lançado, pede o PIN do supervisor | Loja → Aprovações (tipo "Descarte de venda") e Loja → Pendências (contagem por operador e descartes sem aprovação) | `PosTests.Discard`, `PosSyncUnitTests`, `sale-register.test` | PDV-19: aprovação presa à venda e ao total, um evento só |

A situação final de cada linha, com o número do PR, está na seção 8.

Prova em ambiente real: o laboratório do supermercado exige registrar o aparelho com login completo e código do autenticador, o que não dá para automatizar daqui sem credencial de pessoa. A prova ficou nos testes de integração (servidor de verdade com PostgreSQL) e nos testes de tela. Roteiro manual de conferência na seção 9.

## 5. O que entra agora

Uma story por PR, registradas em `docs/PDV/05-backlog.md`:

- **PDV-16 — Som, tela cheia e instalação sob demanda no caixa.** Só front do caixa.
- **PDV-17 — Achar o produto: código de barras na retaguarda e código interno no caixa.**
- **CX-04 — Gestão do caixa: supervisor na quantidade, auditoria na retaguarda e testes de permissão.** Com revisão de segurança independente.

## 6. Para depois (não entra agora)

Ordenado pelo que mais pesa na operação de um mercado:

1. **Consulta de preço** sem lançar o item (tecla própria). Pequena, mas é função nova.
2. **Lista única de sangrias e suprimentos** e **lista de descontos** na retaguarda. Telas novas.
3. **Recontar com o supervisor** no próprio caixa, sem reabrir pela retaguarda (pendência já anotada na CX-02).
4. **Supervisor faz a sangria** quando o operador não tem a permissão (hoje o operador recebe o aviso e depende de alguém com a permissão entrar).
5. **Teto de dinheiro conferido no servidor** (hoje só o aparelho bloqueia).
6. **Etiqueta de balança lida no caixa** (EAN-13 com peso ou preço embutido): já é a IMP-04, prioridade A do ramo.
7. **Segunda tela para o cliente** e **repetir o último item** por tecla.
8. Já planejadas e fora desta revisão: NFC-e, TEF, balança no caixa, carga de balança, etiqueta de gôndola, fiado com limite, perdas e validade.

## 7. Premissas adotadas (o PO estava fora)

1. **Código interno no caixa só por correspondência exata.** Trecho do código (ex.: "00611") aparece como sugestão para o operador confirmar; o caixa nunca lança um produto por aproximação.
2. **Som ligado por padrão**, com liga-desliga por aparelho em Ajustes do caixa.
3. **Instalar o aplicativo é recomendado, não obrigatório** (seção 3). "Agora não" esconde o aviso até o dia seguinte, porque o risco de perder venda sem internet continua existindo.
4. **F11 continua "Trocar preço".** Tela cheia é por botão.
5. **Quem fecha o caixa do colega é quem já pode aprovar caixas** (`sales.approve`), a mesma regra que o servidor já aplicava. Não criamos permissão nova.
6. **Descartar a venda inteira passou a pedir supervisor** (decisão do PO de 21/12/2026, PDV-19), com o critério do "último item": a venda só com o último lançamento sai sem supervisor. O caixa só troca de versão na virada de turno: enquanto um caixa estiver na versão antiga, o descarte de venda com mais de um item vai para Loja → Pendências para o dono conferir (não há efeito em estoque nem em dinheiro).

## 8. Resultado

Entregue e em produção no SaaS desde 21/12/2026 (deploy b4d8972e):

| PR | Story | O que entrou | Commit |
|---|---|---|---|
| #525 | — | Este documento | — |
| #527 | PDV-16 | Bip, tela cheia e aviso de instalação | 8feb0cf0 |
| #523 | PDV-17 | Código de barras e código interno no caixa | 0c2d70c8 |
| #524 | CX-04 | Gestão do caixa e autorização conferida na trilha | b4d8972e |
| #532 | PDV-18 | Turno abandonado: o supervisor encerra o turno de outro operador (ADR 0065) | bd713660 |
| #533 | PDV-19 | Descartar a venda inteira exige supervisor | — |

**Decididos pelo PO em 21/12/2026:**
- **Turno abandonado:** entregue na PDV-18 (ADR 0065). No caixa, o supervisor encerra o turno de outro operador com o PIN, a contagem cega e o motivo; na retaguarda, quem aprova vendas encerra em Loja → Caixas, com contagem ou sem (sem contagem vai para a conferência).

- **Descartar a venda inteira com supervisor:** entregue na PDV-19 (seção 7, premissa 6).

**Pendentes:** nenhum item desta revisão.

## 9. Roteiro manual de conferência (laboratório, nunca a vitrine nem a Konebras)

1. Entrar no caixa com o PIN de um operador e **abrir o caixa** com R$ 100,00 de fundo.
2. Bipar três produtos: ouvir o bip a cada um. Digitar um código que não existe: ouvir o som de erro.
3. Digitar o código interno de um produto e Enter: o item entra. Digitar só o final do código: aparece a sugestão.
4. Tocar em **Tela cheia**; sair pelo botão ou segurando o Esc.
5. Remover o primeiro item lançado: pede motivo e PIN do supervisor. Diminuir a quantidade de uma linha antiga: idem.
6. Fazer uma **sangria** de R$ 50,00 com motivo e um **suprimento** de R$ 20,00.
7. Concluir a venda em dinheiro e **cancelar a venda** (Reimprimir → Cancelar venda): pede PIN do supervisor.
8. Sair sem fechar; entrar com um supervisor: **Fechar o caixa de \<operador\>**, contar, confirmar.
9. Na retaguarda: Início → Caixas abertos (quem e desde quando); Loja → Caixas (turno fechado, quebra, sangria e suprimento); Loja → Aprovações (cancelamento com o número da venda); Loja → Vendas → a venda (trilha com quem autorizou).
