# 05 — Backlog do PDV e dos perfis de negócio (proposta)

Formato do `docs/05-backlog.md`: `ID [ ] Título (tamanho)` + requisitos, dependências e critérios de aceite (CA) resumidos.
Tamanho relativo: P (até 1 sessão de trabalho), M (2 a 3), G (4 ou mais). **Épico** = maior que G: é quebrado em stories quando a fase for aberta.
A linha `Paridade:` cita os requisitos mínimos do [benchmark](00-benchmark-mercado.md#4-requisitos-mínimos-para-não-ficar-abaixo-do-mercado) (1 a 38) que a story cobre.
Requisito de origem de todas: pedido do PO de 15/11/2026 ([README](README.md#2-o-que-o-po-pediu)).

As Fases 10 e 11 e as quatro primeiras stories do e-commerce têm arquivo em [`stories/`](stories/README.md). O resto fica aqui com CA curto e ganha story detalhada quando a fase for aberta.

## Regra do go-live

**Revista em 16/11/2026 (John, PP-41):** a construção começa já, **na `main`**, sem branch longa: uma story por PR, com CI e revisão, como no resto do repositório. Os módulos novos entram **desligados por tenant** (a Konebras não vê nada), o banco muda só por acréscimo (esquemas novos) e toda migração passa pelo dump antes do deploy. **Correção do go-live da Konebras tem prioridade** sobre qualquer story do PDV e não espera nada do PDV.

_Regra anterior (15/11/2026), mantida para histórico:_ a construção começava depois do fechamento do go-live da Konebras.

| O que | Pode começar antes do go-live? | Base |
|---|---|---|
| Trabalho no **EmissorFiscal** (NFCE-00, SPK-02, as correções das lacunas 25 e 5, a dívida E14) | **Sim.** Exceção aprovada pelo PO em 15/11/2026, só para o Emissor, em outra frente de trabalho | PP-41 |
| Preparação sem código: perguntas à contadora, compra do kit de hardware, contato com adquirentes, escolha do lojista piloto | Sim: não é construção | PP-19, PP-18, PP-35 |
| SPK-01, SPK-03 e todas as stories deste repositório | **Não**, salvo nova exceção do PO | PP-41 |

## Visão das fases

| Fase | Nome | Stories | Marco |
|---|---|---|---|
| 10 | Fundação: perfil de negócio, catálogo, pagamentos, núcleo de vendas e spikes | 13 | Parte do MVP |
| 11 | PDV balcão com cupom não fiscal e offline | 15 | **MVP (piloto com lojista)** |
| 12 | CPD (retaguarda), multiloja e Pix no caixa | 17 | |
| 13 | NFC-e | 10 | **Versão pública** |
| 14 | E-commerce | 7 | |
| 15 | Alimentação: lanchonete, hamburgueria, trailer e restaurante | 17 | |
| 16 | Supermercado, padaria e pagamentos integrados | 9 | |
| 17 | Oficina e prestação de serviços | 5 | |
| | **Total** | **93** | |

Os termos "piloto interno", "MVP" e "versão pública" estão definidos no [README](README.md#marcos).

Épicos (prefixo do id):

| Prefixo | Tema | Stories |
|---|---|---|
| SPK | Spikes | SPK-01 a SPK-03 |
| PERF | Perfil de negócio | PERF-01 a PERF-04 |
| CAT | Catálogo e preços | CAT-01 a CAT-07 |
| PAG | Pagamentos | PAG-01 a PAG-07 |
| VND | Núcleo de vendas (sem caixa) | VND-01 |
| PDV | Venda no balcão e retaguarda de vendas | PDV-01 a PDV-15 |
| CX | Caixa | CX-01 a CX-03 |
| IMP | Impressão, periféricos e ponte | IMP-01 a IMP-06 |
| OFF | Offline e sincronização | OFF-01 a OFF-03 |
| CPD | CPD: a retaguarda do varejo | CPD-01 a CPD-06 |
| NFCE | NFC-e | NFCE-00 a NFCE-08 |
| ECM | E-commerce | ECM-01 a ECM-07 |
| KDS | Cozinha e painel | KDS-01 a KDS-03 |
| MESA | Mesas e comandas | MESA-01 a MESA-05 |
| DLV | Delivery | DLV-01 a DLV-05 |
| FID | Fidelidade | FID-01, FID-02 |
| OFI | Oficina | OFI-01 a OFI-05 |
| INFRA | Hospedagem e backup | INFRA-01 (condicionada), INFRA-02 |

**CPD** aqui é o **Centro de Processamento de Dados no sentido do varejo: a retaguarda**, onde se faz o controle geral (lançar as notas de entrada, precificar, cadastrar, acompanhar os caixas). Não é centro de distribuição (definição do PO de 15/11/2026). O depósito central que abastece lojas é capacidade de multiloja (CPD-06).

## Dependências e paralelismo

```
Go-live da Konebras + decisões do PO (seção 2 do 06)
                │
Fase 10 ─┬─ SPK-01, SPK-03 (em paralelo)        SPK-02 (no Emissor; pode começar antes, PP-41)
         ├─ PERF-01 → PERF-02 → PERF-03
         ├─ CAT-01 → CAT-02      PAG-01 ──► VND-01 (núcleo de vendas) ──► PERF-04
         └─ INFRA-02 (backup mais frequente; antes do piloto)      INFRA-01 (migração: só se um gatilho da PP-07 disparar)
                │
                ├─► Fase 11 (MVP) ─┬─► Fase 12 (CPD, multiloja, Pix)
                │                  ├─► Fase 13 (NFC-e) ◄── NFCE-00 no EmissorFiscal
                │                  ├─► Fase 15 (alimentação) ─► Fase 16 (supermercado, padaria, integrados)
                │                  └─► Fase 17 (oficina)
                │
                └─► Fase 14 (e-commerce) ◄── VND-01 + EmissorFiscal: dívida E14 e lacuna 25
```

**Do que o e-commerce depende** (corrigido pela revisão de 15/11/2026; a versão anterior dizia "só da Fase 10" e "não depende do Emissor", e as duas afirmações estavam erradas):

| Dependência | Por quê |
|---|---|
| **VND-01**, o núcleo de vendas sem caixa (Fase 10) | O pedido pago vira venda, baixa o estoque e gera o recebível. Antes da revisão isso só nascia na Fase 11, preso à sessão de caixa |
| CAT-01 e PAG-01 (Fase 10) | Produto, preço, forma de pagamento e taxa |
| **Dívida E14 do EmissorFiscal** | Bloqueia o segundo cliente do Emissor, seja ele de balcão ou de loja virtual |
| **Lacuna 25 do EmissorFiscal** (PIS/COFINS com CST 49 e 99) | Sem a correção, a NF-e modelo 55 de um cliente do Simples reprova. Loja virtual pequena costuma ser do Simples |
| PP-21 | Gateway de cartão; hub de marketplaces e plataformas |

Não depende: do app `/pdv`, do caixa, do offline nem da NFC-e (emite NF-e modelo 55, que já existe).

**Ordem entre balcão e e-commerce: decidida pelo PO em 15/11/2026.** O primeiro cliente é de **balcão**, então a trilha do balcão (Fases 10 → 11 → 12 e 13) vem antes. O e-commerce é a trilha seguinte. O núcleo de vendas fica na Fase 10 e as stories ECM-01 a ECM-04 já estão detalhadas, para a trilha poder abrir sem replanejar. Quando abrir, há duas entradas possíveis, e a escolha depende de o cliente já ter loja (PP-16):

| Entrada | Conteúdo | Quando faz sentido |
|---|---|---|
| Loja própria | ECM-01 → ECM-02 → ECM-03 → ECM-04 | O cliente não tem loja virtual |
| ECM-07 reduzida | Pedidos de Nuvemshop ou Tray → estoque → NF-e → financeiro, sem vitrine nem checkout | O cliente já vende numa plataforma. É a entrega mais curta: não precisa de gateway nem de host público |

O que pode correr em paralelo:

| Trilha | Conteúdo | Observação |
|---|---|---|
| EmissorFiscal | NFCE-00 e SPK-02 | Outro repositório, outra frente, do próprio PO. Pode começar antes do go-live (PP-41) |
| Spikes | SPK-01 e SPK-03 | Independentes entre si e das stories de produto |
| Infra | INFRA-02 | Independente do código de produto. A INFRA-01 fica condicionada (PP-07) |
| Balcão | Fase 10 → 11 → 12 e 13 → 15 → 16 | Trilha principal |
| E-commerce | Fase 14 → Fase 17 | Trilha seguinte; pode correr ao lado da 12 e da 13 se houver uma segunda frente |
| Dentro da Fase 11 | CX-01 a CX-03 (caixa) ‖ IMP-01 e IMP-02 (impressão) ‖ OFF-02 e OFF-03 (sincronização), depois de PDV-01, OFF-01 e PDV-02 | Três frentes |

"Em paralelo" quer dizer mais de uma sessão de trabalho ao mesmo tempo. O PO revisa tudo; a capacidade dele é o limite real (ver "Esforço").

---

## Fase 10 — Fundação: perfil de negócio, catálogo, pagamentos, núcleo de vendas e spikes

**Ordem de execução:** PERF-01 → PERF-02 → PERF-03 → CAT-01 → CAT-02 → PAG-01 → VND-01 → PERF-04. Em paralelo: SPK-01, SPK-02, SPK-03 e INFRA-02. Condicionada: INFRA-01.

**SPK-01 [ ] Spike: periféricos em hardware real (M)** — em paralelo; **pendente até haver loja parceira (PO, 25/11/2026)** — [story](stories/SPK-01-perifericos-hardware-real.md)
- Depende de: kit de hardware (PP-19).
- Paridade: prepara 2, 21, 23.
- CA: três impressoras (USB, rede, Bluetooth), gaveta, leitor e balança testados a partir do PWA em Windows e Android; WebUSB e WebSerial comparados com um agente mínimo em loopback; resposta escrita sobre a ponte entrar ou não no MVP.

**SPK-02 [ ] Spike: NFC-e de ponta a ponta em homologação (M)** — em paralelo, no EmissorFiscal — [story](stories/SPK-02-nfce-ponta-a-ponta-homologacao.md)
- Depende de: CSC de homologação do emitente de teste; acesso ao EmissorFiscal.
- Paridade: prepara 2, 3.
- CA: uma NFC-e modelo 65 autorizada em homologação pelo Emissor, com QR Code lido pelo aplicativo da SEFAZ; contingência central (`tpEmis=9`) exercitada; latência medida da VPS atual e de São Paulo; restrição de IP conferida; perguntas QC entregues à contadora.

**SPK-03 [ ] Spike: núcleo local-first sob carga (M)** — em paralelo — [story](stories/SPK-03-nucleo-local-first-carga.md)
- Depende de: —
- Paridade: prepara 1, 22.
- CA: busca em 50 mil itens medida em tablet barato e PC antigo; lote com 20 caixas simulados sem duplicar; queda de energia e aba fechada no meio da venda sem perda; IndexedDB ou SQLite-WASM decidido.
- **Executado em 16 e 17/11/2026, com ressalvas** ([resultado](spikes/SPK-03-resultado.md)): IndexedDB (Dexie) com catálogo em blocos e índice em memória; 20 caixas × 200 vendas com 30% de reenvio sem duplicar nem perder; navegador morto e aba fechada sem perda. **Falta para marcar:** a busca foi medida em máquina fraca **simulada** (CDP e Job Object), não em tablet nem PC antigo reais, e o corte de energia não foi feito; os dois vão com o SPK-01.

**PERF-01 [x] Perfis de negócio no catálogo e liberação efetiva (G)** — ordem 1 — [story](stories/PERF-01-perfis-liberacao-efetiva.md)
- Depende de: PP-03.
- CA: `BusinessProfileCatalog` com 4 perfis e 7 segmentos; `tenant_profiles` com backfill `factory`; liberado = (plano E perfil) OU exceção; módulo fora do perfil vem `hidden` em `/me/permissions` e some do menu e da busca; rota direta responde 403 `module_not_released`; navegação da Konebras idêntica (teste de regressão); ADR dos perfis.

**PERF-02 [x] Provisionar com perfil e adicionar perfil a tenant existente (M)** — ordem 2 — [story](stories/PERF-02-provisionar-com-perfil.md)
- Depende de: PERF-01.
- CA: passos "Perfil de negócio" e "Segmento" no `ProvisionDialog`; aba Perfis no tenant; adicionar é idempotente e não toca em exceção; remover só oculta; provisionamento continua abaixo de 1 min.

**PERF-03 [x] Área "Loja", rótulos de área e vocabulário por perfil (M)** — ordem 3 — [story](stories/PERF-03-area-loja-vocabulario.md)
- Depende de: PERF-01; PP-25.
- CA: área "Loja" no dock; tenant sem `factory` vê "Retaguarda" no lugar de "Fábrica"; dicionário com teto de chaves servido no contexto do tenant; a ajuda respeita o termo; a Konebras não muda.

**CAT-01 [x] Módulo Catálogo: produto vendável, categoria, variação, códigos de barras e preço (G)** — ordem 4 — [story](stories/CAT-01-produto-vendavel-barras-preco.md)
- Depende de: PERF-01, PERF-03; PP-04.
- Paridade: 22, 25 (tabela padrão), 33.
- CA: projeto `Catalog` nas 5 camadas; `ItemType.Merchandise`; categoria de produto; produto com variações (grade de cor e tamanho), cada uma com item, código de barras e preço próprios; vários GTIN por produto, únicos e com dígito verificador validado; tabela de preço padrão versionada; `ICatalogLookup` por código, PLU e busca em menos de 50 ms com 20 mil produtos (teste de carga); `catalog.edit_price` separada; margem só com `view_cost`.

**CAT-02 [x] Importação de produtos por planilha (M)** — ordem 5 — [story](stories/CAT-02-importacao-produtos-planilha.md)
- Depende de: CAT-01.
- CA: modelo xlsx para baixar; prévia com erros por linha; cria item + produto + categoria + código de barras + preço + saldo inicial opcional; reexecutável sem duplicar; relatório final.

**PAG-01 [x] Formas de pagamento e adquirentes, com taxa e prazo D+N (M)** — ordem 6 — [story](stories/PAG-01-formas-pagamento-adquirentes.md)
- Depende de: —
- Paridade: 28 (base).
- CA: `finance.payment_methods` e tabela de taxas por adquirente, bandeira, forma e parcelas; adquirente é terceiro; `IPaymentMethods` em `Finance.Contracts`; valores do seed com o chip "A confirmar"; histórico de alteração de taxa.

**VND-01 [x] Núcleo de vendas sem caixa: venda, pagamento, estoque e financeiro por canal (G)** — ordem 7 — [story](stories/VND-01-nucleo-vendas-sem-caixa.md)
- Depende de: CAT-01, PAG-01; PP-04. Feita antes da CAT-01 com a porta `ISaleProductResolver` e um adaptador provisório pelo item de estoque (troca-se só o adaptador quando a CAT-01 entrar).
- Paridade: base de 10, 28, 35 e 37.
- CA: módulo `sales` no `ModuleCatalog`; venda com linhas, partes e pagamentos, por canal; `ISaleIngestion` e `IOrderPayments` em `Sales.Contracts`; venda de canal sem caixa (online, OS) não exige sessão de caixa; baixa de estoque por consumidor idempotente; recebível por canal no Financeiro, sem `cash_session_id`; `ISalesRevenue` para o DRE; nenhum dado de cartão guardado.

**PERF-04 [ ] Pacotes de dados iniciais por perfil e segmento e checklist "Primeiros passos" (M)** — ordem 8 — [story](stories/PERF-04-seeds-primeiros-passos.md)
- Depende de: PERF-02, CAT-01, PAG-01.
- CA: seed do Comércio (locais, contas Caixa e Cofre, formas de pagamento, tabela de preço, categorias, grupos, regras do Simples "A confirmar"); idempotente por `seed_key`; checklist no Início com 5 passos e progresso; cada passo leva à tela certa.
- Parcial (17/11/2026, branch `feat/perf-04-seeds-primeiros-passos`): mecanismo de pacotes por perfil, pacotes do Financeiro, Estoque, Acessos e Terceiros, unidades de alimentação, gancho no provisionamento e na aba Perfis e o cartão "Primeiros passos". Falta, com a CAT-01 e a CAT-02: o pacote do Catálogo (tabela "Balcão" e categoria "Geral", e as categorias de alimentação) e o link do passo "Importar produtos"; com a IMP-01, o passo "Impressora"; com a PDV-02, o passo da venda de teste.

**INFRA-02 [ ] Backup mais frequente na VPS atual (P)** — em paralelo, antes do piloto; **pendente até haver loja parceira (PO, 25/11/2026)** — [story](stories/INFRA-02-backup-frequente-vps-atual.md)
- Depende de: —
- CA: backup dos bancos de tenant em intervalo menor que o diário, cifrado e fora da VPS; uma semana de medição; restauração ensaiada; alerta de falha; perda máxima de dados medida e registrada na PP-07.

**INFRA-01 [ ] Hospedagem no Brasil, VPS dedicada e restauração a um ponto no tempo (M)** — **condicionada**, fora do caminho do MVP — [story](stories/INFRA-01-hospedagem-brasil-pitr.md)
- Depende de: um gatilho da PP-07 disparar (SEFAZ recusando IP estrangeiro; latência medida acima da meta; primeiro cliente de volume; exigência de LGPD); orçamento.
- CA: API, PostgreSQL e EmissorFiscal num datacenter em São Paulo, em VPS só do produto; arquivamento contínuo de WAL; restauração a um ponto no tempo ensaiada; monitor externo; plano de corte sem perda. **Decisão do PO de 15/11/2026: ficar na VPS atual por enquanto.**

---

## Fase 11 — PDV balcão com cupom não fiscal e offline — MARCO MVP

**MVP = Fase 10 (PERF-01 a PERF-04, CAT-01, CAT-02, PAG-01, VND-01, INFRA-02) + Fase 11 inteira.** A INFRA-01 não faz parte do MVP (PP-07). Os spikes SPK-01 e SPK-03 precisam estar concluídos antes do meio da Fase 11, porque decidem armazenamento e ponte.

O MVP entrega **balcão com cupom não fiscal**: é um piloto com lojista parceiro, não a versão pública ([benchmark, 7.6](00-benchmark-mercado.md#76-resultado)).

**Ordem de execução:** PDV-01 → OFF-01 → PDV-02 → PDV-03 → CX-01 → IMP-01 → OFF-02 → CX-02 → CX-03 → PDV-05 → PDV-04 → IMP-02 → OFF-03 → PDV-06 → PDV-07. No fechamento do marco: um E2E por fluxo principal e a rodada completa do CI.

**Fechamento do marco (25/11/2026): E2E escritos** (branch `feat/pdv-e2e-marco`), um por fluxo principal, em `src/Web/e2e/` com a API simulada (`pdv-api.ts` sobre o `mock-api.ts`): turno do caixa com abertura, venda pelo leitor e pelo teclado, duas formas com troco, sangria e fechamento com contagem cega (`pdv-caixa.spec.ts`; CX-01, PDV-02, PDV-03, CX-02); desconto acima do limite com o PIN do supervisor (`pdv-supervisor.spec.ts`; PDV-04); turno sem rede com entrada por PIN, venda, subida da fila e a venda na retaguarda (`pdv-offline-pwa.spec.ts`, contra o build; OFF-02, OFF-03); devolução parcial em vale-troca e o vale na venda nova (`pdv-devolucao.spec.ts`; PDV-06); Loja → Vendas com filtro, detalhe e CPF mascarado (`pdv-vendas.spec.ts`; PDV-07). Falta a rodada completa do CI (`workflow_dispatch` do `ci.yml`) verde antes do deploy do marco. **IMP-02, SPK-01 e INFRA-02 ficam pendentes até haver loja parceira** (decisão do PO em 25/11/2026): dependem do kit de hardware e do piloto, e não seguram o fechamento do marco.

**PDV-01 [x] Lojas, caixas e aparelho de PDV registrado (G)** (em produção em 18/11/2026: parte 1 em befb72c3, parte 2 em cae72a21) — ordem 1 — [story](stories/PDV-01-lojas-caixas-aparelho.md)
- Depende de: PERF-01, CAT-01, PAG-01, VND-01, PERF-04; PP-04, PP-11, PP-12.
- Paridade: 27 (lojas).
- CA: módulo `pos` no `ModuleCatalog`; loja ligada a local de estoque e tabela de preço; caixa ligado a aparelho registrado (aparelho ganha tipo, loja e caixa), a conta Caixa e a série; registro com TOTP recente e aviso ao Proprietário; época do aparelho no número da venda; esquema `Device` restrito a `/api/v1/pos/sync/*` por teste de arquitetura. Re-estimada de M para G pela revisão.

**OFF-01 [x] Fundação offline: app `/pdv`, armazenamento local e descida do catálogo (G)** — ordem 2 — [story](stories/OFF-01-fundacao-offline.md)
- Depende de: PDV-01, CAT-01, PAG-01, SPK-03; PP-09.
- Paridade: 1.
- CA: app `/pdv` com build e service worker próprios, sem afetar `/fab` nem `/tv`; `LocalStore` com armazenamento persistente; foto e delta do catálogo da loja; a tela abre sem rede; atualização só na troca de turno; faixa "Sem conexão: N vendas a enviar".
- Backend (18/11/2026, branch `feat/off-01-catalogo-loja`): `pos.catalog_items` com consumidor idempotente, carga inicial por loja, `GET /api/v1/pos/sync/snapshot` e `/changes?cursor=`, parâmetros da loja (PP-10, PP-22). Pendências: saldo por item (PP-02) na PDV-05; edição do aviso de sangria e do teto feita na CX-01 (tolerância e prazo de troca ainda sem tela).

**PDV-02 [x] Tela de venda: toque e teclado/leitor (G)** — ordem 3 — [story](stories/PDV-02-tela-de-venda.md)
- Depende de: OFF-01; PP-26 (decidida).
- Paridade: 22.
- CA: item por leitor, busca ou grade por categoria em menos de 100 ms; quantidade, remover e observação; venda em espera; cliente opcional e CPF; os dois modos por caixa; atalhos na ajuda; funciona igual sem rede.
- Pronta para revisão (18/11/2026, branch `feat/pdv-02-tela-venda`): tudo no `LocalStore`, com diário de eventos e recuperação; busca de cliente em `GET /api/v1/pos/customers`. Pendências: categoria e foto na grade do modo Toque (o catálogo do caixa não traz; CA 7 parcial); abrir o caixa é marcador no aparelho até a CX-01; remoção com PIN do supervisor na PDV-04.

**PDV-03 [x] Pagamento com várias formas e troco, com maquininha externa (M)** — ordem 4 — [story](stories/PDV-03-pagamento-varias-formas.md)
- Depende de: PDV-02, PAG-01, VND-01.
- Paridade: 10 (formas diferentes na mesma venda).
- CA: 1 a n pagamentos por venda; troco só no dinheiro; cartão pede bandeira e, opcionalmente, NSU; nunca número de cartão; `integration = Manual`; Pix conferido pelo operador marcado para conferência no fechamento; porta `PaymentTerminal` com `ManualTerminal`; venda `Completed` só com soma = total.
- Pronta para revisão (18/11/2026, branch `feat/pdv-03-pagamento`): tela de pagamento no app do caixa sobre o `LocalStore`, eventos `PaymentStarted`, `TenderCaptured`, `TenderChanged`, `PaymentCancelled` e `SaleCompleted`; a venda concluída sobe inteira na fila de saída; bandeiras e teto de parcelas da forma no catálogo do caixa. Pendências: impressão do cupom (IMP-01); projeção em `sales.sale_payments` e validação na subida (OFF-02); lista do Pix a conferir (CX-02); estorno com supervisor (PDV-04).

**CX-01 [x] Abertura de caixa, sangria e suprimento (M)** — ordem 5 — [story](stories/CX-01-abertura-sangria-suprimento.md)
- Depende de: PDV-01, PDV-02; PP-22.
- Paridade: 5.
- CA: uma sessão aberta por caixa; fundo de troco como transferência do Cofre; sangria e suprimento com motivo e comprovante, sem revelar o esperado; alerta e teto de dinheiro em caixa; sem sessão aberta não se vende.
- Pronta para revisão (19/11/2026, branch `feat/cx-01-abertura-sangria`), local-first: turno, sangria e suprimento no aparelho com o evento na fila (`pos.cash`); `pos.cash_sessions` e `pos.cash_movements` gravados pelo `CashSessionIngestion` (a OFF-02 chama), uma sessão aberta por caixa; `CashMovementRecorded` vira transferência Cofre ↔ Caixa do PDV no Financeiro, única por movimento; aviso de sangria e teto (novo, opcional) editáveis em Lojas e caixas. Pendências: fechar com contagem (CX-02); gaveta e impressão direta (IMP-01, IMP-02); "Chamar supervisor" (PDV-04); validação na subida (OFF-02).

**IMP-01 [x] Cupom não fiscal em bobina de 58 e 80 mm e cadastro de impressora (M)** — ordem 6 — [story](stories/IMP-01-cupom-nao-fiscal-impressora.md)
- Depende de: PDV-03.
- Paridade: 2 (cupom não fiscal).
- CA: modo "só cupom não fiscal" ligado pelo Proprietário, com aceite registrado em auditoria; porta `HardwareBridge`; assistente "Instalar impressora" com página de teste; recibo com "Não é documento fiscal"; reimpressão marca "2ª VIA"; relatório de vendas sem documento fiscal; falha na impressora não trava a venda.
- Pronta para revisão (19/11/2026, branch `feat/imp-01-cupom-nao-fiscal`): recibo montado no aparelho (modelo estruturado em 32/42/48 colunas) e impresso pela porta `HardwareBridge` (`BrowserPrintBridge`); 2ª via com evento `ReceiptReprinted` na fila e `pos.print_records` no servidor (a subida é da OFF-02); `pos.printers` por caixa, descendo na sincronização; assistente `/pdv/config/impressora`; `pos.stores.fiscal_mode` com aceite versionado só do Proprietário (sem o aceite, o caixa não vende); cupom pós-venda por loja (perguntar, sempre, nunca); relatório `/app/loja/vendas-sem-documento-fiscal` com CSV. CPF mascarado no papel (PP-26). Pendências: e-mail e WhatsApp do cupom (OFF-02, ADR 0041); testes no kit e lista de modelos testados (PP-19); USB/rede/Bluetooth direto, corte e gaveta (IMP-02/03, PP-08); CNPJ do estabelecimento (NFCE-07).

**OFF-02 [x] Sincronização idempotente e Pendências do PDV (G)** — ordem 7 — [story](stories/OFF-02-sincronizacao-pendencias.md)
- Depende de: OFF-01, PDV-03, VND-01, SPK-03.
- Paridade: 1.
- CA: lote de eventos com `event_id`, época, `seq` e cadeia de hash; reenvio não duplica (teste com 50 reenvios em paralelo); venda entra no `Sales` pelo contrato `ISaleIngestion`; venda concluída nunca é recusada; aparelho revogado ainda consegue subir; CPF fora do evento imutável; tela "Pendências do PDV".
- Pronta para revisão (19/11/2026, branch `feat/off-02-sincronizacao`, [ADR 0050](../adr/0050-subida-de-eventos-do-pdv.md)): `POST /api/v1/pos/sync/events` (único endpoint aberto ao aparelho revogado), `pos.device_events` imutável por trigger, cada evento numa transação curta em série por caixa, replay da venda no servidor com os requisitos de segurança da PDV-02, PDV-03, CX-01 e IMP-01, quarentena e divergência em `pos.sync_divergences`, exceções por operador (`pos.operator_incidents`), permissão no instante (`identity.permission_snapshots`), CPF cifrado com índice cego em `sales.sale_customer_documents`, aviso "Caixa 02 sem enviar vendas há N horas.", tela `/app/loja/pendencias` com exportação, e no aparelho o selo da fila (seq e hash) e a subida a cada 20 s. Pendências: sessão por PIN do supervisor que autoriza (PDV-04); entrada por PIN sem rede (OFF-03); particionamento de `device_events`.

**CX-02 [x] Fechamento com conferência cega, quebra e recolhimento (G)** — ordem 8 — [story](stories/CX-02-fechamento-conferencia-cega.md)
- Depende de: CX-01, PDV-03, IMP-01; PP-22.
- Paridade: 5.
- CA: o operador não vê o esperado; contado por forma; tolerância **por forma**; acima vai para `PendingReview`; recolhimento do dinheiro ao Cofre no fechamento; Pix conferido pelo operador conferido contra o extrato; relatório em PDF e em bobina; reabrir só a última, por pessoa diferente do operador, com aviso ao Proprietário.
- Pronta para revisão (19/11/2026, branch `feat/cx-02-fechamento`): "Fechar caixa" e a contagem cega no aparelho (`CashCountStarted`, `CashCounted`, sem esperado no aparelho); quebra recalculada no servidor por forma (`ICashSessionSales`, tolerância da loja editável), `Closed` com `CashSessionClosed` ou `PendingReview` com aviso; recolhimento ao Cofre pelo consumidor da CX-01; `/app/loja/caixas` com o quadro só para `sales.approve`, aprovação e reabertura por quem não operou, conferência do Pix (`pos.cash_pix_checks`), CSV e PDF (vias do operador e do gerente); bobina do fechamento no aparelho. Pendências: recontar com o supervisor no caixa (PDV-04); casamento do Pix pelo extrato integrado; lançamentos da quebra e estorno na reabertura (CX-03).

**CX-03 [x] Fechamento de caixa no financeiro e recebíveis de cartão (G)** — ordem 9 — [story](stories/CX-03-fechamento-financeiro-recebiveis.md)
- Depende de: CX-02, PAG-01, VND-01, OFF-02.
- Paridade: 28.
- CA: `CashSessionClosed` gera resumos por forma, adquirente, bandeira e vencimento; título contra a adquirente com bruto, taxa prevista e D+N; recolhimento como transferência Caixa → Cofre; `ISalesRevenue` alimenta DRE e fluxo; um depósito baixa vários títulos; idempotente por sessão; teste de integração com Testcontainers.
- Pronta para revisão (24/11/2026, branch `feat/cx-03`): consumidor do Financeiro para `CashSessionClosed`/`CashSessionReopened` (títulos da sessão por adquirente, bandeira, forma e vencimento, um por parcela; dinheiro baixado na conta do caixa; Pix "Não localizado" e quebra do dinheiro na conta Quebra de caixa; estorno na reabertura, que o `Pos` recusa com recebimento conciliado); um depósito baixa vários recebíveis de cartão na Conciliação; filtro "Origem: Cartões", "Líquido previsto" e a seção "No financeiro" da sessão. Pendências: taxa de cartão e quebra no DRE (conta a confirmar com a contadora); D+N em dia útil.

**PDV-05 [x] Baixa de estoque da venda sem bloquear (M)** — ordem 10 — [story](stories/PDV-05-baixa-estoque-sem-bloquear.md)
- Depende de: OFF-02, VND-01, SPK-03; PP-02 (decidida).
- CA: opção "vender sem saldo" nas Configurações da empresa, padrão desligada (PP-02, 18/11/2026): desligada, o caixa não deixa vender item sem saldo (sem rede, pelo último saldo recebido); ligada, a falta não impede a venda; venda concluída nunca é recusada na sincronização; a baixa acontece fora do caminho do caixa; a falta fica visível na retaguarda com a ação de ajuste; estorno pelo documento de origem; custo gravado na linha para a margem.
- Pronta para revisão (23/11/2026, branch `feat/pdv-05-baixa-estoque`, adendo à ADR 0023): opção em Configurações → Parâmetros → Loja (`pos.sell_without_stock`); baixa por venda no consumidor do `SaleCompleted`, com a falta em `inventory.stock_shortfalls`; tela `/app/estoque/divergencias` (só comércio) com Aplicar baixa, Ajustar estoque e Transferir do depósito; o cancelamento fecha a falta antes do estorno; saldo da loja no caixa (`/api/v1/pos/sync/stock`) com a recusa do item sem saldo. Pendências: devolução (PDV-06); chip na venda (PDV-07); teste de carga da baixa.

**PDV-04 [x] Desconto, troca de preço, cancelamento e PIN de supervisor (M)** — ordem 11 — [story](stories/PDV-04-desconto-cancelamento-supervisor.md)
- Depende de: PDV-03, CX-01; PP-11, PP-22, PP-38.
- Paridade: 6.
- CA: limite de desconto (por grupo ou por loja, PP-38); acima, "Chamar supervisor"; supervisor diferente do operador; motivo obrigatório; `supervisor_approvals` gravado; aviso ao Proprietário no cancelamento de venda paga; relatório por operador.
- Pronta para revisão (24/11/2026, branch `feat/pdv-04`): `pos.supervisor_approvals` (trilha auditada, CHECK supervisor ≠ operador, uso único conferido na subida); PIN do supervisor no caixa (`POST /api/v1/pos/supervisor-approvals`, lista do PIN, rate limit por aparelho; exceção da PP-11: com `*.approve`, o PIN só aprova desconto e cancelamento de venda e não entra no caixa); limite de desconto por loja (`discount_limit_percent`, PP-38); eventos `DiscountApplied` e `PriceOverridden` e a aprovação em `LineRemoved`/`LineChanged` no replay (o operador com a permissão remove sem a pendência "Autorização sem supervisor" da OFF-02); desconto no total rateado nas linhas; `pos.sale_cancel` (venda da sessão aberta, estorno confirmado e NSU no cartão, dinheiro sai da sessão, `SaleCancelled`, aviso ao Proprietário); Loja → Aprovações de supervisor com exportação e Vendas abaixo do custo (`sales.view_cost`). PP-22 decidida pelo PO em 24/11/2026: limite padrão 0% mantido; o alerta de cancelamentos (3% das vendas do turno) vai para a PDV-07. Pendência: aprovação sem rede (OFF-03).
- Correções da revisão de segurança (24/11/2026): a aprovação fica presa à linha, aos valores antes e depois (ao centavo) e a 10 minutos depois de aprovada (fora disso, quarentena); ação que pede supervisor autorizada por outra pessoa sem `approvalId` vai para a quarentena, não mais para a divergência "Autorização sem supervisor" (recomendação aceita pelo PO); o desconto no total não empilha com os dos itens (o acumulado da venda respeita o limite); quem não tem a ação de supervisor pedida recebe a resposta do PIN errado sem contar falha no usuário nem no aparelho; os valores da aprovação combinam com a ação. Riscos aceitos (achados 5 e 8) no 06.

**IMP-02 [ ] Impressão direta ESC/POS e gaveta (M)** — ordem 12; **pendente até haver loja parceira (PO, 25/11/2026)** — [story](stories/IMP-02-impressao-direta-escpos-gaveta.md)
- **Prioridade P0 (21/12/2026):** com acréscimos em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026).
- Depende de: IMP-01, SPK-01; PP-08.
- CA: gerador ESC/POS único em TypeScript; `WebDeviceBridge` por WebUSB, WebSerial ou Bluetooth onde o navegador permite (corte, gaveta, QR); queda automática para a impressão do navegador; `pos.open_drawer` registrada; lista de impressoras homologadas na ajuda.

**OFF-03 [x] Caixa e supervisor sem rede (G)** — ordem 13 — [story](stories/OFF-03-caixa-supervisor-sem-rede.md)
- Depende de: OFF-02, CX-02, PDV-04; PP-10, PP-39.
- Paridade: 1, 6.
- CA: abrir turno, sangria, suprimento e fechamento funcionam sem rede e sincronizam; PIN conferido no aparelho com chave de cifra não extraível; limites de valor e de quantidade para aprovação offline; janela máxima medida a partir do último horário do servidor; o que não funciona sem rede aparece desabilitado com explicação. Re-estimada de M para G pela revisão.
- Pronta para revisão (24/11/2026, branch `feat/off-03`, adendo de 24/11/2026 à ADR 0026): verificadores sem rede na descida do catálogo (`verifiers`: parâmetros PBKDF2 do hash guardado e `HMAC-SHA256` por aparelho com nonce; nunca o PIN), registrados em `identity.device_pin_verifiers` e guardados no aparelho cifrados por uma chave AES-GCM não extraível própria; entrada por PIN sem rede com prova HMAC (`pos.auth`: entrada, bloqueio por 5 erros até sincronizar, relógio atrás do piso), que vale como sessão do caixa por 12 h quando confere com o PIN atual (PIN trocado ou pessoa desativada: pendência "Acesso sem rede" e o que a pessoa fez vai para a quarentena); código sem internet do supervisor separado do PIN (PP-39, Meu perfil → Segurança) e aprovação sem rede (`pos.approval`) reconferida na subida (prova, pessoas, permissão no instante, limites) e gravada em `pos.supervisor_approvals` com `online = false` e a sessão; limites sem rede por loja (PP-22, recomendação conservadora aceita pelo PO em 24/11/2026: R$ 50,00 por aprovação, 5 e R$ 150,00 por turno, conferência acima de R$ 100,00, cancelamento sem rede só da venda paga toda em dinheiro, troca de preço só com rede) e "Tempo máximo sem internet" editáveis em Lojas e caixas; janela contada do último horário do servidor com piso (relógio atrasado não estende, não abre turno novo), alerta a 80% e bloqueio do turno novo; `opened_offline`/`closed_offline` na sessão, vendas marcadas sem rede e bloco "Sem rede" no fechamento (tela e PDF); itens que precisam de internet desabilitados. Pendências: E2E do turno sem rede no fechamento do marco; revisão de segurança do desenho (antes do deploy); campo de um dia offline no piloto; recusa do horário da abertura offline pelo servidor (hoje só o aparelho bloqueia).

**PDV-06 [x] Devolução, troca e vale-troca (M)** — ordem 14 — [story](stories/PDV-06-devolucao-troca-vale.md)
- Depende de: PDV-05, CX-03, PDV-04.
- CA: localizar a venda por número ou CPF (busca sem CPF na URL); devolução parcial; entrada no estoque ou perda; reembolso em dinheiro ou vale; troca ligada à venda nova; prazo configurável; `pos.return`. Só com rede.
- Pronta para revisão (25/11/2026, branch `feat/pdv-06`): `sales.sale_returns` (DEV-AAAA-NNNN, Requested → Completed na aprovação, mesma transação do estoque e do reembolso), `sale_return_lines`, `store_credits` (hash SHA-256 do código, 4 últimos, saldo com CHECK) e `store_credit_movements` (uso por pagamento, idempotente); rotas do caixa em `/api/v1/pos/*` (sessão por PIN só alcança o PDV): `sales/lookup` (número ou CPF no corpo, índice cego, leitura auditada), `returns`, `returns/{id}/approve`, `store-credits/lookup` e `redeem` (código no corpo); retaguarda `GET /api/v1/sales/returns` e `/export`. Supervisor pela ação `Return` (`pos.return`) da PDV-04; dinheiro sai como movimento `Refund` da sessão; vale e devoluções em contas criadas sob demanda no Financeiro (`Vales-troca`, `Devoluções de vendas`); vale usado baixa o título na conta Vales-troca no fechamento; estorno de cartão regrava o título da adquirente. Venda com vale sem abatimento no servidor vai para a quarentena.

**PDV-07 [x] Retaguarda de vendas e cards do Início (M)** — ordem 15 — [story](stories/PDV-07-retaguarda-vendas-cards.md)
- Depende de: CX-03, PDV-05, OFF-02.
- Paridade: 8 (parte).
- CA: lista de vendas com filtros e exportação; detalhe com trilha (aprovações, sincronização, estoque); cards "Vendas de hoje", "Caixas abertos" e "Ticket médio"; E2E do fluxo principal no fechamento do marco.
- Inclui (vindo da PDV-04 CA 13, PP-22 decidida pelo PO em 24/11/2026): o indicador por caixa "cancelamentos acima de 3% das vendas do turno".
- Pronta para revisão (25/11/2026, branch `feat/pdv-07`): Loja → Vendas (`GET /api/v1/sales/sales`, `/export`, `/{id}` com a trilha e `/{id}/customer-document` auditado), contrato `IPosBackoffice`, card `/dashboard/cards/store-sales`, `pos.stores.cancel_alert_percent` (padrão 3%) e o índice `ix_sales_day_store`. O E2E do marco (CA 12) fica para o fechamento da feature.

### Revisão de varejo de 20/12/2026 (ajustes finos pedidos pelo PO)

Levantamento, benchmark, tabela "Gestão do caixa" e premissas em [revisao-pdv-varejo-2026-12-20.md](revisao-pdv-varejo-2026-12-20.md). Só ajuste no que já existe: sem tela, fluxo ou módulo novo.

**PDV-16 [x] Som, tela cheia e instalação sob demanda no caixa (P)**
- Depende de: PDV-02, OFF-01.
- CA:
  1. Dado um item lançado com sucesso (leitor, código, busca, grade ou quantidade), quando ele entra na venda, então o caixa toca um bip curto; em erro (não encontrado, sem preço, sem estoque, quantidade inválida, leitura durante o pagamento) toca um som diferente, grave e duplo.
  2. Dado Ajustes do caixa, quando desligo "Som do caixa", então nenhum som toca neste aparelho, e a escolha continua valendo ao reabrir.
  3. Dado a tela de venda num navegador que permite, quando toco em "Tela cheia", então o caixa ocupa a tela toda; o mesmo botão ou segurar o Esc saem; o foco volta ao campo de código.
  4. Dado um aparelho que ficou em tela cheia, quando reabro o caixa, então o primeiro toque ou tecla volta à tela cheia (o navegador exige um gesto).
  5. Dado o armazenamento não garantido pelo navegador, quando o caixa abre, então aparece uma linha com o motivo, "Instalar" (quando o navegador oferece a instalação) e "Agora não" (some até o dia seguinte); o convite automático do navegador não aparece.
  6. Dado Ajustes do caixa, quando o navegador oferece a instalação, então "Instalar como aplicativo" instala sob demanda; já instalado, a opção não aparece.
  7. Ajuda `pdv-venda` atualizada; Vitest do som, da preferência, da tela cheia e do aviso.

**PDV-17 [x] Achar o produto: código de barras na retaguarda e código interno no caixa (M)**
- Depende de: CAT-01, PDV-02, OFF-01.
- CA:
  1. Dado Estoque → Itens, quando abro a lista, então há a coluna "Código de barras" (o primeiro código do produto ligado e "e mais N"), e a busca acha o item pelo código de barras.
  2. Dado o cadastro do item, quando ele tem produto no catálogo, então vejo os códigos de barras e o atalho para editá-los no produto; tenant sem catálogo não muda.
  3. Dado o caixa, quando digito um código e Enter, então a busca é, nesta ordem, código de barras, PLU e código interno do item, sempre por correspondência exata; `3*código` vale para os três.
  4. Dado um trecho de código sem correspondência exata, quando digito 3 caracteres ou mais, então os produtos cujo código contém o trecho aparecem como sugestão; nada é lançado sem o operador escolher.
  5. Dado uma leitura do leitor com código exato, quando há sugestões abertas, então entra o produto do código lido, nunca a sugestão.
  6. Ajudas da lista de itens e da venda atualizadas; testes de integração (lista e busca por código de barras; feed do caixa com o código) e Vitest.

**CX-04 [x] Gestão do caixa: supervisor na quantidade, auditoria e provas (M)**
- Depende de: CX-01, CX-02, PDV-04, PDV-07.
- CA:
  1. **Turno abandonado:** não foi resolvido nesta story; foi entregue na PDV-18 (ADR 0065).
  2. Dado a redução de quantidade de uma linha que pede autorização, quando salvo, então abre "Chamar supervisor" e a aprovação vale só para aquela mudança, conferida no servidor ao centavo.
  3. Dado a trilha da venda na retaguarda, quando houve remoção de item ou mudança autorizada, então aparecem o motivo e quem autorizou, inclusive o próprio operador com a permissão.
  4. Dado Loja → Aprovações, quando abro, então cada linha mostra o número da venda com link, e o filtro "Tipo" cobre todas as ações.
  5. Dado o card "Caixas abertos", quando há turno aberto, então mostra o operador e desde quando; Loja → Caixas filtra por período.
  6. Testes de integração: sangria sem `pos.cash_out` e suprimento sem `pos.cash_in` vão para a quarentena; remoção autorizada pelo próprio operador sem `pos.cancel_item` vai para a quarentena; aprovação de cancelamento sem `pos.cancel_sale` é recusada.
  7. Ajudas `pdv-supervisor`, `pdv-fechar-caixa` e `loja-aprovacoes` corrigidas; revisão de segurança independente antes do merge.

**PDV-18 [x] Turno abandonado: o supervisor encerra o turno de outro operador (M)** — P0 · correção · decisão do PO de 21/12/2026 · ADR 0065
- Depende de: CX-02, CX-04, PDV-04.
- Como **dono da loja**, quero que o supervisor encerre o turno que outro operador deixou aberto, para o caixa não ficar parado quando quem abriu não está mais lá.
- Exemplo: o Caixa 01 foi aberto às 11:47 pelo Caio. O aparelho foi trocado e o Caio foi embora. A Nina entra com o PIN e lê "Este caixa já está aberto por Caio desde 11:47." A supervisora Sara toca em "Encerrar turno com o supervisor", escolhe o motivo, conta R$ 312,00 na gaveta, deixa R$ 100,00 de fundo, digita o PIN, e a Nina abre o turno dela.
- CA:
  1. Dado um caixa com turno aberto por outro operador (neste aparelho ou num aparelho anterior), quando outro operador entra com o PIN, então lê "Este caixa já está aberto por X desde HH:MM." e vê o botão **Encerrar turno com o supervisor**; o aparelho de época nova não abre outro turno por cima.
  2. Dado o encerramento no aparelho, quando o supervisor informa o motivo, faz a contagem cega e digita o PIN de supervisor (permissão `pos.cancel_sale`), então o turno é encerrado e a tela seguinte é a de abrir o caixa, com o aviso "Turno de X encerrado."
  3. Dado o evento de encerramento, quando sobe sem aprovação, com a aprovação de outra ação ou de outro turno, com contagem diferente da aprovada, ou com aprovação já usada, então vai para a quarentena, não pode ser liberado de lá e o turno continua aberto.
  4. Dado quem abriu o turno, quando tenta encerrá-lo como supervisor (no aparelho) ou pela retaguarda, então é recusado: "Quem abriu o turno fecha pelo Fechar caixa; outra pessoa encerra."
  5. Dado Loja → Caixas e um turno aberto, quando quem tem `sales.approve` toca em **Encerrar turno**, então informa o motivo e a contagem por forma com o fundo que fica, ou marca **Sem contagem**; sem contagem, o contado entra zerado e o turno vai sempre para a conferência com o motivo "Turno encerrado sem contagem".
  6. Dado o turno encerrado, quando a quebra fica dentro da tolerância, ou fora dela, então vai sempre para a conferência de outra pessoa (motivo "Turno encerrado por outra pessoa"); aprovada, saem o recolhimento ao Cofre e os lançamentos do fechamento normal. Quem encerrou não aprova o próprio encerramento (exceto o Proprietário). No caixa, o esperado nunca aparece para quem conta.
  7. Dado o encerramento, então o turno guarda quem encerrou, quando e o motivo; o Proprietário recebe um aviso; a auditoria registra; a aprovação aparece em Loja → Aprovações com o tipo "Encerramento de turno".
  8. Dado o caixa sem internet, quando alguém tenta encerrar o turno de outro, então lê que precisa de internet (o código sem internet não vale para esta ação).
  9. Venda do aparelho antigo que chega depois do encerramento vai para as Pendências do PDV (regra atual).
  10. Testes de integração (encerramento pelo aparelho novo e abertura em seguida; recusas; retaguarda com e sem contagem) e Vitest; ajudas `pdv-caixa`, `pdv-supervisor`, `loja-caixas` e `loja-aprovacoes`; revisão de segurança independente antes do merge.

**PDV-19 [x] Descartar a venda inteira exige supervisor (P)** — P0 · correção · decisão do PO de 21/12/2026
- Depende de: PDV-04, CX-04.
- Como **dono da loja**, quero que descartar a venda inteira peça a senha do supervisor, como o cancelamento do cupom nas frentes de caixa de mercado, para o operador não zerar uma venda sozinho.
- Exemplo: a operadora lançou 14 itens (R$ 212,40) e o cliente desistiu. Ela aperta F9, escolhe "Cliente desistiu" e toca em "Chamar supervisor". A Sara digita o PIN e a venda é descartada com o nome das duas.
- CA:
  1. Dado uma venda que só teve um lançamento (ainda na tela, com a remoção livre do último item ligada na loja, ou já desfeito), quando descarto, então sai só com o motivo, como antes: é o mesmo critério do "último item" da remoção.
  2. Dado uma venda que teve mais de um lançamento (na tela ou em espera, mesmo com os itens já removidos), quando descarto, então o caixa pede o motivo e o PIN de um supervisor com `pos.cancel_sale`; quem pede não aprova, mesmo tendo a permissão.
  3. Dado o evento de descarte, quando sobe sem a aprovação, com a aprovação de outra ação ou de outra venda, com total diferente do aprovado, ou com aprovação já usada, então vai para a quarentena (Loja → Pendências).
  4. Dado o descarte aprovado, então aparece em Loja → Aprovações com o tipo "Descarte de venda", o operador, o supervisor, o motivo e o total; e conta em Exceções por operador com quem autorizou.
  5. Dado o caixa sem internet, quando o supervisor usa o código sem internet, então vale dentro dos limites da loja e é reconferido na subida.
  6. Testes de integração e de unidade do servidor, Vitest do caixa; ajudas `pdv-venda`, `pdv-supervisor`, `loja-aprovacoes` e `loja-pendencias-pdv`; revisão de segurança independente antes do merge.
- Fora: a venda descartada continua sem tela própria na retaguarda (não vira venda); o rastro fica em Aprovações e em Pendências.

---

## Fase 12 — CPD (retaguarda), multiloja e Pix no caixa

A retaguarda é onde o pessoal faz o controle geral: lança as notas de entrada, precifica, mantém o cadastro, carrega balança e etiquetas, faz inventário e perdas, e acompanha os caixas. O recebimento (Compras) e a nota de entrada (Fiscal → notas de entrada, FIS-04a e FIS-04b) **já existem**; o que é novo é **precificar no mesmo fluxo** e levar o preço aos caixas e às etiquetas.

**CPD-01 [ ] Lançar a nota de entrada e precificar no mesmo fluxo (G)**
- Depende de: CAT-01; FIS-04a e FIS-04b (existentes). Com a CAT-03, vale para as tabelas além da padrão.
- CA:
  1. Dado uma NF-e de compra importada pelo XML, quando abro o recebimento pela nota, então cada linha mostra o produto do catálogo ligado (de-para pelo código do fornecedor ou pelo GTIN) ou a ação "Criar produto", que já traz nome, NCM, unidade e código de barras do XML.
  2. Dado o recebimento confirmado, quando o custo médio do item muda, então a tela seguinte é "Precificar": por linha, custo anterior, custo novo, preço atual, margem atual e **preço sugerido** pela margem ou pelo markup da categoria (ou do produto).
  3. Dado a sugestão, quando confirmo com "Aplicar preços" (uma linha, as marcadas ou todas), então o preço entra na tabela com nova versão, com histórico de quem e quando, e o `PriceChanged` é publicado. Nada muda sem confirmação.
  4. Dado um preço aplicado, quando os caixas sincronizam, então recebem o preço novo em menos de 1 minuto com rede, e a fila de etiquetas ganha as etiquetas de gôndola dos produtos alterados (CAT-04).
  5. Dado quem não tem `catalog.edit_price`, quando conclui o recebimento, então o passo "Precificar" aparece só para consulta, com "Peça a quem define os preços.", e fica a pendência "Notas recebidas sem precificação".
  6. Dado um item cujo preço sugerido fica abaixo do custo novo, ou cuja variação passa do limite da loja, quando reviso, então a linha vem destacada e exige confirmação individual.
  7. Dado a nota já precificada, quando reabro, então vejo o que foi aplicado e posso reprecificar; a entrada de estoque não é refeita.
  8. Teste de integração (Testcontainers): XML → recebimento → custo médio → sugestão → aplicar → versão da tabela e evento; repetir "Aplicar" não duplica.

**CPD-02 [ ] Validade, perdas e quebras (M)**
- **Prioridade P1 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Paridade: 26. Depende de: PP-28.
- CA: alerta de vencimento por lote (os lotes com validade já existem); baixa de perda com motivo e aprovação; relatório de perdas.

**CPD-03 [ ] Sugestão de compra por giro e curva ABC (M)**
- **Prioridade P1 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- CA: giro, cobertura em dias e ABC a partir das vendas; gera solicitação no módulo Compras, que já tem cotação.

**CPD-04 [ ] Inventário rotativo por loja (P)**
- Paridade: 26.
- CA: reusa o inventário cego existente, por local e categoria, sem fechar a loja.

**CPD-05 [ ] Painel da retaguarda: acompanhar caixas e lojas e conferir fechamentos (M)**
- Paridade: 8. Depende de: CX-02, CX-03, OFF-02.
- CA: uma tela com os caixas de todas as lojas (aberto, fechado, em conferência, sem enviar vendas há N horas); fila "Fechamentos a conferir" com esperado, contado e diferença por forma; atalhos para Pendências do PDV, divergências de estoque, notas sem precificação e vendas sem documento fiscal; restrição por loja se a PP-42 for aprovada.

**CPD-06 [ ] Multiloja: depósito central, transferência entre lojas e pedido de reposição (M)**
- Paridade: 27. Depende de: PDV-01; PP-28.
- CA: pedido da loja → separação → em trânsito → recebido com conferência; divergência registrada; sugestão por mínimo e máximo por local. Usa a transferência entre locais que já existe no Estoque.

**CAT-03 [ ] Tabelas de preço por loja e canal, atacado, promoções e remarcação em lote (M)**
- **Prioridade P1 (21/12/2026):** a parte que falta (CAT-03b) está detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026).
- Paridade: 25.
- CA: vigência com `valid_from`; preço de atacado por faixa de quantidade; promoção por regra; margem ou markup padrão por categoria; prévia do impacto na margem; `PriceChanged` chega aos caixas em menos de 1 min com rede.

**CAT-04 [ ] Etiquetas de gôndola e de produto (P)**
- **Prioridade P1 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Paridade: 24.
- CA: modelos por tamanho; fila de etiquetas ao mudar preço; reusa a base de etiqueta do Patrimônio.

**IMP-04 [ ] Etiqueta de balança: EAN-13 de peso ou preço (P)**
- **Prioridade P0 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Paridade: 23.
- CA: prefixo e formato configuráveis por loja; PLU; o caixa lê a etiqueta e lança peso ou preço; testes com as máscaras comuns.

**IMP-06 [ ] Carga de balança: exportar produtos para Toledo, Filizola e Urano (M)**
- **Prioridade P1 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Paridade: 23. Depende de: PP-19.
- CA: arquivo de carga nos formatos dos fabricantes escolhidos; setores de balança; reexportação ao mudar preço.

**PDV-08 [ ] Fiado com limite e venda por vendedor (M)**
- **Prioridade P1 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Depende de: PP-26.
- CA: limite por cliente; título na hora; bloqueio com inadimplência (reusa `ICustomerPaymentStats`); vendedor na venda e relatório de comissão. Só com rede.

**PDV-09 [ ] Relatórios de vendas por período, canal e unidade e painel do dono (M)**
- Paridade: 8.
- CA: relatórios com exportação no padrão da ADR 0045; filtros por período, canal, loja, operador e forma; painel do dono no celular com vendas do dia, caixas abertos e alertas.

**PDV-10 [ ] Margem real por venda no fechamento do caixa (M)**
- Superar: item 1. Depende de: PDV-05, CX-03.
- CA: margem por venda e por sessão com custo real de compra, impostos estimados e taxa da adquirente; só com `sales.view_cost`; relatório "vendas abaixo do custo".

**PDV-11 [ ] Modo treinamento do PDV (P)**
- CA: sessão marcada como treinamento, com faixa visível; não gera estoque, financeiro nem fiscal; nunca sincroniza como venda real.

**PDV-15 [ ] Pré-venda: o vendedor monta, o caixa recebe (M)**
- Depende de: PDV-02, PDV-03.
- CA: pré-venda criada num aparelho de vendedor, com número curto ou código de barras; o caixa a localiza, confere e recebe; a pré-venda não baixa estoque nem gera financeiro até ser paga; validade configurável; vendedor gravado na venda. Só com rede entre os aparelhos.

**PAG-02 [ ] Pix QR dinâmico no PDV, por qualquer PSP (M)**
- **Prioridade P1 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Paridade: 4. Depende de: PDV-03; adendo à ADR 0032.
- CA: porta `IPixChargeProvider` sem nada específico de banco; primeiro adaptador pelo Inter e a porta pronta para outro PSP; QR na tela do caixa; confirmação por webhook + reconsulta, levada ao caixa por SignalR; tempo limite com a opção "Conferir manualmente"; pagamento nasce `integration = PixApi`. Só com rede. Antecipada da Fase 16 pela revisão.

**IMP-03 [ ] Agente "BemAqui Ponte": impressão, gaveta, balança e base do TEF (G)**
- Depende de: SPK-01; PP-08. **Sobe para a Fase 11 se o SPK-01 mostrar que a impressora USB no Windows não funciona de forma simples pelo navegador.**
- CA: serviço Windows só em loopback, pareado ao aparelho por código de uso único, com conferência de `Origin` e assinatura de código; lista o spooler e varre a porta 9100; impressora de rede da cozinha; cópia do registro de eventos em disco; instalação assistida e atualização própria.

---

## Fase 13 — NFC-e (depende do EmissorFiscal)

**NFCE-00 [ ] (externa) NFC-e no EmissorFiscal (épico)** — repositório e frente do PO; pode começar antes do go-live (PP-41)
- Paridade: 2, 3. Depende de: SPK-02.
- CA: fases 0 a 2 de [07-emissor-fiscal.md](07-emissor-fiscal.md#41-fases): correção das lacunas 25 e 5 (afetam a NF-e de hoje), modelo 65, CSC, QR Code, contrato `NfceRequest`, reconciliação própria sem reenvio, cancelamento com prazo por UF e por substituição, **emissão central em contingência (lacuna 41)**, impressão como dados estruturados; homologação em SP. A dívida E14 resolvida antes do segundo cliente. Cada fase do `07` vira uma ou mais stories no repositório do Emissor.

**NFCE-01 [ ] Configuração fiscal do varejo (M)**
- **Prioridade P0 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Depende de: NFCE-00; PP-06.
- CA: regime Simples ou MEI; CSC cadastrado no Emissor e série por caixa; regras por NCM com "A confirmar com a contadora"; item apto (`fiscal_ready`) validado no cadastro, com a lista de campos confirmada pela contadora; `fiscal_environment_allowed` respeitado.

**NFCE-02 [ ] Emissão de NFC-e pela venda (G)**
- **Prioridade P0 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Paridade: 2. Depende de: NFCE-01; PP-14; QC-17.
- CA: modo configurável pelo tenant, loja a loja (NFC-e ou só cupom não fiscal); `pos.skip_fiscal`; `InvoiceType.NFCe` e `IssueNfceAsync`; a venda nunca espera a SEFAZ além do teto e segue `Pending`; DANFE NFC-e na bobina a partir dos dados do Emissor; rejeição vai para a fila de correção; pagamentos informados como não integrados; data de emissão conforme a QC-17.

**NFCE-08 [ ] Contingência com a SEFAZ fora do ar: o caixa segue emitindo (M)**
- **Prioridade P0 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Paridade: 2. Depende de: NFCE-02; lacuna 41 do Emissor; QC-01.
- CA: quando a loja tem internet e a SEFAZ não responde, o Emissor devolve a NFC-e em contingência e o caixa imprime o DANFE de contingência; a venda fica `AuthorizedInContingency` e passa a `Authorized` quando o Emissor transmite; relatório "NFC-e em contingência a transmitir", com o prazo; rejeição na transmissão vai para a fila de correção; nota normal que ficou sem resposta é cancelada por substituição. **Esta story é a dona do estado `AuthorizedInContingency`.**

**NFCE-03 [ ] Cancelamento e devolução fiscal (M)**
- **Prioridade P0 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Depende de: NFCE-02; PP-11.
- CA: cancelamento dentro do prazo com supervisor; fora do prazo, NF-e de devolução; converter cupom não fiscal em NFC-e depois, se a contadora do cliente orientar assim.

**NFCE-04 [ ] Venda sem internet em loja fiscal: servidor de assinatura na loja (épico)** — escopo firme desde 15/11/2026
- Paridade: 2. Depende de: IMP-03 (o agente em Windows); lacunas 13 a 16 e 21 do Emissor (fase 3 de lá); QC-01 e QC-12 por UF; consulta à certificadora. A PP-01 foi decidida pelo PO em 15/11/2026.
- CA: **um servidor de assinatura por loja** (não por caixa) assina `tpEmis=9` com certificado próprio da loja, de chave não exportável, separado do que fica no cofre central; os caixas da loja pedem a assinatura pela rede local; série própria de contingência; DANFE de contingência impresso sem internet; envio ao Emissor e transmissão quando a rede volta; alerta de prazo; inventário de certificados por loja; alerta de uso fora da série; procedimento de revogação escrito. Modo degradado "cupom agora, NFC-e depois" existe, desligado por padrão. Quebra prevista: servidor de assinatura e certificado; série e numeração; transmissão e prazo; rejeição tardia; inventário e alertas.

**NFCE-05 [ ] IBS/CBS na NFC-e e Simples pronto para janeiro de 2027 (M)**
- **Prioridade P0 (21/12/2026):** priorizada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026).
- Paridade: 3. Depende de: QC-04.
- CA: campos de IBS/CBS preenchidos conforme a Nota Técnica vigente; regras por regime com "A confirmar com a contadora". **Se a NFCE-02 for entregue perto de janeiro de 2027, esta story entra junto com ela**, não depois: a data de obrigatoriedade para o Simples precisa estar confirmada antes de ligar.

**NFCE-06 [ ] Tributos aproximados no cupom (P)**
- **Prioridade P0 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Depende de: NFCE-02; QC-10.
- CA: valor por item e total (Lei 12.741/2012) na NFC-e e no texto do cupom; fonte da alíquota configurável.

**NFCE-07 [ ] Emitente por loja: filial com CNPJ próprio (M)**
- Depende de: PP-15.
- CA: loja ligada a um estabelecimento com CNPJ e IE próprios; emissão pelo emitente da loja; adendo à ADR 0027 §2; A1 por loja ou da matriz conforme a decisão.

**PDV-14 [ ] NF-e modelo 55 no balcão para comprador com CNPJ (M)**
- Depende de: PDV-03; FIS-03a (emissão de NF-e, existente).
- CA: na venda de balcão, "Emitir NF-e" para cliente cadastrado com CNPJ e IE; usa a emissão de NF-e que já existe, com os dados da venda; a venda fica ligada à nota; não depende da NFC-e. Só com rede.

---

## Fase 14 — E-commerce

Trilha seguinte à do balcão (decisão do PO de 15/11/2026). Dependências na seção "Dependências e paralelismo".

**ECM-01 [ ] Loja virtual: host próprio, vitrine e busca (G)** — [story](stories/ECM-01-loja-virtual-vitrine.md)
- Depende de: CAT-01; adendo à ADR 0009 (rotas anônimas).
- CA: `tenant_domains.kind = Store`; identidade do comprador separada do backoffice (padrão da ADR 0040); páginas públicas com cache; categorias e variações; SEO básico; tema do tenant.

**ECM-02 [ ] Carrinho, checkout e reserva no estoque único (G)** — [story](stories/ECM-02-carrinho-checkout-reserva.md)
- Paridade: 35. Depende de: ECM-01, VND-01.
- CA: reserva com validade no mesmo estoque da loja física; frete por retirada ou faixa de CEP; consentimento e dados mínimos (LGPD).

**ECM-03 [ ] Pagamento online: Pix dinâmico e cartão (G)** — [story](stories/ECM-03-pagamento-online.md)
- Depende de: ECM-02, VND-01, PAG-02 (porta de Pix); PP-21.
- CA: Pix com webhook e reconsulta; cartão só por campos hospedados ou token do gateway, sem número de cartão passar pelo sistema; pedido pago vira venda de canal `Online`, sem sessão de caixa; taxa e prazo no financeiro.

**ECM-04 [ ] Gestão de pedidos, separação, NF-e automática, frete e expedição (M)** — [story](stories/ECM-04-pedidos-nfe-expedicao.md)
- Paridade: 37. Depende de: ECM-03; lacuna 25 e dívida E14 do Emissor.
- CA: estados Pago → Em separação → Faturado → Enviado → Entregue; NF-e 55 pelo fluxo existente; frete e etiqueta de envio; e-mail a cada estado.

**ECM-05 [ ] Cancelamento, devolução e estorno online (M)**
- CA: direito de arrependimento em 7 dias; estorno pelo meio original; NF-e de devolução.

**ECM-06 [ ] Marketplaces: Mercado Livre, Shopee, Amazon e Magalu (épico)**
- Paridade: 35, 36. Depende de: VND-01; PP-21 (direto ou por hub).
- CA: anúncio e estoque sincronizados; pedido do marketplace vira venda de canal próprio; NF-e por pedido. Quebra prevista: uma story G por marketplace, ou uma só se for por hub.

**ECM-07 [ ] Integração com Nuvemshop, Tray e Loja Integrada (épico)**
- Paridade: 38. Depende de: VND-01, CAT-01; lacuna 25 e dívida E14 do Emissor; PP-21.
- CA: produtos, estoque e pedidos sincronizados com a plataforma que o cliente já usa. Quebra prevista: uma story G por plataforma.
- **Versão reduzida, candidata a primeira entrega da trilha** (para cliente que já tem loja): pedido pago na Nuvemshop ou na Tray entra como venda de canal `Online` → baixa o estoque → emite a NF-e 55 → gera o recebível. Sem vitrine, sem checkout, sem gateway. Tamanho estimado: G para a primeira plataforma.

---

## Fase 15 — Alimentação: lanchonete, hamburgueria, trailer e restaurante

**CAT-05 [ ] Complementos, combos, observações, meio a meio e preço por horário (M)**
- Paridade: 16.
- CA: grupos com mínimo e máximo; preço do complemento; combo com troca de item; regra de preço para dois sabores; preço por horário; funciona sem rede.

**CAT-06 [ ] Ficha técnica, baixa de insumos e CMV teórico × real (G)**
- Paridade: 19.
- CA: receita por produto com perda e rendimento; `ConsumeOnSale` explode na venda; custo teórico e margem; relatório CMV teórico × real.

**KDS-01 [ ] Estações de preparo e comanda de produção impressa (M)**
- Paridade: 12. Depende de: IMP-02; **IMP-03 para impressora de rede** (sem a ponte, só impressora ligada ao próprio caixa).
- CA: produto → estação → impressora; impressão por estação com `print_jobs` idempotentes; reimpressão marcada; sem internet, o caixa que lançou imprime direto.

**KDS-02 [ ] KDS: tela da cozinha com prioridade (G)**
- Paridade: 12. Depende de: KDS-01.
- CA: aparelho registrado do tipo KDS; `Queued → InPreparation → Ready`; cores por tempo e prioridade; tempo real pelo `PosHub`, com rebusca de reserva; desfazer por 10 s; aviso de cancelamento; "Sem conexão" explícito.

**KDS-03 [ ] Painel do cliente "Na cozinha / Pedidos prontos" (M)**
- Superar: item 7. Depende de: KDS-01; PP-24.
- CA: reusa `/tv#token` e o `KioskHub` com a visão "pedidos" e escopo por loja; senha ou primeiro nome; som e destaque; some ao entregar ou após N min; sempre escuro.

**MESA-01 [ ] Mesas e mapa do salão (M)**
- Paridade: 9.
- CA: áreas, mesas e estados; mapa em tablet, em tempo real.

**MESA-02 [ ] Comandas e app do garçom (G)**
- Paridade: 9, 11. Depende de: MESA-01; PP-23.
- CA: comanda por mesa, cartão ou nome; lançar por rodada; enviar à cozinha; transferir e juntar com permissão; PWA do garçom por PIN em celular.

**MESA-03 [ ] Pré-conta, taxa de serviço e couvert (M)**
- Paridade: 9. Depende de: QC-05.
- CA: pré-conta impressa sem valor fiscal; taxa opcional, com retirada por `restaurant.waive_service`; couvert por pessoa.

**MESA-04 [ ] Split por pessoa e por item, com formas diferentes (G)**
- Paridade: 10. Depende de: PDV-03, MESA-02; PP-20.
- CA: partes iguais, por valor ou por itens; parte paga é preservada; rateio da taxa; arredondamento na última; NFC-e conforme a PP-20; teste de integração com 4 pagantes e 6 formas.

**MESA-05 [ ] Cardápio digital com QR na mesa (M)**
- Paridade: 13. Depende de: adendo à ADR 0009 (rota anônima).
- CA: QR por mesa abre o cardápio do catálogo; o cliente monta o pedido; o pedido entra na comanda depois da confirmação do garçom ou direto, por configuração.

**DLV-01 [ ] Pedido para viagem, retirada e delivery próprio com taxa de entrega (M)**
- Paridade: 15.
- CA: tipo do pedido (local, viagem, retirada, entrega); taxa por bairro ou raio; endereço e troco para o entregador.

**DLV-02 [ ] Site de delivery sem comissão (M)**
- Paridade: 13. Depende de: **ECM-01** (mesma base da loja virtual; se a Fase 14 não tiver sido aberta, a ECM-01 entra antes desta); adendo à ADR 0009.
- CA: cardápio online no host do tenant; pedido cai no gestor de pedidos e na cozinha; pagamento na entrega ou por Pix.

**DLV-03 [ ] Entregadores: acerto e roteirização (M)**
- Paridade: 15.
- CA: cadastro de entregadores; acerto por entrega ou diária; agrupamento de pedidos por rota.

**DLV-04 [ ] iFood no gestor de pedidos; 99Food e Keeta pelo Open Delivery (épico)**
- Paridade: 14. Depende de: PP-36.
- CA: pedido da plataforma entra no mesmo gestor, vai à cozinha e vira venda de canal próprio; cardápio e disponibilidade sincronizados. Quebra prevista: iFood (G) e Open Delivery (G).

**DLV-05 [ ] Robô de pedidos no WhatsApp (G)**
- Paridade: 18. Depende de: PP-36; ADR 0041.
- CA: o cliente monta o pedido pela conversa; o pedido cai no gestor; consentimento e descadastro conforme a ADR 0041.

**FID-01 [ ] Cupom de desconto (P)**
- Paridade: 17.
- CA: código com vigência, limite de uso e regra; aplicado no PDV e no site; relatório de uso.

**FID-02 [ ] Fidelidade por pontos e cashback (M)**
- Paridade: 17. Depende de: PP-26 (finalidade nova para o CPF).
- CA: acúmulo por venda identificada, com consentimento; resgate como forma de pagamento; saldo como passivo no financeiro; só com rede.

---

## Fase 16 — Supermercado, padaria e pagamentos integrados

**IMP-05 [ ] Balança no caixa e venda por quilo (M)**
- **Prioridade P0 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Paridade: 21, 23. Depende de: IMP-03 ou WebSerial; PP-19.
- CA: leitura de peso por serial; protocolos por perfil (Toledo, Filizola; a validar); no self-service por quilo, pesar lança o item na venda ou abre a comanda (quando o módulo Restaurante existir).

**PDV-12 [ ] PDV de alto volume (M)**
- Paridade: 22.
- CA: 200 itens por venda sem degradar; consulta de preço; cancelamento com supervisor por atalho; teste de carga marcado como `LoadTest`.

**PDV-13 [ ] Totem de autoatendimento com pagamento integrado (G)**
- Paridade: 20. Depende de: PAG-02, PAG-03 ou PAG-04.
- CA: modo totem do app `/pdv`; pedido e pagamento sem operador; envio à cozinha e senha no painel.

**PAG-03 [ ] TEF: primeiro provedor (G)**
- **Prioridade P1 (21/12/2026):** detalhada em [Lacunas para competir](#lacunas-para-competir-planejado-em-21122026); vale o texto de lá.
- Paridade: 4. Depende de: IMP-03; PP-18.
- CA: `TefTerminal` pelo agente; valor enviado à máquina, retorno com NSU e bandeira; estado `Unknown` tratado; estorno; NFC-e como pagamento integrado; queda para o modo manual.

**PAG-04 [ ] SmartPOS Android: PDV na maquininha (épico)**
- Paridade: 7, 11. Depende de: PP-18.
- CA: casca Android fina (Capacitor) com o SDK do fabricante; `SmartPosTerminal`; venda e app do garçom rodam na maquininha. Quebra prevista: a casca e o primeiro fabricante (G); cada fabricante seguinte (M a G).

**PAG-05 [ ] Conciliação de cartões por arquivo ou API da adquirente (M)**
- Paridade: 28. Depende de: CX-03.
- CA: `IAcquirerStatementProvider`; confere taxa prevista × cobrada; aponta divergência; baixa os títulos da adquirente.

**PAG-06 [ ] Link de pagamento Pix ou cartão (M)**
- Paridade: 34. Depende de: PAG-02; PP-21; adendo à ADR 0009 (rota anônima).
- CA: link gerado da venda, da OS ou do orçamento; baixa automática ao pagar.

**PAG-07 [ ] Conciliação por Open Finance (G)**
- Superar: item 8. Depende de: PAG-05.
- CA: extrato bancário e de cartão por Open Finance, ligado ao caixa do PDV. Só com demanda; provedor a escolher.

**CAT-07 [ ] Padaria: encomendas e ordem de produção por receita (M)**
- Paridade: 29. Depende de: CAT-06.
- CA: encomenda com data, sinal e retirada; receita `ProduceToStock` registra a fornada (consome insumos, entra produto); ordem de produção do dia a partir das encomendas.

---

## Fase 17 — Oficina e prestação de serviços

**OFI-01 [ ] OS de serviço: veículo ou equipamento, status e checklist com fotos (G)**
- Paridade: 30, 31. Depende de: VND-01.
- CA: OS com placa, km e modelo; status por etapa; checklist de entrada com fotos visíveis ao cliente.

**OFI-02 [ ] Orçamento da OS e aprovação do cliente por link (M)**
- Paridade: 32. Depende de: adendo à ADR 0009 (rota anônima).
- CA: envio por WhatsApp ou e-mail; aprovação online registrada; a OS só executa o aprovado.

**OFI-03 [ ] Execução: mão de obra por técnico, peças reservadas e baixadas (M)**
- Paridade: 33.
- CA: horas por técnico; peças com código de barras reservadas e baixadas pelo Estoque; comissão em relatório.

**OFI-04 [ ] Fechamento: pagamento pelo PDV, NFS-e + NFC-e ou NF-e, garantia (G)**
- Paridade: 33. Depende de: QC-06.
- CA: pagamento pelo `IOrderPayments`; documento fiscal misto conforme a contadora; garantia reusa `warranty_defaults`.

**OFI-05 [ ] Histórico por veículo, portal do cliente e lembrete de revisão (M)**
- Paridade: 30, 34. Superar: item 3. Depende de: adendo à ADR 0009, se o histórico for aberto por link.
- CA: histórico por veículo ou cliente, visível ao cliente pelo portal; lembrete de revisão por data ou km.

---

## Lacunas para competir (planejado em 21/12/2026)

Pedido do PO em 21/12/2026: mapear o que falta para competir em supermercado e nos ramos derivados (mercearia, açougue, padaria, loja, lanchonete e restaurante) e deixar as stories escritas. O levantamento, o benchmark, as tabelas por área, o caminho mínimo e os riscos estão em [mapa-lacunas-varejo-2026-12-21.md](mapa-lacunas-varejo-2026-12-21.md).

**Todas as stories desta seção estão planejadas, não iniciadas.** Nenhuma muda código agora. Ganham arquivo em `stories/` quando forem abertas, como as das Fases 10 e 11.

Como ler:
- **Prioridade:** **P0** = necessário para o primeiro mercado real operar; **P1** = necessário para competir; **P2** = diferencial.
- **Nova** = não existia no backlog. **Detalha** = a story já existia numa fase com critério de aceite curto; o texto daqui passa a valer, e a entrada antiga aponta para cá.
- Regra fiscal escrita aqui é sempre "a confirmar com a contadora" (perguntas QC do [06](06-pendencias-riscos.md)); nenhuma foi confirmada.
- **PDV-18 e PDV-19 estão reservados** para o turno abandonado e para o descarte da venda com supervisor, escritos por outra frente. Não são definidos aqui.

### Ordem: o caminho mínimo do primeiro mercado (P0)

| Etapa | Stories, nesta ordem | Observação |
|---|---|---|
| 0. Destravar | PDV-18, PDV-19 (outra frente), PDV-20 | Correções; vêm antes de tudo |
| 1. Papelada fiscal | NFCE-09 | Começa no dia 1; espera SEFAZ e contadora |
| 2. Cupom fiscal | NFCE-01 → NFCE-02 → NFCE-06 → NFCE-05 → NFCE-08 → NFCE-03 → NFCE-11 | Em paralelo com a etapa 3 |
| 3. Hardware da loja | SPK-01 → IMP-02 → IMP-04 → IMP-05 | Depende do kit (PP-19) |
| 4. Piloto | INFRA-02; E2E do fluxo fiscal; rodada completa do CI | Loja parceira |

Depois do piloto (P1), para mercado: PAG-02 → PAG-08 → IMP-06 → CAT-04 → CAT-03b → CPD-01 → CPD-02 → PDV-21 → PDV-08 → CPD-07 → PDV-09 e PDV-10 → PAG-03 e NFCE-10 → NFCE-04. Para lanchonete e restaurante: CAT-05 → KDS-01 → DLV-04 → MESA-01 a 04.

### Prioridade de todas as stories de varejo ainda abertas

Stories novas em **negrito**. As que não aparecem (oficina, e-commerce, marketplaces) seguem as suas frentes.

| Prioridade | Stories |
|---|---|
| **P0** | PDV-18, PDV-19, **PDV-20**, **NFCE-09**, NFCE-01, NFCE-02, NFCE-06, NFCE-05, NFCE-08, NFCE-03, **NFCE-11**, SPK-01, IMP-02, IMP-04, IMP-05, INFRA-02 |
| **P1** | PAG-02, **PAG-08**, PAG-03, **NFCE-10**, PAG-05, PDV-08, **PAG-09**, IMP-06, IMP-03, NFCE-04, NFCE-07, PDV-14, CAT-03b, CAT-04, **FID-03**, CPD-01, CPD-02, CPD-03, **CPD-07**, CPD-05, CPD-06, **PDV-21**, **PDV-23**, **CX-05**, **CX-06**, **CX-07**, PDV-09, PDV-10, PDV-15, CAT-05, KDS-01, DLV-04, MESA-01, MESA-02, MESA-03, MESA-04 |
| **P2** | **NFCE-12** (sobe para P1 com o primeiro cliente fora do Simples), **PDV-22**, **PDV-24**, **CPD-08**, CPD-04, PDV-11, PDV-12, PDV-13, PAG-04, PAG-06, PAG-07, FID-01, FID-02, CAT-06, CAT-07, KDS-02, KDS-03, MESA-05, DLV-01, DLV-02, DLV-03, DLV-05 |

### Correções e rotina do caixa

**PDV-20 [ ] Registro do aparelho: mensagem certa para quem não pode registrar (P)** — P0 · correção · nova · planejada, não iniciada
- Depende de: PDV-01.
- Como **operador de caixa**, quero que o caixa me diga a quem pedir quando o aparelho ainda não foi registrado, para não achar que o sistema está com defeito.
- Exemplo: a operadora entra em `/pdv` num computador novo, toca em "Registrar este aparelho" e hoje lê "Não foi possível carregar as lojas. Você não tem acesso". Ela não tem `pos.manage_devices`, e a tela não diz isso.
- CA:
  1. Dado um aparelho não registrado e uma pessoa sem `pos.manage_devices`, quando abre `/pdv`, então lê "Este aparelho ainda não é um caixa. Peça ao dono ou ao gerente para registrar." e não vê o botão de registrar nem mensagem de erro de acesso.
  2. Dado a mesma tela e uma pessoa com a permissão, quando abre, então o registro segue como hoje (código do autenticador e aviso ao Proprietário).
  3. Dado um caixa que já tem aparelho, quando alguém com a permissão vai trocar, então a confirmação diz qual é o aparelho atual, quando ele foi usado pela última vez e o que acontece: o histórico fica e o aparelho antigo só consegue subir o que ainda não enviou.
  4. Dado uma empresa de demonstração, quando o aparelho atual é o simulado pelo roteiro, então a confirmação avisa que trocar é seguro e que o ambiente volta ao estado inicial de madrugada.
  5. Ajuda `pdv-venda` (ou a do registro) atualizada; Vitest dos três textos.

**CX-05 [ ] Teto de dinheiro e horário da abertura sem rede conferidos no servidor (P)** — P1 · correção · nova · planejada, não iniciada
- Depende de: CX-01, OFF-03.
- Como **dono da loja**, quero que o servidor também confira o teto de dinheiro e o horário de abertura, para não depender só do aparelho do caixa.
- Exemplo: teto de R$ 1.500,00 no caixa 02. Um aparelho com a versão antiga recebe a 12ª venda em dinheiro e passa a ter R$ 1.730,00 na gaveta sem sangria.
- CA:
  1. Dado o teto de R$ 1.500,00, quando sobem vendas em dinheiro que levam o caixa a R$ 1.730,00 sem sangria no meio, então as vendas entram (venda concluída nunca é recusada) e nasce a pendência "Dinheiro acima do teto", com caixa, operador, valor e hora.
  2. Dado um turno aberto sem rede, quando o horário da abertura é anterior ao último horário do servidor que o aparelho conhecia, então o turno entra e nasce a pendência "Abertura com horário inválido".
  3. Dado Loja → Pendências, quando abro, então as duas aparecem com filtro próprio e contam no card de pendências do Início.
  4. Teste de integração (Testcontainers) dos dois casos.

**CX-06 [ ] Sangria pelo supervisor e recontagem no próprio caixa (M)** — P1 · nova · planejada, não iniciada
- Depende de: CX-02, PDV-04, OFF-03.
- Como **fiscal de caixa**, quero fazer a sangria e acompanhar a recontagem no próprio caixa com o meu PIN, para não parar a fila nem mandar todo fechamento com diferença para a retaguarda.
- Exemplo: o caixa 03 chega a R$ 1.200,00 e avisa a sangria. A operadora não tem `pos.cash_out`. Hoje alguém com a permissão precisa entrar no caixa no lugar dela.
- CA:
  1. Dado o aviso de sangria e um operador sem `pos.cash_out`, quando ele toca em "Chamar supervisor", então o supervisor informa o PIN, o valor e o motivo, e a sangria fica gravada com os dois nomes, sem trocar o operador do turno.
  2. Dado um fechamento com diferença acima da tolerância, quando o operador confirma a contagem, então o caixa oferece "Recontar com supervisor" uma única vez; a recontagem substitui a primeira, as duas ficam na trilha, e nem o operador nem o supervisor veem o valor esperado.
  3. Dado a recontagem ainda acima da tolerância, quando confirmada, então o turno segue para conferência na retaguarda, como hoje.
  4. Dado o caixa sem internet, quando o supervisor usa o código sem internet, então a sangria vale dentro dos limites sem rede da loja e é reconferida na subida; fora deles, vai para a quarentena.
  5. Teste de integração: sangria autorizada por supervisor sem `pos.cash_out` é recusada; a mesma autorização não vale duas vezes.
  6. Ajudas `pdv-supervisor` e `pdv-fechar-caixa` atualizadas.

**CX-07 [ ] Sangrias, suprimentos e descontos numa lista só (P)** — P1 · nova · planejada, não iniciada
- Depende de: CX-04, PDV-07.
- Como **gerente**, quero ver numa tela todas as sangrias, suprimentos e descontos do período, para achar padrão por operador sem abrir turno por turno.
- Exemplo: em dezembro, o operador A deu 41 descontos dentro do limite, somando R$ 612,30; a média dos outros é 6.
- CA:
  1. Dado Loja → Caixas, quando abro a aba "Movimentos", então vejo sangrias e suprimentos de todos os turnos do período, com loja, caixa, operador, quem autorizou, motivo e valor, e totais por operador.
  2. Dado Loja → Vendas, quando abro a aba "Descontos", então vejo cada desconto e troca de preço (dentro ou acima do limite), com venda, item, de quanto para quanto, operador e quem autorizou, e totais por operador.
  3. As duas exportam no padrão da ADR 0045; só quem tem `sales.view` vê; valores de custo não aparecem.
  4. Ajuda das duas abas; teste de integração dos totais.

**PDV-21 [ ] Consulta de preço no caixa e terminal de consulta (M)** — P1 · nova · planejada, não iniciada
- Depende de: PDV-02, OFF-01. Com a IMP-04, lê etiqueta de balança; com a CAT-03b, mostra o preço por quantidade.
- Como **operador** (e como **cliente**, no terminal), quero ver o preço de um produto sem lançar na venda, para responder na hora e evitar cancelamento de item.
- Exemplo: o cliente pergunta quanto está o café. O operador aperta a tecla de consulta, bipa e lê "Café 500 g — R$ 18,90 · leve 3 por R$ 17,90 cada · oferta até 24/12".
- CA:
  1. Dado a tela de venda, quando aciono "Consultar preço" (tecla própria, sem reaproveitar a F11) e bipo ou digito um código, então vejo nome, unidade, preço, preço por quantidade e promoção vigente, e **nada entra na venda**.
  2. Dado a consulta aberta, quando escolho "Lançar", então o item entra na venda como uma leitura normal; Esc fecha sem lançar.
  3. Dado o caixa sem internet, quando consulto, então a resposta vem do catálogo do aparelho.
  4. Dado um aparelho registrado com o tipo "Consulta", quando abre, então mostra só a tela de consulta, em fonte grande, sem operador, sem venda e sem preço de custo; volta à tela inicial depois de 10 s parado.
  5. Dado uma etiqueta de balança (IMP-04), quando bipada na consulta, então mostra o produto, o peso e o total da etiqueta.
  6. Ajuda da consulta; Vitest; o terminal entra na lista de tipos de aparelho com teste de que não alcança rota de venda.

**PDV-22 [ ] Segunda tela para o cliente e repetir o último item (P)** — P2 · nova · planejada, não iniciada
- Depende de: PDV-02.
- Como **cliente**, quero ver os itens e o total enquanto o operador passa a compra, para conferir sem pedir.
- Exemplo: monitor virado para o cliente mostrando "Arroz 5 kg R$ 27,90 · Total R$ 143,20" e, no pagamento, o QR do Pix.
- CA:
  1. Dado um caixa com segundo monitor, quando abro "Tela do cliente", então uma janela mostra o último item, a lista, o total e o troco, atualizada a cada lançamento, sem nenhum botão.
  2. Dado o pagamento em Pix dinâmico (PAG-02), quando o QR é gerado, então ele aparece na tela do cliente.
  3. Dado um item recém-lançado, quando aperto a tecla de repetir, então o mesmo item entra de novo, com o bip.
  4. Sem segundo monitor, nada muda. Vitest; ajuda.

**PDV-23 [ ] Restrição de venda por idade e por horário (P)** — P1 · nova · planejada, não iniciada
- Depende de: CAT-01, PDV-02. Regras de horário variam por município: o sistema só aplica o que a loja configurar.
- Como **dono da loja**, quero que o caixa lembre o operador de conferir a idade e bloqueie a venda fora do horário permitido, para reduzir o risco de multa.
- Exemplo: categoria "Bebidas alcoólicas" marcada com "só para maiores de 18". Ao bipar a primeira cerveja da venda, o caixa pergunta "Cliente tem 18 anos ou mais?".
- CA:
  1. Dado uma categoria (ou produto) marcada com idade mínima, quando o primeiro item dela entra na venda, então o caixa pede a confirmação da idade uma vez por venda; "Não" remove o item sem pedir supervisor e registra a recusa.
  2. Dado uma janela de horário proibido na loja para a categoria (ex.: das 23h às 6h), quando o item é bipado nesse horário, então o caixa recusa com "Venda não permitida neste horário." e o som de erro.
  3. Dado o caixa sem internet, quando ocorre qualquer um dos dois casos, então a regra vale igual, pelo catálogo do aparelho.
  4. Dado Loja → Pendências ou o relatório de exceções, quando consulto, então vejo confirmações e recusas por operador.
  5. Vitest; teste de integração da descida da regra no catálogo do caixa; ajuda.

**PDV-24 [ ] Autoatendimento (self-checkout) (G)** — P2 · nova · planejada, não iniciada
- Depende de: PAG-02 e PAG-08 ou PAG-03; IMP-05; NFCE-02. Raro em loja pequena; só com cliente pedindo.
- Como **cliente**, quero passar e pagar minha compra sozinho, para não esperar na fila.
- Exemplo: caixa de autoatendimento com limite de 15 itens; item com restrição de idade chama o fiscal.
- CA:
  1. Dado um aparelho do tipo "Autoatendimento", quando o cliente bipa, então a venda anda sem operador, só com pagamento integrado (Pix ou cartão); dinheiro não é oferecido.
  2. Dado item pesável, quando bipado, então pede o peso da balança (IMP-05); sem balança, o item não é vendido ali.
  3. Dado remoção de item, restrição de idade ou erro de pagamento, quando ocorre, então a tela chama o fiscal, que libera com o PIN (regra da PDV-04).
  4. Dado o painel do fiscal, quando há autoatendimentos abertos, então mostra o estado de cada um e os chamados.
  5. Cada autoatendimento tem turno próprio, sem gaveta; E2E do fluxo no fechamento da feature.

### Fiscal

**NFCE-09 [ ] Assistente da primeira emissão de NFC-e: certificado, credenciamento e CSC (M)** — P0 · nova · planejada, não iniciada
- Depende de: FIS-02a (tela do certificado, existente); NFC-e no EmissorFiscal (em produção); PP-06 (UF).
- Como **dono da loja**, quero um passo a passo que me leve do certificado até uma nota de teste autorizada, para ligar o cupom fiscal sem depender de suporte.
- Exemplo: loja em SP. Passo 1, enviar o A1; passo 2, conferir o credenciamento de NFC-e; passo 3, gerar o CSC no portal da SEFAZ e colar o identificador e o código; passo 4, emitir uma nota de teste de R$ 1,00 em homologação; passo 5, ligar a produção.
- CA:
  1. Dado Configurações → Fiscal, quando abro "Ligar a NFC-e", então vejo os passos com o estado de cada um (feito, pendente, com erro) e posso sair e voltar sem perder o que fiz.
  2. Dado o passo do CSC, quando escolho a UF, então vejo o roteiro daquela UF (texto da ajuda, por UF atendida) e os campos de identificador e código, para homologação e para produção em separado; o código é guardado cifrado e nunca reaparece inteiro.
  3. Dado certificado e CSC de homologação, quando toco em "Emitir nota de teste", então sai uma NFC-e em homologação e a tela mostra "Autorizada" ou a rejeição traduzida, com o que corrigir (CSC de produção em homologação, certificado de outro CNPJ, inscrição não credenciada).
  4. Dado a nota de teste autorizada, quando ligo a produção, então a ação exige o Proprietário, fica auditada e respeita `fiscal_environment_allowed`.
  5. Dado o certificado a 30 dias do vencimento, quando o dia vira, então o Proprietário recebe o aviso.
  6. UF sem roteiro escrito aparece como "ainda não atendida", com o contato; não há campo livre para tentar.
  7. Ajuda por UF atendida; teste de integração com o emissor simulado.

**NFCE-01 [ ] Configuração fiscal do varejo (M)** — P0 · detalha a entrada da Fase 13 · planejada, não iniciada
- Depende de: NFCE-09; PP-06; lista de campos a confirmar com a contadora.
- Como **responsável pelo cadastro**, quero saber quais produtos estão prontos para sair no cupom fiscal e corrigir os que não estão, para o caixa nunca parar por cadastro.
- Exemplo: 8.000 produtos importados por planilha; 312 sem NCM e 95 de substituição tributária sem CEST. A tela lista os 407 com o que falta em cada um.
- CA:
  1. Dado o regime da empresa (Simples, MEI ou normal), quando configuro o varejo, então escolho a série por caixa e as regras de venda ao consumidor por grupo de tributação, todas com o chip "A confirmar com a contadora" até alguém confirmar.
  2. Dado um produto, quando salvo, então ele é marcado como apto ou não apto (`fiscal_ready`) pela lista de campos obrigatórios (NCM, origem, unidade, grupo de tributação e CEST quando o grupo pede).
  3. Dado Produtos, quando filtro por "Não aptos para a NFC-e", então vejo o que falta em cada um e corrijo em lote por NCM (ex.: aplicar o mesmo grupo a todos os itens do NCM 2202.10.00).
  4. Dado uma loja em modo NFC-e, quando o caixa sincroniza, então recebe a marca de apto; item não apto bipado mostra "Produto sem cadastro fiscal. Chame o responsável." e não entra na venda.
  5. Dado a importação por planilha (CAT-02), quando importo, então as colunas fiscais entram e o relatório final conta aptos e não aptos.
  6. Teste de integração da marca e da descida ao caixa; ajuda.

**NFCE-02 [ ] Emissão de NFC-e pela venda do caixa (G)** — P0 · detalha a entrada da Fase 13 · planejada, não iniciada
- Depende de: NFCE-01; PP-14 (caminho PDV → BemAqui → Emissor); QC-17 (data de emissão).
- Como **operador de caixa**, quero que o cupom fiscal saia sozinho quando concluo a venda, para entregar a nota sem passo a mais e sem segurar a fila.
- Exemplo: venda de R$ 87,40, R$ 50,00 em dinheiro e R$ 37,40 no débito. Em até 3 s o cupom sai com a chave, o QR Code e os dois pagamentos. Se a SEFAZ demorar mais que o teto, a venda termina, o cliente leva o comprovante com "Nota em processamento" e a nota chega depois.
- CA:
  1. Dado uma loja em modo NFC-e e uma venda concluída com rede, quando a venda sobe, então o servidor monta a nota (itens, tributos pelas regras da NFCE-01, pagamentos com o `tPag` de cada forma, CPF se informado) e pede a emissão ao Emissor, com chave de idempotência igual ao id da venda.
  2. Dado a autorização, quando a resposta chega, então o caixa imprime o DANFE NFC-e na bobina (58 e 80 mm) com chave, QR Code e protocolo, a partir dos dados do Emissor.
  3. Dado que a resposta não chega no teto configurado (padrão 8 s), quando o teto estoura, então a venda fica `Pending` no fiscal, o operador segue para o próximo cliente e a nota é reconsultada sem reemitir.
  4. Dado uma rejeição, quando chega, então a venda vai para a fila "Notas a corrigir" com o motivo traduzido; corrigido o cadastro, "Emitir de novo" usa a mesma venda.
  5. Dado a mesma venda enviada duas vezes, quando o segundo envio chega, então não sai segunda nota (teste com 20 envios em paralelo).
  6. Dado quem tem `pos.skip_fiscal` numa loja em modo NFC-e, quando conclui sem nota, então a venda entra no relatório de vendas sem documento fiscal, com o motivo.
  7. Dado Loja → Vendas, quando abro a venda, então vejo a situação da nota, a chave, o XML e a reimpressão do DANFE.
  8. Pagamento sem integração é informado como não integrado; com TEF, maquininha ou Pix integrados, vale a NFCE-10.
  9. Teste de integração (Testcontainers) com o emissor simulado: autorizada, rejeitada, sem resposta e reenvio. E2E do fluxo no fechamento da feature.

**NFCE-06 [ ] Tributos aproximados no cupom (P)** — P0 · detalha a entrada da Fase 13 · planejada, não iniciada
- Depende de: NFCE-02; QC-10 (fonte da alíquota).
- Como **dono da loja**, quero o valor aproximado dos tributos no cupom, para cumprir a Lei 12.741/2012.
- Exemplo: cupom de R$ 87,40 com a linha "Tributos aproximados: R$ 11,62 federal, R$ 15,73 estadual. Fonte: tabela de 12/2026".
- CA:
  1. Dado a tabela de alíquotas aproximadas por NCM carregada, quando a nota é montada, então cada item leva o valor aproximado e o cupom mostra o total por esfera e a fonte.
  2. Dado um NCM fora da tabela, quando a nota é montada, então o item sai sem o valor, a nota não é barrada e o produto entra numa lista "NCM sem alíquota aproximada".
  3. Dado uma tabela nova, quando importada, então vale a partir da data de vigência e a anterior fica no histórico.
  4. O cupom não fiscal também mostra a linha quando a loja tem a tabela. Teste de unidade do cálculo.

**NFCE-05 [ ] IBS e CBS na NFC-e (M)** — P0 enquanto a data de janeiro de 2027 para o Simples não for descartada (QC-04) · mantém o texto da Fase 13 · planejada, não iniciada

**NFCE-08 [ ] SEFAZ fora do ar: o caixa segue emitindo (M)** — P0 · detalha a entrada da Fase 13 · planejada, não iniciada
- Depende de: NFCE-02; contingência no Emissor (lacuna 41 de lá); QC-01 (regra e prazo por UF).
- Como **dono da loja**, quero continuar vendendo com nota quando a SEFAZ cai, para não fechar a loja num sábado de movimento.
- Exemplo: sábado, 18h10, a SEFAZ para de responder. As vendas seguintes saem com o cupom de contingência. Às 19h25 ela volta e as 143 notas são transmitidas sozinhas.
- CA:
  1. Dado a loja com internet e a SEFAZ sem responder, quando a venda é concluída, então o Emissor devolve a nota em contingência e o caixa imprime o DANFE de contingência; a venda fica `AuthorizedInContingency`.
  2. Dado a SEFAZ de volta, quando o Emissor transmite, então a venda passa a `Authorized` sem ação do operador.
  3. Dado Loja → Vendas, quando filtro "Em contingência", então vejo as notas a transmitir, há quanto tempo e o prazo; perto do prazo, o gerente é avisado.
  4. Dado uma rejeição na transmissão, quando chega, então a nota vai para "Notas a corrigir".
  5. Dado uma nota normal que ficou sem resposta e depois saiu em contingência, quando a primeira é localizada, então é cancelada por substituição, sem duplicar a venda.
  6. Teste de integração com o emissor simulado alternando SEFAZ no ar e fora.

**NFCE-03 [ ] Cancelamento e devolução fiscal (M)** — P0 · detalha a entrada da Fase 13 · planejada, não iniciada
- Depende de: NFCE-02; PDV-04; PDV-06; prazo de cancelamento por UF (a confirmar).
- Como **fiscal de caixa**, quero que cancelar a venda cancele a nota, e que a devolução gere o documento certo, para o estoque, o caixa e o fiscal baterem.
- Exemplo: venda de R$ 54,90 cancelada 6 minutos depois, com o PIN do supervisor: a NFC-e é cancelada na SEFAZ. Devolução de um item de R$ 19,90 três dias depois: sai a nota de devolução e o vale-troca.
- CA:
  1. Dado uma venda com NFC-e autorizada dentro do prazo da UF, quando o supervisor aprova o cancelamento (PDV-04), então a nota é cancelada, e só com o cancelamento homologado a venda fica `Cancelled`; se a SEFAZ recusar, a venda não é cancelada e o motivo aparece.
  2. Dado a venda fora do prazo, quando tento cancelar, então o caixa oferece a devolução (PDV-06) no lugar.
  3. Dado uma devolução aprovada de venda com nota, quando concluída, então sai a nota de devolução referenciando a original (modelo a confirmar com a contadora), no mesmo passo do estoque e do reembolso.
  4. Dado um cupom não fiscal antigo, quando a contadora do cliente orientar, então "Emitir a nota desta venda" gera a NFC-e depois, uma única vez.
  5. Teste de integração dos três caminhos.

**NFCE-10 [ ] Pagamento integrado informado na NFC-e (M)** — P1 · nova · planejada, não iniciada
- Depende de: NFCE-02 e pelo menos uma integração de pagamento (PAG-02, PAG-08 ou PAG-03). Cronograma por UF a confirmar na norma de cada estado.
- Como **dono de loja em estado que exige o pagamento vinculado à nota**, quero que a nota leve os dados da transação do cartão e do Pix, para ficar regular sem digitação.
- Exemplo: venda de R$ 120,00 no crédito pela maquininha integrada. A nota sai com o pagamento marcado como integrado, o CNPJ da credenciadora, a bandeira e o número da autorização.
- CA:
  1. Dado um pagamento com `integration` diferente de `Manual`, quando a nota é montada, então o grupo do cartão vai preenchido com credenciadora, bandeira e autorização vindos da transação, nunca digitados.
  2. Dado um Pix confirmado pela API, quando a nota é montada, então leva o identificador da transação.
  3. Dado uma loja em UF marcada como "exige pagamento integrado", quando o operador escolhe cartão manual, então o caixa avisa (ou bloqueia, por configuração da loja) e a escolha fica registrada.
  4. Dado o estorno de um pagamento integrado, quando a venda é cancelada, então o cancelamento fiscal só anda com o estorno confirmado.
  5. Nenhum dado de cartão além de bandeira, autorização e quatro últimos dígitos é guardado. Teste de integração do grupo de pagamento.

**NFCE-11 [ ] Pacote do mês para a contabilidade (M)** — P0 · nova · planejada, não iniciada
- Depende de: NFCE-02; FIS-03a e FIS-04a (existentes).
- Como **dono da loja**, quero mandar para a contadora, todo mês, os XMLs e um resumo, para ela fechar o mês sem me pedir arquivo por arquivo.
- Exemplo: dia 1º, 3h. O sistema monta o pacote de dezembro: 9.412 NFC-e, 31 canceladas, 14 notas de entrada, o resumo por CFOP e por forma de pagamento, e manda o link para o e-mail da contadora.
- CA:
  1. Dado Fiscal → Contabilidade, quando escolho o mês, então baixo um arquivo compactado com os XMLs autorizados, cancelados e inutilizados de NFC-e e NF-e de saída, os XMLs das notas de entrada e um resumo em planilha (totais por dia, CFOP, situação tributária e forma de pagamento).
  2. Dado o e-mail da contabilidade cadastrado e o envio automático ligado, quando o mês vira, então o pacote é gerado por rotina com `tenantId` e o link (com validade e acesso auditado) é enviado; XML não vai como anexo.
  3. Dado nota em contingência ainda não transmitida ou venda sem nota no mês, quando o pacote é gerado, então o resumo destaca a pendência.
  4. Dado um mês com 50 mil notas, quando gerado, então roda fora da requisição e avisa quando termina (teste de carga marcado como `LoadTest`).
  5. Só `fiscal.view` baixa; cada download é auditado. Ajuda; teste de integração do conteúdo do pacote.

**NFCE-12 [ ] SPED: EFD ICMS/IPI e EFD Contribuições (épico)** — P2 (P1 com o primeiro cliente fora do Simples) · nova · planejada, não iniciada
- Depende de: NFCE-02, NFCE-11; decisão do PO sobre gerar o arquivo ou entregar o dado para o sistema da contabilidade; contadora.
- Como **contadora de um cliente do regime normal**, quero o arquivo da escrituração gerado pelo sistema, para não redigitar o movimento.
- Exemplo: mercado no Lucro Presumido com 12 mil notas por mês; a contadora importa o arquivo no programa validador e ele passa sem erro de estrutura.
- CA (da primeira entrega; quebra prevista: cadastros e blocos de documentos; apuração; inventário; Contribuições):
  1. Dado um mês fechado, quando gero o arquivo, então ele passa no programa validador oficial sem erro de estrutura.
  2. Dado empresa do Simples, quando abro a tela, então vejo que a escrituração em regra não é exigida e o atalho para o pacote do mês (NFCE-11).
  3. Decisão registrada em ADR antes de abrir: gerar o SPED ou integrar com os sistemas de contabilidade mais usados.

### Balança e impressão

**IMP-02 [ ] Impressão direta, corte e gaveta (M)** — P0 · mantém o texto da Fase 11, com dois acréscimos · planejada, não iniciada
- Depende de: IMP-01, SPK-01; PP-08.
- Acréscimos de 21/12/2026: (a) o DANFE NFC-e (NFCE-02) sai pelo mesmo gerador, com o QR Code nativo da impressora; (b) a gaveta abre sozinha só em venda com dinheiro, em sangria e em suprimento; abrir fora disso pede `pos.open_drawer` e fica registrado.
- Exemplo: venda em dinheiro de R$ 23,50: o cupom sai e corta em menos de 2 s e a gaveta abre; venda no cartão: a gaveta não abre.

**IMP-04 [ ] Ler a etiqueta da balança no caixa (P)** — P0 · detalha a entrada da Fase 12 · planejada, não iniciada
- Depende de: CAT-01 (PLU), PDV-02, OFF-01; máscaras conferidas no SPK-01 (PP-19).
- Como **operador de caixa**, quero bipar a etiqueta que o açougue, a padaria ou o hortifrúti imprimiu, para lançar o produto com o peso e o valor certos sem digitar nada.
- Exemplo: loja configurada com "2 + 6 dígitos do produto + 5 dígitos do preço total". O açougue etiqueta 0,200 kg de patinho a R$ 38,00 o quilo; a etiqueta é `2000123007601`. O caixa lê: produto de PLU 123, total R$ 7,60, quantidade 0,200 kg.
- CA:
  1. Dado Lojas e caixas, quando configuro a etiqueta de balança da loja, então escolho o dígito inicial (padrão 2), quantos dígitos tem o código do produto (4, 5 ou 6), se o valor embutido é **preço total** (2 casas) ou **peso** (3 casas) e quantos dígitos ele tem; a tela mostra um exemplo decodificado ao vivo.
  2. Dado a máscara de preço total e a leitura `2000123007601`, quando bipo, então entra o produto de PLU 123 com total de R$ 7,60 e quantidade 0,200 kg (total ÷ preço do quilo, 3 casas); o total da linha é exatamente o da etiqueta, mesmo com arredondamento na quantidade.
  3. Dado a máscara de peso e a leitura com `00200`, quando bipo, então entra 0,200 kg ao preço do quilo **do sistema** (R$ 7,60).
  4. Dado a máscara de preço total e um preço por quilo diferente entre a balança e o sistema, quando bipo, então vale o total da etiqueta e a venda leva a marca "preço da etiqueta", visível na retaguarda (a carga de balança, IMP-06, evita a diferença).
  5. Dado código com dígito verificador errado, PLU inexistente ou produto que não é pesável, quando bipo, então o caixa recusa com a mensagem do caso e o som de erro; nada entra.
  6. Dado um EAN-13 comum que comece com 2 e esteja cadastrado como código de barras de um produto, quando bipo, então vale o cadastro (código exato tem prioridade sobre a máscara).
  7. `3*` antes da etiqueta é recusado (etiqueta já traz a quantidade). Funciona igual sem internet. A máscara desce na sincronização.
  8. Vitest com as máscaras do SPK-01; teste de integração da descida; ajudas `pdv-venda` e de Lojas e caixas.

**IMP-05 [ ] Balança no caixa: ler o peso (M)** — P0 · detalha a entrada da Fase 16 · planejada, não iniciada
- Depende de: SPK-01; PP-19 (modelos). Pela porta serial do navegador (Chrome ou Edge em computador); pela Ponte (IMP-03) onde o navegador não alcança.
- Como **operador de caixa**, quero que o peso venha da balança do caixa, para não digitar e não errar.
- Exemplo: o operador digita o PLU 45 (banana-prata, R$ 6,99 o quilo), a balança marca 1,385 kg estável e o caixa lança 1,385 kg = R$ 9,68.
- CA:
  1. Dado Ajustes do caixa, quando configuro a balança, então escolho o protocolo (lista dos testados no SPK-01), a porta e a velocidade, e "Testar" mostra o peso lido ao vivo.
  2. Dado um produto pesável lançado por código, PLU ou busca, quando a balança está configurada, então o caixa pede o peso à balança e só aceita leitura **estável** e maior que zero; peso instável, zero, negativo ou sobrecarga mostram a mensagem do caso.
  3. Dado a balança configurada, quando o produto é pesável, então a quantidade **não pode ser digitada**, salvo por quem tem a permissão de supervisor (regra da PDV-04), e a linha fica marcada "peso digitado".
  4. Dado a balança desconectada, quando lanço um pesável, então o caixa avisa e oferece "Digitar o peso com supervisor"; a venda não trava.
  5. Dado um produto com tara cadastrada (ex.: bandeja de 0,015 kg), quando pesado, então a tara é descontada e aparece na linha.
  6. O sistema só lê o peso: nunca escreve na balança nem altera o valor lido.
  7. Dado o módulo Restaurante ligado (por quilo), quando peso o prato, então o item entra na venda ou abre a comanda.
  8. Vitest do leitor de cada protocolo com capturas reais do SPK-01; lista de balanças testadas na ajuda.

**IMP-06 [ ] Carga de balança: produtos e preços para a etiquetadora (M)** — P1 · detalha a entrada da Fase 12 · planejada, não iniciada
- Depende de: IMP-04; PP-19; CAT-01.
- Como **responsável pelo cadastro**, quero mandar os produtos pesáveis e os preços para a balança, para o preço da etiqueta ser sempre o do sistema.
- Exemplo: 180 produtos pesáveis em três setores (açougue, frios, hortifrúti). Mudou o preço do patinho; a tela mostra "1 produto com preço novo desde a última carga" e gera o arquivo só do açougue.
- CA:
  1. Dado Produtos, quando marco um pesável, então informo o setor de balança, a validade em dias, a tara e se vende por peso ou por unidade na balança; o código enviado é o PLU.
  2. Dado Loja → Balanças, quando gero a carga, então escolho o formato (os dos fabricantes do kit) e baixo o arquivo, por setor ou completo.
  3. Dado preço ou cadastro alterado depois da última carga, quando abro a tela, então vejo quantos produtos mudaram e quais, e o card do Início avisa.
  4. Dado um PLU com mais dígitos do que o formato aceita, ou nome maior que o limite, quando gero, então a prévia aponta a linha e a carga não sai com erro silencioso.
  5. Dado campos opcionais (ingredientes, informação nutricional, conservação), quando preenchidos, então vão no arquivo nos formatos que os aceitam.
  6. Teste de unidade comparando o arquivo com um exemplo válido de cada formato; ajuda com o passo de importar no programa do fabricante.
  7. Envio direto pela rede para a balança fica para depois, pela Ponte (IMP-03).

### Pagamento

**PAG-02 [ ] Pix com QR dinâmico no caixa (M)** — P1 · detalha a entrada da Fase 12 · planejada, não iniciada
- Depende de: PDV-03; cobrança Pix do banco já integrado (BNK-01a, VND-02a); adendo à ADR 0032.
- Como **operador de caixa**, quero que o Pix se confirme sozinho na tela, para não conferir comprovante no celular do cliente.
- Exemplo: total de R$ 64,30. O operador escolhe Pix, o QR aparece (e na tela do cliente, PDV-22), o cliente paga e em 4 s o caixa mostra "Pix recebido" e conclui a venda.
- CA:
  1. Dado a forma Pix com cobrança automática ligada na loja, quando escolho Pix, então o servidor cria a cobrança do valor exato pela porta `IPixChargeProvider` e o caixa mostra o QR e o copia-e-cola, com validade.
  2. Dado o pagamento feito, quando o banco avisa (ou a reconsulta acha), então o caixa recebe a confirmação em tempo real e o pagamento nasce `Captured`, com `integration = PixApi` e o identificador da transação.
  3. Dado o tempo limite sem confirmação (padrão 90 s), quando estoura, então o caixa oferece "Aguardar mais", "Trocar a forma" ou "Conferir manualmente" (que cai na regra de hoje, com conferência no fechamento).
  4. Dado um Pix pago depois de o operador trocar a forma, quando a confirmação chega, então nasce a pendência "Pix recebido sem venda", com o valor e a ação de devolver.
  5. Dado o caixa sem internet, quando escolho Pix, então só a opção manual aparece, com "Disponível com internet.".
  6. No fechamento, Pix automático não entra na lista de Pix a conferir; a baixa no financeiro usa a transação.
  7. A porta não tem nada específico de banco; segundo provedor entra sem mudar o caixa. Teste de integração com provedor simulado (pago, expirado, pago em atraso, aviso duplicado).

**PAG-08 [ ] Maquininha integrada pela nuvem: o caixa manda o valor (M)** — P1 · nova · planejada, não iniciada
- Depende de: PDV-03; PP-18 (qual fornecedor primeiro: precisa ter API de cobrança remota e ambiente de teste); contrato comercial com o fornecedor.
- Como **operador de caixa**, quero que o valor apareça sozinho na maquininha e o resultado volte ao caixa, para não digitar valor nem escolher bandeira.
- Exemplo: total de R$ 152,80 no crédito em 3 vezes. O operador escolhe "Crédito 3x"; a maquininha do caixa 02 acende com R$ 152,80; o cliente aproxima o cartão; o caixa mostra "Aprovado" e grava bandeira, autorização e NSU.
- CA:
  1. Dado Lojas e caixas, quando vinculo uma maquininha ao caixa (número de série ou código de pareamento), então ela passa a receber as cobranças daquele caixa.
  2. Dado uma forma de cartão ou vale integrada, quando o operador a escolhe, então o caixa envia valor, tipo e parcelas, mostra "Aguardando a maquininha" e o pagamento fica `Pending`.
  3. Dado a aprovação, quando o retorno chega, então o pagamento vira `Captured` com `integration = SmartPos`, bandeira, autorização, NSU e quatro últimos dígitos; nada mais do cartão é guardado.
  4. Dado recusa ou cancelamento na maquininha, quando o retorno chega, então o caixa volta à escolha da forma com o motivo.
  5. Dado que o retorno não chega (rede caiu no meio), quando passa o tempo limite, então o pagamento fica `Unknown`, o caixa reconsulta, e o operador **não consegue** cobrar de novo o mesmo valor sem o supervisor ver o aviso de possível cobrança em dobro.
  6. Dado o cancelamento de uma venda paga assim, quando aprovado, então o estorno é pedido pela integração e a venda só cancela com o estorno confirmado.
  7. Dado o caixa sem internet ou a integração fora, quando o operador escolhe cartão, então cai para o modo manual de hoje, com aviso.
  8. A porta é a `PaymentTerminal` que já existe; segundo fornecedor entra como outro adaptador. Teste de integração com o adaptador simulado, incluindo o `Unknown`.

**PAG-03 [ ] TEF com pinpad: primeiro provedor (G)** — P1 · detalha a entrada da Fase 16 · planejada, não iniciada
- Depende de: IMP-03 (Ponte); PP-18; **homologação com o provedor** (roteiro de testes; prazo externo).
- Como **dono de mercado com vários caixas**, quero o pinpad ligado ao caixa, com todas as bandeiras e vales no mesmo contrato, para ter uma taxa só e conciliação automática.
- Exemplo: R$ 212,45 no vale-alimentação. O operador escolhe "Vale-alimentação"; o pinpad pede o cartão e a senha; o comprovante do TEF sai junto com o cupom fiscal.
- CA:
  1. Dado a Ponte instalada e o TEF configurado, quando o operador escolhe uma forma de cartão ou vale, então o valor vai ao pinpad e as mensagens do TEF aparecem na tela do caixa.
  2. Dado a aprovação, quando o retorno chega, então o pagamento nasce `Captured` com `integration = Tef`, rede, bandeira, autorização e NSU, e as duas vias do comprovante são impressas conforme o roteiro do provedor.
  3. Dado queda de energia ou de rede entre a aprovação e a confirmação, quando o caixa volta, então a transação pendente é confirmada ou desfeita conforme o roteiro, e o pagamento sai de `Unknown`.
  4. Dado o cancelamento da venda, quando aprovado, então o estorno é feito pelo TEF; o menu administrativo do TEF (reimpressão, cancelamento) abre com permissão de supervisor.
  5. Dado o TEF fora do ar, quando o operador escolhe cartão, então cai para o modo manual, com aviso.
  6. **O roteiro de homologação do provedor passa inteiro** e o certificado fica anexado à story.
  7. Na nota, vale a NFCE-10. Teste de integração com o provedor simulado.

**PAG-09 [ ] Convênio e crediário próprio (M)** — P1 · nova · planejada, não iniciada
- Depende de: PDV-08 (fiado com limite); PP-26 (finalidade nova para o dado do cliente); FIN (contas a receber, existente).
- Como **dono da loja**, quero vender para funcionários de empresas conveniadas com fatura mensal, e parcelar no meu crediário, para vender a prazo com controle.
- Exemplo: convênio com uma empresa de 40 funcionários, limite de R$ 400,00 por funcionário, fechamento no dia 25 e vencimento no dia 5. Em dezembro a fatura soma R$ 9.870,00 em 212 compras.
- CA:
  1. Dado Loja → Convênios, quando cadastro um convênio, então informo a empresa (terceiro), o limite por conveniado, o dia de fechamento e o de vencimento, e a lista de conveniados (nome e documento).
  2. Dado a forma "Convênio" no caixa, quando identifico o conveniado, então o caixa mostra o saldo disponível e recusa acima do limite; só com rede.
  3. Dado o dia de fechamento, quando a rotina roda, então nasce um título único contra a empresa, com o demonstrativo por conveniado em PDF e planilha.
  4. Dado a forma "Crediário", quando vendo a um cliente com limite, então escolho as parcelas, nascem os títulos com os vencimentos e o caixa imprime o comprovante com as parcelas; juros e entrada são configuráveis por loja.
  5. Dado cliente ou convênio com título vencido há mais de N dias, quando tento vender, então o caixa bloqueia e mostra o motivo (reusa `ICustomerPaymentStats`).
  6. Dado o recebimento de uma parcela no caixa, quando registro, então entra como recebimento do título na sessão do caixa, sem virar venda.
  7. Consentimento registrado por cliente; teste de integração do fechamento do convênio e do bloqueio.

**PDV-08 [ ] Fiado com limite e venda por vendedor (M)** — P1 · detalha a entrada da Fase 12 · planejada, não iniciada
- Depende de: PP-26.
- Como **dono de mercearia**, quero limite por cliente no fiado e saber quem vendeu, para não deixar a caderneta estourar.
- Exemplo: cliente com limite de R$ 300,00 e R$ 262,10 em aberto. Compra de R$ 51,40: o caixa recusa o fiado e mostra "Disponível: R$ 37,90".
- CA:
  1. Dado o cadastro do cliente, quando informo o limite de fiado, então ele vale para a soma dos títulos em aberto.
  2. Dado a forma "Fiado" no caixa, quando identifico o cliente, então vejo o disponível; acima dele, ou com título vencido há mais de N dias, a forma é recusada, e o supervisor pode liberar com motivo.
  3. Dado a venda concluída, quando sobe, então o título nasce na hora contra o cliente (como hoje).
  4. Dado "Receber fiado" no caixa, quando o cliente paga, então o recebimento baixa os títulos mais antigos e entra na sessão do caixa.
  5. Dado o vendedor escolhido na venda, quando consulto, então há o relatório por vendedor com o valor base de comissão.
  6. Só com rede. Teste de integração do limite e da baixa.

### Preço e promoção

**CAT-03b [ ] Preço por quantidade e promoções por regra (M)** — P1 · detalha a parte restante da CAT-03 (Fase 12) · planejada, não iniciada
- Depende de: CAT-03a (existente); OFF-01 (regras descem ao caixa).
- Como **gerente**, quero cadastrar preço de atacado e ofertas do tipo "leve 3 pague 2", para fazer as mesmas promoções dos concorrentes sem conta de cabeça no caixa.
- Exemplo: refrigerante 2 L a R$ 8,99; "a partir de 6, R$ 7,99 cada". Sabonete: "leve 3 pague 2". Iogurte: "2 por R$ 10,00". Cliente leva 7 refrigerantes: R$ 55,93. Leva 4 sabonetes de R$ 3,50: paga 3 (R$ 10,50).
- CA:
  1. Dado a tabela de preço, quando cadastro faixas por quantidade para um produto, então o caixa aplica o preço da faixa a **todas** as unidades quando a quantidade da venda alcança a faixa, somando linhas do mesmo produto (4 + 3 = 7).
  2. Dado uma promoção "leve N pague M", "N por R$ X" ou "X% na segunda unidade", com vigência, loja e lista de produtos (podendo misturar produtos do mesmo grupo), quando a venda atinge a condição, então o desconto entra como linha de promoção identificada, rateada nos itens.
  3. Dado duas regras possíveis para o mesmo item, quando a venda fecha, então vale **a melhor para o cliente**, e elas não se somam; desconto manual por cima segue a regra de limite da PDV-04.
  4. Dado um item removido que desfaz a condição, quando removido, então a promoção sai e o total volta ao preço normal.
  5. Dado limite por venda (ex.: no máximo 12 unidades no preço promocional), quando ultrapassado, então o excedente sai pelo preço normal.
  6. Dado o caixa sem internet, quando vendo, então as regras valem pelo que desceu na última sincronização; mudança chega em menos de 1 minuto com rede.
  7. Dado a subida da venda, quando o servidor refaz a conta, então confere a promoção ao centavo; divergência vai para Pendências, e a venda não é recusada.
  8. Dado a remarcação em lote, quando aplico "+4% na categoria Bebidas" ou importo planilha de preços, então vejo a prévia com o impacto na margem antes de confirmar.
  9. O cupom mostra o preço cheio, o desconto da promoção e o nome dela. Vitest das regras com tabela de casos; teste de integração do replay.

**FID-03 [ ] Clube de desconto por CPF (M)** — P1 · nova · planejada, não iniciada
- Depende de: CAT-03b; PP-26 (base legal e consentimento para o CPF do clube).
- Como **dono do mercado**, quero preço menor para quem é do clube e informa o CPF, para trazer o cliente de volta e saber quem compra.
- Exemplo: picanha a R$ 79,90 o quilo; "no clube, R$ 69,90". O cliente informa o CPF no início da compra e o cupom mostra "Você economizou R$ 12,40 com o clube".
- CA:
  1. Dado um cadastro rápido no caixa (CPF, nome, telefone opcional) com o consentimento registrado, quando concluído, então o cliente é do clube; quem não consente compra pelo preço normal.
  2. Dado uma tabela ou promoção marcada "só para o clube", quando o CPF de um sócio está na venda, então o preço do clube vale para os itens, inclusive os já lançados antes de informar o CPF.
  3. Dado a etiqueta de gôndola (CAT-04), quando o produto tem preço de clube, então ela mostra os dois preços.
  4. Dado o caixa sem internet, quando informo um CPF, então vale a lista de sócios que desceu na última sincronização (só o índice cego do CPF, nunca o número).
  5. Dado o relatório do clube, quando abro, então vejo sócios ativos, vendas com e sem clube e o desconto dado; exportação sem CPF aberto.
  6. Pedido de saída do clube apaga o vínculo (direitos do titular, LGPD-01a). Teste de integração.

**CAT-04 [ ] Etiquetas de gôndola e de produto (M)** — P1 · detalha a entrada da Fase 12 (re-estimada de P para M) · planejada, não iniciada
- Depende de: CAT-01; base de etiqueta do Patrimônio (PAT-01b).
- Como **repositor**, quero imprimir a etiqueta de preço dos produtos que mudaram, para a gôndola bater com o caixa.
- Exemplo: 37 preços mudaram na oferta de quinta. A fila mostra os 37; imprimo em folha A4 de 33 etiquetas e marco como impressos.
- CA:
  1. Dado um preço alterado (tabela, promoção com início hoje ou fim ontem), quando abro Loja → Etiquetas, então o produto está na fila da loja, com o motivo.
  2. Dado a fila, quando imprimo, então escolho o modelo (gôndola em A4 com N por folha, gôndola em bobina térmica, etiqueta de produto com código de barras) e sai um PDF; os itens saem da fila ao confirmar.
  3. A etiqueta de gôndola traz nome, preço, **preço por unidade de medida** (por quilo ou por litro, quando o produto tem conteúdo cadastrado), código de barras, data e, quando houver, preço por quantidade e preço do clube.
  4. Dado uma seleção livre de produtos ou uma categoria, quando peço, então imprimo sem depender da fila.
  5. Dado a oferta com data de fim, quando ela acaba, então a etiqueta do preço normal volta à fila.
  6. Ajuda; teste de unidade do preço por unidade de medida; teste de integração da fila.

### Estoque e compras

**CPD-02 [ ] Validade, perdas e quebras (M)** — P1 · detalha a entrada da Fase 12 · planejada, não iniciada
- Depende de: EST-04 e EST-01b (existentes); PP-28.
- Como **gerente**, quero ser avisado do que vai vencer e lançar a perda em poucos toques, para vender antes e saber quanto perco.
- Exemplo: segunda-feira: 14 lotes vencem em 7 dias (R$ 1.240,00 a preço de custo). Dois são rebaixados em 30%; três são baixados como "Vencido".
- CA:
  1. Dado lotes com validade, quando faltam N dias (por categoria; padrão 7), então aparecem em "A vencer" e no card do Início, com quantidade e custo.
  2. Dado um lote a vencer, quando escolho "Rebaixar", então crio uma promoção de rebaixa para o produto com fim na data de validade (usa a CAT-03b; a etiqueta entra na fila da CAT-04).
  3. Dado uma perda, quando lanço, então escolho o motivo de uma lista fixa (vencido, avaria, furto, consumo interno, degustação, quebra operacional), bipo o produto, informo a quantidade e, acima do valor de alçada da loja, peço aprovação (regra da EST-01b).
  4. Dado o relatório de perdas, quando filtro por período, então vejo por motivo, categoria e loja, a custo e a preço de venda, e o percentual sobre a venda.
  5. Dado a perda aprovada, quando lançada, então o estoque baixa e o custo entra na conta de perdas do DRE.
  6. Teste de integração (Testcontainers) da baixa e do lançamento; ajuda.

**CPD-03 [ ] Sugestão de compra por giro e curva ABC (M)** — P1 · detalha a entrada da Fase 12 · planejada, não iniciada
- Depende de: PDV-05 (baixa da venda); CMP-01 (solicitação, existente). Hoje há a solicitação automática pelo estoque mínimo.
- Como **comprador**, quero uma sugestão de quanto comprar de cada item, para não faltar o que gira nem sobrar o que encalha.
- Exemplo: arroz 5 kg vende 22 por dia, tem 90 em estoque e o fornecedor entrega em 3 dias; com cobertura de 10 dias, a sugestão é 220 − 90 = 130, arredondada para 132 (fardo de 6).
- CA:
  1. Dado as vendas dos últimos N dias (padrão 30), quando abro a sugestão, então cada item mostra venda média por dia, saldo, dias de cobertura, pedidos em aberto e quantidade sugerida, arredondada pela embalagem de compra.
  2. Dado a sugestão, quando filtro por fornecedor ou categoria e confirmo, então nasce a solicitação de compra com as quantidades (editáveis); nada é comprado sem confirmação.
  3. Dado a curva ABC, quando abro, então os itens estão classificados por faturamento e por margem no período, com o percentual acumulado.
  4. Dado item sem venda há N dias com saldo, quando abro "Sem giro", então ele aparece com o valor parado.
  5. Dado item com saldo zero e venda média maior que zero, quando abro "Ruptura", então ele aparece com os dias sem saldo.
  6. Teste de unidade do cálculo; exportação no padrão da ADR 0045.

**CPD-07 [ ] Inventário pelo celular com leitura de código (M)** — P1 · nova · planejada, não iniciada
- Depende de: EST-05 (inventário, existente); PDV-17 (código de barras na busca do item).
- Como **quem conta o estoque**, quero bipar e digitar a quantidade no celular, para contar a loja sem folha de papel.
- Exemplo: contagem da seção de bebidas com dois celulares; cada um bipa, digita a quantidade e segue. Ao fim, 412 itens contados, 9 com diferença.
- CA:
  1. Dado um inventário aberto, quando entro pelo celular, então escolho a contagem e o local e vejo só a tela de bipar (câmera do celular ou leitor), sem o saldo esperado.
  2. Dado um código bipado, quando informo a quantidade, então a linha é gravada; bipar de novo o mesmo item pergunta "somar ou substituir".
  3. Dado etiqueta de balança (IMP-04), quando bipada, então soma o peso da etiqueta.
  4. Dado duas pessoas contando o mesmo local, quando terminam, então as contagens somam e ficam identificadas por pessoa.
  5. Dado a rede caindo no meio, quando volta, então as linhas contadas sobem sem duplicar.
  6. Dado item bipado que não existe, quando ocorre, então fica numa lista "Não cadastrados" para a retaguarda.
  7. O fechamento, a recontagem e o ajuste continuam os da EST-05. Vitest; teste de integração da soma.

**CPD-08 [ ] Açougue: transformar a peça em cortes (M)** — P2 · nova · planejada, não iniciada
- Depende de: EST-01a (movimentos, existente); CPD-02 (motivos de perda).
- Como **açougueiro**, quero registrar que uma peça virou cortes, com o rendimento, para o estoque e o custo de cada corte ficarem certos.
- Exemplo: traseiro de 62,0 kg a R$ 21,00 o quilo vira 9,8 kg de alcatra, 7,1 kg de patinho, 11,4 kg de coxão mole e outros cortes; 6,3 kg são osso e aparas. O custo da peça é rateado pelos cortes.
- CA:
  1. Dado um modelo de desmembramento (peça → cortes, com o percentual esperado de cada um), quando lanço a peça e os pesos obtidos, então saem a peça do estoque e entram os cortes, na mesma transação.
  2. Dado o rateio do custo, quando confirmo, então ele segue o critério do modelo (pelo peso ou pelo valor de venda de cada corte) e a soma dos custos é igual ao custo da peça.
  3. Dado a diferença entre o peso da peça e a soma dos cortes, quando confirmo, então ela é lançada como quebra, com motivo próprio.
  4. Dado o relatório de rendimento, quando abro, então comparo o obtido com o esperado, por peça e por período.
  5. Teste de integração (Testcontainers) dos movimentos e do rateio.

---

## Esforço

**Nenhum número abaixo é medição.** As três análises estimaram em bases diferentes, e a revisão independente apontou que a versão anterior desta seção somava cenários incompatíveis. Esta versão tem uma tabela só, com dois cenários explícitos.

### De onde vêm os números

| Fonte | Base | O que disse |
|---|---|---|
| Produto | Ritmo histórico do repositório (cerca de 150 stories em 3 semanas de calendário, entre 16/10 e 03/11/2026). Vale para **código** | MVP em 4,5 a 7 semanas |
| Arquitetura | Semanas-pessoa, ordem de grandeza | Local-first custa de 30% a 40% a mais no núcleo do PDV. A segunda etapa do offline (abrir turno e PIN sem rede, delta, pendências) soma de 5 a 8 semanas-pessoa |
| Emissor | Um desenvolvedor | 12 a 16 semanas com uma pessoa, 8 a 10 com duas, sem contar o agente de loja nem a espera por credenciamento, CSC e CSRT nas SEFAZ |
| Revisão | Releitura dos tamanhos | PDV-01 e OFF-03 estavam subestimadas (viraram G). A lacuna 41, o núcleo de vendas e as stories novas somam trabalho |

O que **não** comprime com o ritmo do repositório: teste com hardware real, homologação na SEFAZ, credenciamento de TEF, SmartPOS, plataformas de delivery e marketplaces, e piloto em loja.

### Tabela única

Semanas de calendário. "Construção" é código neste repositório. "Externo" é o que espera terceiro ou campo e pode correr ao lado da construção seguinte.

| Fase | Stories | Construção | Externo (hardware, piloto, terceiros) | Confiança |
|---|---|---|---|---|
| 10 — Fundação e spikes | 13 | 2,5 a 4 (sem a INFRA-01, que é condicionada) | 0,5 | Média |
| 11 — PDV, caixa, cupom, offline | 15 | 3,5 a 7 | 1 a 2 (piloto em loja; offline em campo) | Média-baixa: offline e impressão |
| 12 — CPD, multiloja, Pix | 17 | 3,5 a 6 | 0,5 a 1 | Média |
| 13 — NFC-e (neste repositório) | 10 | 3 a 5 (com o servidor de assinatura da NFCE-04, agora escopo firme) | 2 ou mais por UF (homologação) | Baixa |
| 14 — E-commerce | 7 | 4 a 7 (2 a 3 se for só a ECM-07 reduzida) | 1 a 2; credenciamento em marketplace sem prazo | Baixa |
| 15 — Alimentação | 17 | 5 a 8 | 1 a 2; credenciamento em plataformas sem prazo | Baixa |
| 16 — Supermercado e integrados | 9 | 3 a 6 | TEF e SmartPOS podem levar meses | Baixa |
| 17 — Oficina | 5 | 1,5 a 2,5 | 0,5 | Alta |
| **Soma neste repositório** | **93** | **26 a 45,5** | **6,5 a 12 ou mais** | |
| **EmissorFiscal** (outra frente) | 41 lacunas | **12 a 16** com uma pessoa, já contando a fase 3 (contingência offline), que virou escopo firme | Credenciamento, CSC e CSRT por UF | Baixa |

| Marco | Cenário 1: uma frente de construção, em série (mais o Emissor na frente do PO) | Cenário 2: duas frentes de construção (balcão e e-commerce), mais o Emissor |
|---|---|---|
| **MVP** (piloto de balcão, cupom não fiscal): Fases 10 e 11 | 6 a 11 semanas de construção + 1,5 a 2,5 de piloto = **7,5 a 13,5 semanas** depois do go-live | O mesmo: a segunda frente não acelera o balcão |
| **Versão pública** (com NFC-e online): MVP + Fase 13 | **12 a 20 semanas** depois do go-live, e nunca antes de o Emissor terminar (12 a 16 semanas dele, que podem começar antes do go-live) mais a homologação na UF | O mesmo |
| Venda sem internet em loja fiscal (NFCE-04), **escopo firme** | Depois da versão pública: depende da ponte (IMP-03), das lacunas 13 a 16 e 21 do Emissor e do parecer por UF. Sem prazo honesto antes do SPK-01 e do SPK-02 | O mesmo |
| E-commerce no ar | Depois das Fases 12 e 13: **18 a 30 semanas** (com a ECM-07 reduzida, 2 a 4 semanas a menos) | Em paralelo às Fases 12 e 13: **12 a 20 semanas** |
| **Conjunto completo** (93 stories) | 26 a 45,5 de construção + 6,5 a 12 de externo, em parte sobreposto: **8 a 13 meses** | Trilha do balcão com 20,5 a 36 semanas e a outra ao lado: **6 a 10 meses** |

Leituras:
- A versão anterior falava em "produto vendável em 3 a 4 meses" e "conjunto em 6 a 9 meses" sem dizer que isso supunha duas frentes. Com uma frente só, o conjunto leva **8 a 13 meses**.
- O cenário 2 supõe que o PO consegue revisar duas frentes de construção **e** tocar o Emissor ao mesmo tempo. Ele é o dono do Emissor (PP-13). Se a frente do Emissor disputar o tempo dele com a revisão das stories, o caminho crítico volta a ser o Emissor.
- A estimativa de produto para o offline e a de arquitetura (5 a 8 semanas-pessoa só para a segunda etapa) continuam sem fechar. O SPK-03 existe para tirar essa dúvida antes de assumir data (RP-23). **SPK-03 (17/11/2026):** o armazenamento local deixou de ser risco (OFF-01 continua G, sem reestimar) e o protocolo de subida foi confirmado (OFF-02 continua G). A segunda etapa de 5 a 8 semanas-pessoa é quase toda OFF-03 (PIN, turno e supervisor sem rede), que o spike não mediu; por isso a faixa da Fase 11 fica igual e só a confiança no offline sobe de média-baixa para média ([resultado, seção 10](spikes/SPK-03-resultado.md#10-o-que-muda-no-rascunho-a-e-na-estimativa)).
- Integrações com terceiros (TEF, iFood, marketplaces) podem passar de qualquer faixa acima.
