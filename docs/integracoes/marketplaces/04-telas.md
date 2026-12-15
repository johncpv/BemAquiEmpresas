# Marketplaces: telas

Parte do [plano de marketplaces](00-plano.md) (nomes do §2.3, módulos do §4, histórias do §8). **Revisão independente aplicada em 03/12/2026** ([05-revisao.md](05-revisao.md): U-1 a U-15 e o vocabulário do §6). Referência visual: `docs/prototipo/prototipo-erp-konebras.html`. Segue o padrão do produto: estados de carregando, vazio (com a ação para começar) e erro (o que houve e como resolver); cor só por token; números com `tabular-nums`; ação com verbo claro e confirmação com o mesmo verbo ("Emitir todas (12)" → "12 notas emitidas"); ajuda em `Ajuda/<chave>.md` no mesmo commit e `<Dica>` nos termos novos. O sistema sugere, mas efeito fiscal, financeiro ou de estoque sempre pede confirmação.

Quem usa: **Dono ou gerente** (olha o resultado, conecta, decide, confere o repasse) e **Auxiliar** (separa, emite nota em lote, imprime etiqueta, despacha). Pouco tempo e pouca paciência: cada tela abre no que precisa de ação, e o que está certo fica recolhido.

## 0. Vocabulário de tela

| Diz-se | Não se diz |
|---|---|
| **Conta do canal** | Integração, loja (loja é a do PDV) |
| Situação **"Acesso vencido"**; a ação é **"Reautorizar"** | Situação "Reautorizar"; token |
| **"O acesso à conta vence em 3 dias"** | "Token vence em 3 dias" |
| **"Pausada"**, só quando uma pessoa pausou | "Pausada" para canal sem módulo: aí é **"Canal não liberado"** |
| **Importar pedidos**, **Enviar estoque**, **Enviar preço** (as três chaves) | Sincronização ligada ou desligada |
| **Anúncio**, **Vínculo** | Mapeamento, de-para |
| **Estoque publicado** | Estoque do canal, quota |
| **Reserva de segurança** | Estoque mínimo, buffer |
| **Pedido do canal**; **"Aguardando vínculo"** | Pedido marketplace |
| **Tarifas do canal**, que **incluem a comissão**: "− tarifas do canal (comissão, tarifa fixa, frete…)" | Taxas (taxa é a do cartão); comissão como parcela à parte |
| **"Onde o dinheiro cai"** | Conta de recebimento |
| **"Onde lançar cada tarifa"** | Mapa de contas das tarifas |
| **Repasse**, **Repasses** (a aba); "liberação" só no detalhe, como termo do canal | Liberações (aba), payout, lote |
| **"62% já confirmado pelo repasse"** | Cobertura |
| **"Repasse ainda não conferido"** | Repasse não conciliado |
| **"Sem imposto: falta a nota"**; **"Imposto estimado"** | Imposto não apurado |
| **Resultado do canal** | DRE do canal, lucro |
| **Despachar hoje** | SLA, handling time |
| **Vendido sem saldo** | Ruptura, oversell |
| **"Retido para conferência"** | Disjuntor |

Os rótulos são os da tabela; `useTerm` só entra se o `BusinessVocabulary` ganhar chave para eles (hoje não ganha: o teto é de 30 chaves).

## 1. Mapa

| Tela | Rota proposta | Quem usa | História |
|---|---|---|---|
| Canais de venda: **Visão geral** (resultado do mês, o que pede ação, pendências, ocorrências e saúde) | `/app/canais` | Dono, Auxiliar | MKT-00a, 00d2, 00n |
| Primeiros passos (roteiro guiado) | `/app/canais/inicio` | Dono | MKT-00a, 00e2, 00g1 |
| Contas do canal (lista) e parâmetros da empresa | `/app/canais/contas` | Dono | MKT-00a |
| Conta do canal (detalhe, chaves e parâmetros) | `/app/canais/contas/$id` | Dono | MKT-00a, 00g1, 00h, 00l, 00p |
| Conectar conta (ida e volta) | painel em `/app/canais/contas` e volta em `/app/canais/contas/retorno` (**rota de tela**, que conclui a conexão) | Dono | MKT-00b1, 00c1, 01a |
| Anúncios e vínculos | `/app/canais/anuncios` | Dono, Auxiliar | MKT-00e1, 00e2, 01c |
| Vincular em lote e por planilha | painel lateral de `/app/canais/anuncios` | Dono | MKT-00e2 |
| Estoque e preço publicados; prévia das chaves | bloco no detalhe do anúncio (`/app/canais/anuncios/$id`), coluna da lista e painel da chave | Dono | MKT-00g1, 00g2, 00h, 01d |
| **Pedidos do canal e a fila do auxiliar**: selo, filtros de trabalho e ações em lote **na lista de pedidos existente** | `/app/loja/pedidos?canal=` | Dono, Auxiliar | MKT-00i1, 00j1, 00j2, 00p, 01g, VND-02b-1 |
| Detalhe do pedido do canal | `/app/loja/pedidos/$id` (blocos do canal) | Dono, Auxiliar | MKT-00i2, 00j2, 00l, 00o, 01e |
| Pendências dos pedidos | bloco da Visão geral e a lista `/app/canais?ver=pendencias` | Dono, Auxiliar | MKT-00j2, 00k1 |
| Cancelamentos, devoluções e reclamações | bloco "Ocorrências" do pedido, bloco da Visão geral e a lista `/app/canais?ver=ocorrencias` | Dono, Auxiliar | MKT-00k1, 00k2, 01i |
| Saúde da integração | bloco da Visão geral e o detalhe `/app/canais/saude` | Dono | MKT-00d2 |
| Repasses | `/app/canais/repasses`, `/app/canais/repasses/$id` | Dono | MKT-00m1, 00m2, 01h |
| Resultado do canal | `/app/canais/resultado` | Dono | MKT-00n |
| Avisos, e-mail e Minha pauta | sino da topbar, e-mail e Minha pauta | Dono, Auxiliar | MKT-00d2, 00j2, 00m1 |
| Dado do comprador (mascarado) | dentro do pedido | Dono, Auxiliar | MKT-00o |
| Configurações → Integrações: **um cartão com link** | `/app/configuracoes/integracoes` | Dono | MKT-00a |

**Menu.** O módulo `marketplaces` é um item da área **Loja**, com o nome **"Canais de venda"** (ícone de lojas, slug `canais`), depois de "Lojas e caixas" e "Pedidos". Abas do módulo: **Visão geral · Anúncios · Repasses · Resultado · Contas**. **Pendências, ocorrências e saúde moram na Visão geral** (U-14), como blocos com "Ver todas"; não são abas. **Não há aba "Fila"**: a fila do auxiliar é a lista de "Pedidos" (Loja), com selo, filtros de trabalho e ações em lote, porque os pedidos do canal são pedidos de venda (U-7).

Regras do menu: módulo no perfil e fora do plano aparece com cadeado; **fora de todos os perfis e sem exceção manual fica oculto** (menu, busca e ajuda), como o Conecta. Como os módulos de canal ficam fora dos perfis (plano §4), o item só aparece nas empresas em que a plataforma liberou `marketplaces`. Rota direta sem liberação mostra `ModuleNotReleased` ("Funcionalidade não liberada nessa versão do sistema." e a linha "Canais de venda conecta a sua conta de marketplace, traz os pedidos para o sistema e mantém estoque e preço."). O canal em si (Mercado Livre) só aparece nas telas se o módulo dele (`marketplace_mercadolivre`) estiver liberado; sem ele, "Conectar conta" mostra o canal com cadeado e as contas que já existem mostram **"Canal não liberado"**.

**Configurações → Integrações** tem **só um cartão** "Canais de venda" (U-14): situação resumida das contas (chips) e o link "Abrir Canais de venda". Nenhum parâmetro mora ali; credenciais do aplicativo do ERP não aparecem (são da plataforma).

## 2. Visão geral

Tela `/app/canais` (`marketplaces.view`). **Abre com o diferencial** (U-4), não com contadores técnicos.

**Bloco 1: resultado do mês**, uma linha por conta e o total:

> **Este mês no Mercado Livre: vendeu R$ 18.420,00, sobrou R$ 3.905,00 (21,2%)**

- Só para quem tem `sales.view_cost`. Sem a permissão, o bloco mostra "Este mês no Mercado Livre: 142 pedidos, R$ 18.420,00 vendidos" e a nota "Para ver quanto sobrou, peça acesso ao custo".
- O número é o **previsto** desde o primeiro pedido; abaixo, "62% já confirmado pelo repasse" quando há repasse importado. Chips "Imposto estimado" ou "Sem imposto: falta a nota" quando for o caso.
- Comparação em texto com o mês anterior ("+4,2%"). Link "Ver o resultado".
- Antes do primeiro pedido: "Ligue 'Importar pedidos' para ver quanto sobra em cada venda", com o botão que leva à chave.

**Bloco 2: o que pede ação hoje**, no máximo cinco linhas, em ordem de urgência, cada uma com o botão que resolve:

| Linha | Leva a |
|---|---|
| "6 pedidos para despachar hoje; 2 ainda sem etiqueta" | Lista de pedidos, filtro "Despachar hoje" |
| "3 pedidos aguardando vínculo, o primeiro vence em 2 h" | Pendências |
| "2 vendidos sem saldo" | Pendências |
| "1 anúncio novo para vincular" (U-15) | Anúncios, aba "Sem vínculo" |
| "14 alterações retidas para conferência" | Anúncios, aba "Retidos" (`marketplaces.approve`) |
| "5 repasses sem diferença para confirmar" | Repasses |
| "Acesso vencido: Mercado Livre — Loja Exemplo" | "Reautorizar" |

**Bloco 3: Pendências** (contagem por tipo e as cinco mais urgentes; "Ver todas" abre a lista da seção 8.3).

**Bloco 4: Ocorrências** (reclamações com prazo, devoluções a receber, notas a cancelar; "Ver todas" abre a lista da seção 10).

**Bloco 5: Saúde**, uma linha por conta, com o chip único ("Tudo certo", "Atenção", "Parado"), as três chaves (ligada ou desligada) e a frase do motivo; "Ver detalhes" abre a seção 13.

**Para quem só trabalha os pedidos** (tem `sales.edit` ou `marketplaces.ship` e não tem `marketplaces.edit`): a Visão geral mostra só os blocos 2 e 3, e o botão principal é "Abrir os pedidos para despachar".

**Estados.** Carregando: esqueleto por bloco, o bloco 1 primeiro. Vazio (nenhuma conta): "Conecte a conta que você já tem no marketplace para ver os pedidos e quanto sobra em cada um." com "Conectar conta". Erro de um bloco não derruba os outros ("Não foi possível carregar as pendências. Tentar de novo").

## 3. Primeiros passos

Tela `/app/canais/inicio`, aberta sozinha na primeira visita de quem tem `marketplaces.create` e depois de conectar uma conta; reaberta por "Primeiros passos" no cabeçalho enquanto houver passo pendente. Faixa fixa com os passos numerados, cada um com situação e um botão. O sistema marca o passo sozinho quando a condição é verdadeira.

| Passo | O que a tela mostra | Fica pronto quando |
|---|---|---|
| **1 Conectar a conta** | Cartão do canal com "Conectar conta". Texto: "Você será levado ao Mercado Livre para autorizar. Nada é alterado nos seus anúncios." | Há uma conta "Conectada" |
| **2 Vincular os anúncios** | "128 anúncios importados, 94 com sugestão, 21 sem vínculo". **O peso do que falta** (U-2): "21 anúncios sem vínculo respondem por 34% das suas vendas". Botões "Ver sugestões" e "Vincular por planilha" | Nenhum anúncio em "Sugestão de vínculo"; os "Sem vínculo" podem ficar, e o passo diz quantos e quanto pesam |
| **3 Importar pedidos** | "O sistema passa a trazer os pedidos pagos, reservar o estoque e mostrar quanto sobra em cada um. Nada é enviado ao canal." Botão "Ligar Importar pedidos" | A chave está ligada |
| **4 Enviar estoque** | Só habilita com o passo 3 pronto. A pergunta de segurança ("Outro sistema atualiza o estoque desta conta? Desligue lá antes de ligar aqui.") e a **prévia agrupada** (seção 7.3) | A chave está ligada, ou a pessoa escolheu "Agora não" |
| **5 Enviar preço** (opcional) | "Desligada por padrão. Ligue se quiser que a tabela de preço do sistema mande no preço do anúncio." Prévia agrupada | A chave está ligada, ou "Agora não" |

**Regra central: nada é enviado ao canal antes de a pessoa ligar a chave daquilo.** Conta recém-conectada nasce com as **três chaves desligadas**: importa anúncios e deixa vincular, e só. Um aviso fixo no topo das telas da conta diz o que está desligado ("Importar pedidos desligada. Os pedidos do canal ainda não entram aqui. Ligar"). Não existe mais uma chave única de "sincronização".

Cada passo concluído oferece o **próximo** ("Conta conectada. Próximo: vincular os anúncios"). Sem o módulo fiscal, o roteiro não menciona nota; sem Financeiro, não menciona repasse.

**Estados.** Carregando: esqueleto dos passos. Vazio (nenhuma conta): só o passo 1 em destaque e os demais cinzas com "Depois de conectar". Erro: cada passo mostra o que houve ("Não foi possível importar os anúncios: o Mercado Livre demorou a responder") e "Tentar de novo".

## 4. Contas do canal

### 4.1 Lista (`/app/canais/contas`)

| Coluna | Conteúdo |
|---|---|
| Conta | Canal e apelido: "Mercado Livre — Loja Exemplo" |
| Situação | Chip com ícone e texto: **Conectada**, **Acesso vencido** (alerta, com "Reautorizar"), **Pausada** (informativo; só pausa de pessoa, ou "Pausada: cópia de outro ambiente"), **Desconectada**. Marca **"Canal não liberado"** quando o módulo do canal está desligado |
| Chaves | Três marcas com texto: "Pedidos: ligada · Estoque: ligada · Preço: desligada" |
| Anúncios | "94 vinculados de 128" |
| Último pedido | Data e hora de Brasília |
| Pendências | Contagem com link |
| Ação | "Abrir"; "Reautorizar" quando for o caso |

Ação da tela: "Conectar conta" (`marketplaces.create`). **Vazio:** "Nenhuma conta conectada. Conecte a conta que você já tem no marketplace para ver os pedidos e manter o estoque certo." com "Conectar conta". **Erro:** "Não foi possível carregar as contas. Tente de novo; se continuar, veja a saúde da integração."

**Parâmetros da empresa** (recolhidos abaixo da lista, `marketplaces.edit`): prazo de eliminação do dado do comprador (30 a 365 dias, padrão 90; **vale para a empresa toda**), **percentual do imposto estimado** (U-5; vazio = "Sem imposto: falta a nota"), prazo do "Aguardando vínculo" e os limites do "Retido para conferência".

### 4.2 Detalhe (`/app/canais/contas/$id`)

Cabeçalho: nome, chip da situação, identificação do vendedor no canal, "Pausar" / "Retomar", "Reautorizar", menu com "Desconectar" (`marketplaces.delete`, 2FA, com a confirmação "Desconectar" e o efeito: "Os anúncios deixam de receber estoque e preço e os pedidos novos não serão importados. Pedidos e vínculos ficam guardados"). Abas: **Chaves e parâmetros · Anúncios · Histórico**.

**As três chaves** (`marketplaces.edit`, U-1), no topo, em ordem:

| Chave | Estado inicial | Ao ligar |
|---|---|---|
| **Importar pedidos** | Desligada | Confirmação simples: "O sistema passa a trazer os pedidos pagos e a reservar o estoque." |
| **Enviar estoque** | Desligada; **só liga com "Importar pedidos" ligada** (senão a chave fica travada, com o motivo) | Pergunta "Outro sistema atualiza o estoque desta conta? Desligue lá antes de ligar aqui." e a prévia agrupada (seção 7.3) |
| **Enviar preço** | Desligada | Prévia agrupada de preço |

Desligar uma chave para aquele envio; os pedidos já importados continuam. Desligar "Importar pedidos" com "Enviar estoque" ligada desliga as duas, e a confirmação diz.

**Pausar** (`marketplaces.edit`): interrompe tudo, sem desconectar; a confirmação diz o que para e que "o que acontecer no canal enquanto estiver pausada será importado ao retomar".

**Parâmetros** (`marketplaces.edit`, cada campo com `<Dica>`):

| Campo | Padrão sugerido | Dica |
|---|---|---|
| Local de estoque | O local principal; mostra o disponível total dele | "O canal enxerga o disponível deste local" |
| Tabela de preço | A tabela do canal "Marketplace", se existir; senão a padrão. **É escolhida só aqui** | "O preço publicado vem desta tabela, nunca abaixo do mínimo" |
| Reserva de segurança | **0**, **em unidades** (U-12) | "A folga que nunca é publicada. Com reserva 2, um produto com 10 disponíveis aparece com 8 no canal" |
| Reserva por produto | Lista de exceções (produto, unidades) | |
| **Onde o dinheiro cai** | A conta do canal no Financeiro | "A conta em que o canal libera o dinheiro. Usada para conferir o repasse" |
| Centro de custo | Um por conta do canal, sugerido | |
| **Onde lançar cada tarifa** | Ver abaixo | |
| Emitir a nota a partir de | **Pago no canal** (ou "Separado") | "Em que momento o pedido entra na fila de notas" |
| Nota sem clique | Desligado | Ver "Consentimento" abaixo |
| Tolerância do repasse por pedido | R$ 0,00 | "Diferença de centavos até este valor não trava a confirmação" |
| Produto genérico | Vazio | "Usado quando um pedido chega de um anúncio sem vínculo e você escolhe seguir sem vincular" |
| Envio | Prazo de despacho vem do canal; a tela só mostra | |

**Onde lançar cada tarifa.** Tabela com uma linha por tipo (Comissão, Tarifa fixa, Frete do vendedor, Antecipação, Impostos retidos, Ajustes e estornos) e a conta do plano de contas sugerida (`marketplaces.edit` e `finance.edit`). O cabeçalho traz o selo **"A confirmar com a contadora"** enquanto não for marcado como confirmado; "Marcar como confirmado" registra quem e quando. **O selo aparece só aqui e no repasse** (U-13), nunca no Resultado nem na Visão geral. Linha sem conta aparece em âmbar e o repasse não é confirmado até escolher ("Escolha onde lançar a comissão").

**Consentimento para a nota sem clique** (U-9, [PO]). Caixa com o texto exato **"Autorizo emitir sozinho as notas dos pedidos pagos deste canal"**, desligada por padrão. Marcar exige `fiscal.approve`, pede 2FA no ato e mostra o efeito: "As notas dos pedidos pagos desta conta passam a ser emitidas sem alguém clicar. O que não puder sair sozinho continua na fila, com o motivo. Você pode retirar a autorização a qualquer momento." Fica registrado quem autorizou e quando, à vista. Sem o módulo fiscal ou sem DIFAL para o caso, a caixa explica por que não se aplica.

Salvar parâmetros: "Salvar parâmetros" → "Parâmetros salvos". Mudar local, tabela ou reserva com a chave ligada abre a prévia agrupada e pede a confirmação "Aplicar e reenviar".

**Estados.** Carregando: esqueleto. Erro: "Não foi possível carregar a conta" com "Tentar de novo". Sem permissão de editar: campos em leitura, sem botão.

## 5. Conectar conta

Painel de 3 passos, aberto por "Conectar conta" (`marketplaces.create`).

1. **Escolher o canal.** Cartões dos canais liberados. Canal com módulo não liberado: cartão com cadeado e "Funcionalidade não liberada nessa versão do sistema.".
2. **Antes de ir.** Texto: "Você será levado ao [canal] para autorizar o acesso. Use o usuário principal da conta de vendedor e **o mesmo navegador**. Depois volta para cá." Lista do que o sistema fará (ler anúncios e pedidos; **enviar estoque e preço só depois que você ligar cada chave**). A pergunta **"Outro sistema atualiza o estoque desta conta?"** (Sim / Não / Não sei), com o texto "Desligue lá antes de ligar aqui." quando a resposta é sim ou não sei. Pede o **2FA no ato**, e o botão é **"Ir para o Mercado Livre"**.
3. **Volta.** O canal devolve para o domínio central, que leva a `/app/canais/contas/retorno`. Essa **tela** mostra "Concluindo a conexão", conclui e leva aos Primeiros passos, no passo 2, com "Conta conectada: Mercado Livre — Loja Exemplo". Os Proprietários da empresa recebem um e-mail avisando da conexão.

| Erro | O que a tela diz | O que fazer |
|---|---|---|
| Pessoa recusou ou fechou a tela do canal | "A autorização não foi concluída. Nada foi conectado." | "Tentar de novo" |
| Link de volta vencido ou já usado | "O link expirou. Por segurança ele vale por poucos minutos." | "Começar de novo" |
| Voltou em outro navegador ou aparelho | "Conclua a conexão no mesmo navegador em que começou." | "Começar de novo" |
| **Conta já conectada em outra empresa** | "Esta conta do [canal] já está conectada a outra empresa no BemAqui. Uma conta só pode ficar em uma empresa." (sem dizer qual) | "Falar com o suporte" (há procedimento para liberar) e "Usar outra conta" |
| Conta já conectada nesta empresa | "Esta conta já está conectada. Quer reautorizar?" | "Reautorizar" |
| **Problema no aplicativo do BemAqui no canal** (não aprovado, ou credencial recusada) | "O [canal] não está aceitando o BemAqui agora. Isso é do nosso lado e não é um erro seu. Já fomos avisados." | "Avisar quando voltar" (cria aviso) |
| Usuário sem poder de autorizar (não é o titular) | "Entre com o usuário principal da conta de vendedor." | "Tentar de novo" |
| Canal fora do ar | "O [canal] não respondeu. Tente em alguns minutos." | "Tentar de novo" |
| Código do 2FA errado | "Código incorreto. Confira o aplicativo autenticador." | Digitar de novo |

**Reautorizar** repete a ida e volta com a mesma conta (não cria outra) e, na volta, o sistema confere que é o mesmo vendedor; se for outro, avisa "Esta é outra conta do canal. Reautorize com a conta [apelido]." Nenhuma mensagem mostra token, código de autorização ou resposta bruta do canal.

## 6. Anúncios e vínculos

Tela `/app/canais/anuncios` (`marketplaces.view`; **vincular exige `marketplaces.edit`**).

**Cabeçalho.** Seletor de conta (padrão: todas), busca por título, SKU do anúncio, código de barras ou código do produto, e **abas-filtro com contagem** (a contagem nunca depende só de cor): **Sem vínculo · Sugestão de vínculo · Vinculados · Retidos · Com erro**. A tela abre na primeira aba com contagem maior que zero, nessa ordem.

**"Sem vínculo" vem ordenado pelas vendas dos últimos 30 dias** (U-2), com a faixa no topo: "21 anúncios sem vínculo respondem por 34% das suas vendas". Anúncio novo detectado depois da primeira importação entra aqui com o chip "Novo" e gera o aviso "1 anúncio novo para vincular" (U-15).

| Coluna | Conteúdo |
|---|---|
| Anúncio | Título, código do anúncio no canal, situação no canal (ativo, pausado) e "Ver no canal" (abre em outra aba). **Sem foto**: a política de conteúdo do site bloqueia imagem de fora |
| Vendas (30 dias) | Unidades e valor |
| Produto vinculado | Código e nome, ou "Sem vínculo"; "Sugestão: PRD-0123 (SKU igual)" em chip informativo |
| Quantidade por unidade | "1", "6 (caixa)" |
| Estoque | **Publicado × disponível**: "8 no canal · 10 disponíveis" |
| Preço | **Publicado × tabela × mínimo**: "R$ 89,90 · tabela R$ 89,90 · mínimo R$ 72,00" |
| Situação | Chip: "Em dia", "Aguardando envio", "Envio desligado", "Retido para conferência", "Abaixo do mínimo, não atualizado", "Sem preço mínimo: preço não enviado", "O canal recusou", "Erro: motivo curto" |
| Ação | "Vincular", "Trocar vínculo", "Desvincular" |

No celular as colunas viram cartão (seção 16).

**Vincular à mão.** "Vincular" abre painel com busca de produto (por código, nome ou código de barras), mostra o que seria publicado ("O canal passaria a ver 8 unidades") e confirma com **"Vincular"** → "Anúncio vinculado". O campo **Quantidade por unidade vendida** (padrão 1) aceita **só número inteiro, 1 ou mais**, e tem um exemplo vivo ao lado: "Com 6: o canal vê 1 (10 disponíveis ÷ 6, arredondado para baixo) e cada venda baixa 6."

**Variação.** Anúncio com variações mostra uma linha-mãe recolhível e uma linha por variação (cor, tamanho), cada uma com o seu vínculo. A sugestão é por variação.

**Kit.** Produto vinculado que é kit mostra o chip "Kit" e o disponível é o do **menor componente** ("Limitado por: Parafuso M6, 14 disponíveis").

**Vincular em lote pelas sugestões.** Botão "Vincular sugestões" na aba "Sugestão de vínculo" (e no passo 2 do roteiro).

1. Abre painel com a **prévia**: anúncio, produto sugerido e o motivo. **"SKU igual"** e **"Código de barras igual"** vêm marcados; **"Quase igual: confira"** (SKU igual sem diferença de maiúsculas e espaços) vem desmarcado. Há "Marcar todas as iguais".
2. Linhas com conflito (dois produtos para o mesmo código, produto inativo, SKU duplicado no cadastro) vêm sem caixa e com o motivo; nunca entram no lote.
3. O botão mostra a contagem: **"Vincular 87 anúncios"**. A confirmação diz o efeito conforme as chaves: "Nada é enviado ao canal até você ligar Enviar estoque." ou, com a chave ligada, "Estes anúncios passam a receber estoque agora" e a prévia agrupada. **Lote grande com a chave ligada fica retido para conferência** (seção 7.4).
4. Resultado em `aria-live`: "87 anúncios vinculados. 3 não puderam ser vinculados: ver motivos". Próximo passo oferecido. "Desfazer" fica disponível por alguns minutos e desfaz o lote inteiro.

**Vincular por planilha** (U-2). "Exportar vínculos" baixa a planilha com todos os anúncios (código do anúncio, variação, título, SKU, produto vinculado, quantidade por unidade). A pessoa preenche o código do produto e "Importar vínculos" mostra a prévia: quantos serão criados, trocados e ignorados, e os erros por linha ("Linha 14: produto não encontrado", "Linha 22: quantidade precisa ser inteira, 1 ou mais"). Só grava depois de "Vincular N anúncios".

**No cadastro do produto** (U-15): "Copiar o código para o SKU do anúncio" (copia o código para colar no canal) e o link "Criar anúncio no Mercado Livre (abre em outra aba)". O sistema não publica anúncio nesta fase.

**Com erro.** Motivos legíveis e a ação: "O canal recusou: anúncio com preço automático ligado lá" ("Ver no canal"), "Produto vinculado está inativo" ("Trocar vínculo"), "Preço abaixo do mínimo" ("Ver preço"), "O anúncio mudou no canal e não bate com o vínculo" ("Conferir vínculo"). **"O canal recusou" é situação, não falha**: o sistema não fica tentando.

**Importação.** "Importar anúncios de novo" (`edit`) atualiza a lista; roda também por agenda. Mostra "Última importação: hoje 08:12".

**Estados.** Carregando: linhas-esqueleto. Vazio sem conta: "Conecte uma conta para ver os anúncios." com "Conectar conta". Vazio com conta mas sem anúncio: "Nenhum anúncio encontrado nesta conta. Confira se a conta tem anúncios ativos no canal." com "Importar anúncios de novo". Aba vazia: mensagem positiva ("Nenhum anúncio sem vínculo") e a aba seguinte com pendência. Erro: "Não foi possível carregar os anúncios" com "Tentar de novo".

## 7. Estoque e preço publicados

### 7.1 O que o canal enxerga

Bloco no detalhe do anúncio (`/app/canais/anuncios/$id`) e colunas da lista.

> **Estoque publicado = disponível − reserva de segurança** (divide pela quantidade por unidade, arredonda para baixo, nunca fica negativo)

O bloco mostra a conta com os números do produto: "Físico 14 − reservado 4 = **disponível 10** · − reserva de segurança 2 = **8 no canal**". Para kit: o menor componente. A última linha diz "Enviado ao canal hoje 09:41", "Aguardando envio", "Enviar estoque desligada: ainda não enviado" ou "Retido para conferência".

### 7.2 Preço

Três valores lado a lado, com rótulo e não só cor: **Publicado**, **Tabela da conta**, **Mínimo**.

| Estado | Chip | O que a tela diz |
|---|---|---|
| Em dia | "Em dia" | Publicado = tabela |
| Aguardando envio | "Aguardando envio" | O preço da tabela mudou e a fila vai enviar |
| Chave desligada | "Enviar preço desligada" | O sistema não mexe no preço deste anúncio |
| **Abaixo do mínimo** | "Abaixo do mínimo, não atualizado" (alerta) | "O preço da tabela (R$ 68,00) está abaixo do mínimo (R$ 72,00). O canal continua com R$ 89,90." Ações: "Ver tabela de preço" e "Ajustar o mínimo" (`pricing.edit`) |
| **Sem preço mínimo** | "Sem preço mínimo: preço não enviado" | "Defina o preço mínimo do produto para o sistema poder enviar o preço." Ação: "Definir o mínimo" ([PO], S-4) |
| **Retido** | "Retido para conferência" | "O preço cairia de R$ 89,90 para R$ 39,90 (−56%). Confira antes de enviar." |
| O canal recusou | "O canal recusou" (informativo) | O motivo, em texto seguro, e "Ver no canal" |
| Preço do canal diferente da tabela | "Diferente da tabela" (informativo) | Mostra a diferença; só informa |

### 7.3 Prévia ao ligar "Enviar estoque" ou "Enviar preço" (U-1)

Painel com a **prévia completa e agrupada**, cada grupo abrindo a lista:

> **37 vão a zero · 12 caem mais da metade · 45 sobem · 61 não mudam**

- Os que **vão a zero** têm **confirmação própria**: caixa "Entendi que 37 anúncios ficarão sem estoque no canal" e a lista à vista. Sem marcar, o botão não habilita.
- Cada grupo tem "Corrigir" (leva ao local, à reserva ou ao vínculo).
- Botão final com o verbo: **"Ligar Enviar estoque"** → "Enviar estoque ligada. Primeiro envio em andamento".

### 7.4 Retido para conferência (S-4)

Aba "Retidos" em Anúncios e linha na Visão geral. Entra ali, sem ir ao canal:

| O que retém | Exemplo |
|---|---|
| Preço que **cai** além do limite | "R$ 89,90 → R$ 39,90 (−56%)" |
| Estoque que **sobe** além do limite | "8 → 480" |
| Lote acima de N anúncios de uma vez | "Vínculo de 300 anúncios" |

Quem tem `marketplaces.approve` vê as linhas com antes, depois e quem causou a mudança, e escolhe **"Liberar N alterações"** ou "Descartar". Queda de estoque e subida de preço nunca são retidas. Quem não tem a permissão vê "Aguardando conferência de quem aprova".

### 7.5 Divergências corrigidas pela varredura

Quando a conferência periódica acha um estoque no canal diferente do esperado, o sistema corrige e registra. O bloco mostra "Corrigido pela conferência em 28/11: o canal tinha 12, foi para 8" e o contador "3 correções esta semana" aparece na Saúde. A correção é só de estoque publicado, por isso não pede confirmação; fica visível no histórico do anúncio. A conferência só corrige com "Importar pedidos" ligada.

## 8. Pedidos do canal

### 8.1 Uma fila só: a lista de pedidos (`/app/loja/pedidos`)

O pedido do canal **é** um pedido de venda e aparece na lista existente. **É também a fila do auxiliar: não existe outra** (U-7). Acrescenta-se:

- filtro **"Canal"** (Todos, Loja própria/PDV, Mercado Livre, e as contas), por URL (`?canal=`);
- coluna **Canal** com **selo** (nome curto do canal e o número do pedido no canal, "ML 2000012345678");
- coluna **"Despachar até"**;
- marcas de pendência como chips;
- **filtros de trabalho com contagem**, em ordem:

| Filtro | O que reúne | Ação em lote |
|---|---|---|
| **Aguardando vínculo (3)** | Pedido com item de anúncio sem vínculo. **O pedido aparece, não some** (A-6), com o prazo | "Vincular agora" / "Usar produto genérico" (por pedido) |
| **A separar (9)** | Pedido pago com reserva, ainda sem separação | **"Marcar 9 como separados"** e "Imprimir lista de separação" |
| **Emitir nota (12)** | Pedido no estado do parâmetro da conta (padrão: pago no canal), sem nota | **"Emitir todas (12)"**, com **uma** confirmação |
| **Aguardando o canal aceitar a nota (3)** | Nota emitida e enviada, o canal ainda não confirmou | Nenhuma; só acompanha |
| **Imprimir etiqueta (10)** | Nota aceita pelo canal e envio do canal, sem etiqueta impressa | **"Imprimir 10 etiquetas"**, **sem confirmação** |
| **Despachar hoje (6)** | Prazo de despacho vence hoje ou já venceu | Nenhuma: quem diz que saiu é o canal |

Sem o módulo de canais, nada disso aparece. **Não existe "Marcar como despachado"** para envio do canal (revisão §7).

**Prazo de despacho em destaque.** A coluna "Despachar até" mostra data e hora, com **contagem regressiva em texto** ("hoje 16:00, falta 1 h 40") e: faixa lateral **vermelha** com "Atrasado" quando passou; **âmbar** com "Vence hoje" quando é do dia. Cor e texto andam juntos. A ordenação padrão dos filtros de trabalho é pelo prazo mais próximo.

**Ações em lote.**

1. **"Marcar 9 como separados"** (`sales.edit`): confirma a separação e segue. **Separar não mexe em estoque** (a baixa foi na venda, ao pagar); a confirmação só avisa quantos pedidos serão separados e que a lista de separação pode ser impressa (VND-02b-1).
2. **"Emitir todas (12)"** (`fiscal.create`): **uma** confirmação, com o efeito fiscal: "Serão emitidas 12 notas fiscais de saída, no valor total de R$ 3.480,00. Isso não pode ser desfeito; só pode ser cancelado dentro do prazo da SEFAZ." Linhas que **não podem** entrar vêm separadas, com o motivo e a saída ("Pedido 2000012 sem endereço", "Venda para outro estado a pessoa física: o sistema ainda não emite. **Enviar o XML da nota emitida por fora**", U-8).
3. Resultado em `aria-live="polite"`, na tela: "10 notas emitidas. 2 com problema: ver", e cada falha com o que fazer. As autorizadas vão ao canal sozinhas e passam por "Aguardando o canal aceitar a nota".
4. **"Imprimir 10 etiquetas"** (`marketplaces.ship`): **sem confirmação**, porque etiqueta não tem efeito fiscal, financeiro nem de estoque. Abre o diálogo de impressão com o formato (**PDF 10 × 15 por padrão**; a escolha fica guardada **por usuário** e troca ali mesmo, U-11). A etiqueta pode ser impressa de novo.
5. Próximo passo oferecido: terminada a emissão, "Imprimir 10 etiquetas" quando o canal aceitar; terminada a etiqueta, "Ver o que despachar hoje".

Com o **consentimento permanente** da conta (U-9), o filtro "Emitir nota" mostra só o que não saiu sozinho, com o motivo, e a lista ganha a marca "Nota emitida sem clique" nas que saíram.

**Enviar o XML da nota emitida por fora** (U-8): painel no pedido, com o envio do arquivo. O sistema lê e mostra chave, emitente, destinatário, valor e impostos, confere ("O valor da nota bate com o pedido") e pede "Enviar ao Mercado Livre". Recusa com motivo claro: "O emitente desta nota não é a sua empresa", "Esta nota já está em outro pedido".

**Estados.** Carregando: contagens em esqueleto. Vazio de um filtro: mensagem positiva ("Nada para separar agora"). Vazio geral: "Tudo em dia. Próximo prazo: amanhã 11:00". Erro: "Não foi possível carregar os pedidos" com "Tentar de novo".

### 8.2 Aguardando vínculo (A-6)

O pedido com item de anúncio sem vínculo **aparece na lista** com o chip "Aguardando vínculo", o valor, o prazo de despacho e o prazo da pendência. O detalhe mostra o item em destaque, com duas saídas:

- **"Vincular agora"**: abre o painel de vínculo já com o anúncio; ao vincular, o pedido segue sozinho.
- **"Usar produto genérico"** (se a conta tem um configurado): a confirmação diz "O item entra como 'Produto genérico'. Não baixa estoque de nenhum produto e o resultado deste pedido fica sem custo." Sem produto genérico configurado, o botão leva ao parâmetro.

### 8.3 Pendências (bloco da Visão geral e lista)

Cada tipo tem o texto do problema, o prazo e **as saídas, que levam direto à tela** (U-10).

| Pendência | O que significa | Saídas |
|---|---|---|
| **Vendido sem saldo** | O pedido já foi vendido no canal, mas o disponível não cobre. Mostra o **prazo de despacho** | **"Ajustar estoque"** (quando o saldo do sistema é que está errado), "Reservar de outro local", "Comprar", e **"Cancelar no Mercado Livre (abre em outra aba)"**, que depois oferece **"Já fiz"** |
| **Aguardando vínculo** | Um item é de anúncio sem vínculo. Mostra o prazo | "Vincular agora" / "Usar produto genérico" |
| **Vendido abaixo do mínimo** | O preço do canal ficou abaixo do mínimo (D-08). Nada é bloqueado depois da venda | "Ajustar o preço do anúncio" e **"Marcar como visto"** |
| **Cancelar ou devolver a nota** | Cancelado no canal com nota autorizada. Mostra **até quando dá para cancelar** ("Dá para cancelar até amanhã 14:10") | "Cancelar a nota" / "Emitir nota de devolução" (`fiscal.approve`) |
| Pedido sem endereço ou sem documento | Impede a nota | "Completar os dados do comprador" (exige `view_buyer_data`; senão "Pedir a quem tem acesso") |
| Nota não aceita pelo canal | O envio falhou depois das tentativas | "Reenviar nota" |

**Padrão para o que se resolve no painel do canal:** o botão diz "… no Mercado Livre (abre em outra aba)" e, ao voltar, a linha oferece **"Já fiz"**, que tira a pendência da frente até o canal confirmar.

Resolvida a pendência, a linha some e a tela mostra "Pendência resolvida". "Vendido sem saldo" e prazo de despacho vencendo também vão por e-mail (U-13).

## 9. Detalhe do pedido do canal

É a tela de pedido de venda existente (`/app/loja/pedidos/$id`), que ganha os blocos do canal. O cabeçalho mostra o selo do canal, o número do pedido no canal ("Ver no Mercado Livre", em outra aba), o chip de situação e as marcas de pendência.

| Bloco | Conteúdo |
|---|---|
| **Resumo** | Itens com o anúncio e o produto vinculado, quantidade, **preço do canal** e a diferença para a tabela e para o mínimo ("R$ 4,10 abaixo da tabela"). Pagamento "Pago no canal" com data. Item sem vínculo em destaque, com as duas saídas |
| **Comprador** | Apelido do canal, cidade e UF sempre. **Com `marketplaces.ship`** (auxiliar): nome e **endereço de entrega completos**, com "Corrigir endereço"; **documento mascarado** ("•••.•••.•••-12"). **Com `marketplaces.view_buyer_data`**: tudo, com a nota "Cada visualização fica registrada". Sem nenhuma das duas: tudo mascarado, "Dado protegido", sem botão de revelar (U-3) |
| **Tarifas do canal** | Tabela por tipo (**Comissão**, Tarifa fixa, Frete do vendedor, Antecipação…), valor e **origem** ("informada pelo canal" ou "estimada"); total, líquido esperado e data prevista. Faixa "Previsto" até o repasse ser importado, depois "Realizado" |
| **Envio** | Forma de envio, **prazo de despacho em destaque**, situação do envio, rastreio e "Imprimir etiqueta" (`marketplaces.ship`, sem confirmação). Pedido do Full: "Enviado pelo canal. O estoque está no centro do canal: nada a separar e nada baixa do seu estoque aqui" (D-15) |
| **Nota** | Situação (sem nota, em emissão, autorizada, rejeitada, "Emitida por fora"), chave, "Emitir nota" (confirmação fiscal), "Enviar o XML da nota emitida por fora", "Baixar XML" e "Ver DANFE". **"Aguardando o canal aceitar a nota"**, **"Aceita pelo canal"** com data, ou "O canal não aceitou: tentar de novo" com o motivo |
| **Financeiro** | O título contra o canal (bruto, tarifas esperadas, líquido, data prevista) e o repasse em que entrou, quando houver; "Repasse ainda não conferido" enquanto não confirmado |
| **Ocorrências** | Cancelamento, devolução, reclamação (seção 10) |
| **Linha do tempo** | Tudo em ordem, com quem e quando: "Pedido recebido do canal", "Reservado", "Separado por Ana", "Nota 1234 emitida por Ana" (ou "emitida sem clique, autorizado por João em 02/12"), "Nota aceita pelo canal", "Etiqueta impressa por Ana", "Despachado", "Entregue", "Repasse importado", "Repasse confirmado" |

**Resultado do pedido**, no topo à direita, **só para quem tem `sales.view_cost`** (sem custo não há margem): "Vendeu R$ 129,90 · sobrou R$ 27,40 (21%)", com a conta aberta em um clique: receita − custo − tarifas do canal (comissão, tarifa fixa, frete…) − imposto. Estado "Previsto" ou "Realizado"; chip "Imposto estimado" ou "Sem imposto: falta a nota".

**Estados.** Carregando: esqueleto por bloco, para o cabeçalho aparecer primeiro. Erro de um bloco isolado não derruba a tela. Dado do comprador nunca aparece em mensagem de erro, título da página ou notificação.

## 10. Cancelamentos, devoluções e reclamações

Vêm do canal, pela reconsulta, e aparecem no bloco **Ocorrências** do pedido, no bloco da Visão geral e na lista (filtros "Abertas", "Aguardando você", "Resolvidas").

| Ocorrência | O que o sistema faz sozinho | O que a pessoa faz |
|---|---|---|
| **Cancelamento antes da nota** (M2) | Cancela o pedido de venda e **libera a reserva**. Linha do tempo: "Cancelado pelo comprador no canal" | Nada; vê o aviso |
| **Cancelamento depois da nota** (M2) | **Não desfaz nada sozinho.** Cria a tarefa "Cancelar ou devolver a nota" na Minha pauta de quem tem **`fiscal.approve`**, com **até quando dá para cancelar** | "Cancelar a nota" (dentro do prazo) ou "Emitir nota de devolução", cada um com a confirmação fiscal do verbo |
| **Devolução** (M2 mostra; M4 recebe) | Mostra a devolução com a situação, o **motivo** e o prazo | "Receber a devolução" (devolução de venda fora do caixa, MKT-00k2, com a confirmação de estoque: "Dar entrada de 1 unidade em Estoque principal") e a nota de devolução quando a nota existe |
| **Reclamação / mediação** | Mostra o **prazo de resposta**, o **motivo** e "Responder no Mercado Livre (abre em outra aba)" | Responder no canal; depois "Já fiz". A tela avisa quando o canal decide |

A reclamação com prazo vence em destaque (vermelho "Atrasada", âmbar "Vence hoje") porque derruba a reputação da conta. O efeito financeiro (reembolso, estorno de tarifa) **não é lançado aqui**: chega no repasse. A tela avisa: "O efeito no dinheiro aparece no próximo repasse".

**Estados.** Vazio: "Nenhuma ocorrência aberta." Erro: "Não foi possível carregar as ocorrências".

## 11. Repasses

Tela `/app/canais/repasses` (`marketplaces.view`; importar e subir arquivo exigem `edit`; confirmar exige `marketplaces.approve`). Entrega M5; antes dela, a tela mostra só a aba "Previsão" e o aviso "A conferência do repasse ainda não está disponível. Baixe o título contra o canal pela tela de Contas a receber".

**Duas abas.** **Previsão**: o que o canal deve liberar nos próximos dias, por data prevista, com o total da semana. **Repasses**: o que o canal já liberou (a palavra "liberação" aparece só no detalhe, como termo do canal).

**Visão por semana** (U-6). Cada semana abre com o resumo e a ação principal:

> **Semana de 23 a 29/11: 6 repasses, R$ 8.206,12 · 5 sem diferença · 1 com diferença de R$ −18,40**
> **Confirmar 5 repasses sem diferença**

| Coluna | Conteúdo |
|---|---|
| Repasse | Número (`REP-…`), conta, data da liberação |
| Liberado × esperado | Os dois valores e a **diferença** sempre visível, em chip com sinal e texto ("Diferença R$ −18,40"; "Dentro da tolerância") |
| Situação | **Repasse ainda não conferido**, **Sem diferença**, **Com diferença**, **Confirmado** |
| Origem | "Importado do canal" ou o selo **"Arquivo enviado por Ana"** (S-10) |
| Ação | "Abrir", "Confirmar" |

**Importar.** Sozinho, todo dia; "Importar repasses agora"; ou "Enviar o relatório do canal". **Importar já torna o resultado "realizado"**: a tela diz "Resultado atualizado com as tarifas reais. Falta confirmar para baixar os títulos."

**Detalhe do repasse** (`/app/canais/repasses/$id`):

| Bloco | Conteúdo |
|---|---|
| Resumo | Esperado × liberado × diferença; a entrada em "Onde o dinheiro cai" que casou (data, valor) ou "Nenhuma entrada encontrada no extrato" |
| Liberações | Por pedido: valor bruto, tarifas (por tipo), estornos, ajustes, líquido liberado. Cada linha com o link do pedido |
| Diferenças | Linhas em que o liberado difere do esperado acima da tolerância, com o motivo quando o canal informa e a ação "Ver pedido". Ajuste sem pedido aparece como linha avulsa |
| Despesas do canal | O que será lançado em cada conta de "Onde lançar cada tarifa" (Comissão R$ 612,00 → conta X) e o selo "A confirmar com a contadora" se não estiver confirmado |

**Confirmar** (`marketplaces.approve`, U-6):

- **"Confirmar 5 repasses sem diferença"**: **um** 2FA para o conjunto. A confirmação mostra o efeito: "Serão baixados 41 títulos contra o canal, no valor de R$ 8.206,12, e lançadas despesas de R$ 1.044,30 em tarifas do canal."
- Repasse **com diferença**: um a um, com a **justificativa** e a diferença aceita à vista.
- **Quem pode.** Quem importou pode confirmar, conforme o parâmetro de autoconfirmação da conciliação que a empresa já usa. **Exceção: repasse de arquivo enviado por pessoa** sempre exige a conferência com o extrato fechada e **não pode ser confirmado por quem enviou o arquivo**; o botão explica: "Este repasse veio de um arquivo enviado por você. Outra pessoa precisa confirmar."
- Tipo de tarifa sem conta bloqueia: "Escolha onde lançar a antecipação para confirmar."
- Resultado: "5 repasses confirmados" e o próximo passo "Ver o resultado do canal". **Nada é baixado sem a confirmação**; "Desfazer confirmação" existe para quem tem `approve`, com motivo, e estorna as baixas e as despesas.

**Estados.** Carregando: esqueleto. Vazio: "Nenhum repasse ainda. O canal libera o dinheiro algum tempo depois da entrega." Sem "Onde o dinheiro cai" definido: aviso com link ao parâmetro. Erro: "Não foi possível carregar os repasses" ou, na importação, "O arquivo do canal não pôde ser lido: confira se é o relatório de liberações".

## 12. Resultado do canal

Tela `/app/canais/resultado` (**`marketplaces.view` e `sales.view_cost`**; o gerente, no computador e no celular). **O diferencial do produto: quanto sobrou.** Existe desde a entrega de pedidos (M2), como previsto.

**Filtros:** período (padrão: mês corrente; atalhos "Últimos 30 dias", "Mês passado"), conta do canal, e a visão: **Por conta · Por produto · Por pedido**.

**Cabeçalho:** a mesma frase da Visão geral: "Este mês no Mercado Livre: vendeu R$ X, sobrou R$ Y (Z%)", e abaixo **"62% já confirmado pelo repasse"**.

**Cartões:** Vendeu, **Sobrou em R$**, **Sobrou em %**, Tarifas do canal, Pedidos. Cada cartão com a comparação com o período anterior em texto.

**Do que é feito o resultado** (barra horizontal e a tabela ao lado, ambas, para não depender da cor):

> **Receita − custo − tarifas do canal (comissão, tarifa fixa, frete…) − imposto = resultado**

A linha "tarifas do canal" abre nos tipos. A receita é a da **data da venda**. A margem de receita e custo é a mesma que o Vendas mostra: o módulo só subtrai tarifas e imposto.

| Visão | Colunas |
|---|---|
| Por conta | Conta, pedidos, receita, custo, tarifas do canal, imposto, resultado R$, resultado %, **já confirmado pelo repasse** |
| Por produto | Produto, unidades, receita, custo, tarifas, imposto, resultado R$, resultado %; ordena pelo resultado |
| Por pedido | Pedido, data, receita, custo, tarifas, imposto, resultado, estado |

**Previsto × realizado.** **Previsto** usa as tarifas esperadas; **realizado** usa as do repasse **importado** (não espera a confirmação). No computador, os dois lado a lado; no celular, o realizado quando houver e o previsto com chip quando não.

**Estados que explicam a lacuna.** Em vez de mostrar zero ou esconder a linha:

| Estado | Quando | Texto e ação |
|---|---|---|
| **"Imposto estimado"** | Pedido sem nota, com o percentual informado pelo dono | Chip no número. "Usando 6% informado nos parâmetros. Vale o da nota quando ela for emitida." |
| **"Sem imposto: falta a nota"** | Pedido sem nota e sem o percentual | "Resultado sem imposto." com "Emitir nota" e "Informar um percentual estimado" |
| **"Repasse ainda não conferido"** | Pedido entregue sem repasse importado | "Usando as tarifas esperadas. Será ajustado quando o repasse chegar." com "Ver repasses" |
| Sem custo | Produto sem custo, ou item em produto genérico | "Sem custo: o resultado está superestimado" com "Ver o produto" |

**Alertas propositivos no topo** (máximo três, em ordem de valor): "12 produtos vendem com resultado abaixo de 5% neste canal", "As tarifas do canal subiram de 15,5% para 17,1% da receita", "Vendido abaixo do mínimo: 4 pedidos". Cada alerta leva à tela que resolve; o sistema sugere, não muda preço sozinho.

**Gráfico.** Resultado por semana, com a série acessível em tabela ("Ver como tabela") e rótulos diretos; cores só por token.

**Vazio:** "Ainda não há pedidos no período. Depois do primeiro pedido, o resultado aparece aqui." **Sem `sales.view_cost`:** a tela mostra só pedidos, unidades e receita, e o texto "Para ver quanto sobrou, peça acesso ao custo." **Erro:** "Não foi possível calcular o resultado. Tentar de novo".

## 13. Saúde da integração

Bloco da Visão geral e o detalhe `/app/canais/saude`. Responde a pergunta do dono: **"está funcionando?"**, em uma linha por conta antes dos detalhes.

**Topo, por conta:** um chip único de resumo, com texto: **"Tudo certo"**, **"Atenção"** ou **"Parado"**, as três chaves e a frase do motivo ("O acesso à conta vence em 3 dias", "142 chamadas na fila, atraso de 6 min").

| Bloco | Conteúdo |
|---|---|
| **Fila** | Quantas chamadas esperam, a mais antiga, ritmo atual e se o canal pediu para ir mais devagar ("O canal limitou as chamadas; voltaremos ao ritmo normal às 14:20") |
| **Falhas** | Últimas falhas agrupadas por causa, com **o que fazer** em cada uma |
| **Acesso** | Validade e situação; se não renova mais: "Acesso vencido" e "Reautorizar" |
| **Números do dia** | Anúncios sem vínculo, pedidos com pendência, alterações retidas, divergências de estoque corrigidas, pedidos importados hoje |

**Falhas e o que fazer** (texto fixo por causa, sem corpo bruto da resposta nem dado do comprador):

| Causa | Texto | Ação |
|---|---|---|
| Acesso vencido ou revogado | "O canal não aceita mais o acesso desta conta." | **"Reautorizar"** |
| Problema no aplicativo do BemAqui no canal | "O canal não está aceitando o BemAqui agora. É do nosso lado: suas contas continuam conectadas e nada se perde." | Nenhuma; só informa. **A conta não muda de situação** (S-1) |
| Muitas chamadas | "O canal pediu para esperar. Nada se perde; a fila continua sozinha." | Nenhuma; só informa |
| Anúncio encerrado ou inexistente | "O anúncio não existe mais no canal." | "Desvincular" |
| Canal fora do ar | "O canal não respondeu. Tentamos de novo a cada poucos minutos." | "Tentar agora" |
| Pedido que não pôde ser importado | "Não foi possível importar o pedido 2000012." | "Tentar de novo" e "Ver motivo" |
| Conta copiada de outro ambiente | "Esta conta veio de uma cópia de outro ambiente e está pausada." | "Reautorizar" |

**Acesso a vencer.** Contagem regressiva em texto quando faltam menos de 7 dias e a renovação ainda não ocorreu ("O acesso à conta vence em 3 dias"). Reautorizar não derruba a fila: ela segura e retoma.

**Estados.** Carregando: esqueleto. Vazio (sem conta): "Conecte uma conta para acompanhar a saúde." Erro: "Não foi possível ler a saúde da integração" (a tela de saúde nunca depende da fila para abrir).

## 14. Avisos, e-mail e Minha pauta

O que vira alerta, para quem e o que acontece ao clicar (sempre direto na tela que resolve). Nenhum leva dado do comprador no texto.

| Evento | Para quem | Onde | Ação |
|---|---|---|---|
| **Conta conectada** | Proprietários | **E-mail** (S-5) | Ver a conta |
| **Acesso vencido** | Quem tem `marketplaces.create` | Sino, e-mail, Minha pauta (alta) | "Reautorizar" |
| Pedido novo **Vendido sem saldo** | `marketplaces.edit` | Sino, Minha pauta e **e-mail** (U-13) | Pendências |
| **Aguardando vínculo** | `marketplaces.edit` | Sino, Minha pauta | "Vincular agora" |
| **1 anúncio novo para vincular** (U-15) | `marketplaces.edit` | Minha pauta | Anúncios |
| **Alterações retidas para conferência** | `marketplaces.approve` | Sino, Minha pauta | Aba "Retidos" |
| **Vendido abaixo do mínimo** | `marketplaces.approve` | Minha pauta (resumo diário) | Ver pedido; "Marcar como visto" |
| Anúncio **abaixo do mínimo, não atualizado** | `marketplaces.edit` | Resumo diário | Ver preço |
| **Despachar hoje**: pedidos que vencem no dia | Quem separa (`sales.edit`) e quem despacha (`marketplaces.ship`) | Minha pauta e sino às 8h e uma hora antes do prazo; **e-mail quando o prazo está vencendo** (U-13) | Lista de pedidos, filtro "Despachar hoje" |
| Prazo de despacho **vencido** | Dono e auxiliar | Sino (urgente) e e-mail | Pedido |
| **Nota rejeitada** ou não aceita pelo canal | Quem emitiu | Minha pauta | "Corrigir" |
| **"Cancelar ou devolver a nota"** | **`fiscal.approve`** | Minha pauta, com o prazo | Pedido, bloco Ocorrências |
| Reclamação aberta ou perto do prazo | Dono | Sino, Minha pauta | Ocorrência |
| Repasses sem diferença para confirmar; repasse **com diferença** | `marketplaces.approve` | Minha pauta | Repasses |
| Divergência de estoque corrigida em volume (mais de N na semana) | Dono | Resumo semanal | Saúde |
| O canal voltou a aceitar o BemAqui (quem pediu "Avisar quando voltar") | Quem pediu | Sino | "Conectar conta" |

Regras: aviso de rotina é **agrupado** ("5 pedidos aguardando vínculo"), nunca um por pedido; o que exige ação do dia (prazo) é o único com horário. Quem não tem a permissão da ação não recebe o aviso. **O selo "A confirmar com a contadora" não gera aviso**: aparece só nos parâmetros e no repasse (U-13). Notificar não envia nada ao canal nem muda dado.

## 15. Ajuda e termos

Arquivos novos em `Ajuda/` (cabeçalho `titulo`, `rota`, `aba`, `padrao`, `modulo: marketplaces`; o teste de cobertura falha se uma rota ficar sem ajuda):

| Arquivo | Rota | Conteúdo |
|---|---|---|
| `canais-visao-geral.md` | `/app/canais` (e as listas de pendências e ocorrências) | Como ler "vendeu, sobrou", o que pede ação, cada pendência e a saída |
| `canais-inicio.md` | `/app/canais/inicio` | O roteiro e o que cada chave faz |
| `canais-contas.md` | `/app/canais/contas` e detalhe | Situações, as três chaves, pausar, reautorizar, parâmetros, onde lançar cada tarifa, nota sem clique |
| `canais-conectar.md` | `/app/canais/contas/retorno` | Erros e o que fazer |
| `canais-anuncios.md` | `/app/canais/anuncios` (abas "Sem vínculo", "Sugestão", "Vinculados", "Retidos", "Com erro") | Vínculo, variação, kit, quantidade por unidade, lote, planilha, retido para conferência |
| `canais-estoque-preco.md` | detalhe do anúncio | A conta do estoque publicado; preço e mínimo; prévia; varredura |
| `canais-pedidos.md` | `/app/loja/pedidos` com filtro de canal (aba própria da ajuda de Pedidos) | A fila: separar, emitir, aguardar o canal, etiqueta, despachar; aguardando vínculo; XML emitido por fora |
| `canais-pedido.md` | pedido com origem do canal | Blocos, dado protegido, tarifas, resultado do pedido |
| `canais-repasse.md` | `/app/canais/repasses` e detalhe | Importar, conferir, confirmar, diferenças |
| `canais-resultado.md` | `/app/canais/resultado` | O resultado, previsto × realizado, imposto estimado |
| `canais-saude.md` | `/app/canais/saude` | Fila, falhas, acesso |

A ajuda é escrita no mesmo commit da tela. Para o "Pergunte ao BemAqui", os textos usam só estes termos e citam a fonte. Configurações → Integrações só tem o cartão e usa a ajuda que já existe ali.

**`<Dica>` nos termos novos:** Conta do canal; Acesso vencido; Importar pedidos, Enviar estoque e Enviar preço; Vínculo; Quantidade por unidade vendida; Estoque publicado; Reserva de segurança; Retido para conferência; Aguardando vínculo; Produto genérico; Vendido sem saldo; Vendido abaixo do mínimo; Despachar hoje; Tarifas do canal; Onde o dinheiro cai; Onde lançar cada tarifa; Repasse; Previsto × realizado; Imposto estimado; Sem imposto: falta a nota; Repasse ainda não conferido; "A confirmar com a contadora"; Dado protegido.

## 16. Celular

O dono olha pelo celular; o auxiliar trabalha no computador (ou tablet na bancada). O trabalho em lote é do computador.

| Funciona no celular | Só no computador (e tablet) |
|---|---|
| Visão geral ("vendeu, sobrou", o que pede ação, saúde) e "Reautorizar" | Vincular em lote e por planilha |
| Lista de pedidos do canal e detalhe, com prazo em destaque | "Emitir todas" e "Imprimir N etiquetas" (a barra de lote não aparece; a linha mostra "Disponível no computador") |
| Pendências (ver, resolver uma a uma, "Já fiz", "Marcar como visto") | Parâmetros da conta, chaves e prévia (somente leitura) |
| Resultado do canal (cartões e as listas por conta e por pedido; realizado quando houver, previsto com chip quando não) | Conexão de conta (a ida e volta funciona, mas o texto sugere o computador) |
| Ocorrências e reclamações (ver e abrir no canal) | Confirmar repasses e liberar alterações retidas (leitura no celular) |
| Avisos e Minha pauta | |

A 400 px, tabelas viram **cartões** (uma coluna, prazo e situação no topo do cartão, ação principal como botão de 44 px). Ações com efeito fiscal ou financeiro pedem confirmação em tela inteira. No tablet, a lista de pedidos com as ações em lote e os repasses funcionam inteiros, inclusive em modo retrato.

## 17. Acessibilidade

- **Nunca só cor.** Todo chip de situação traz ícone e texto (Atrasado, Vence hoje, Abaixo do mínimo, Previsto, Imposto estimado, Retido para conferência); faixas laterais de prazo sempre têm o rótulo ao lado. Gráficos têm rótulo direto e a opção "Ver como tabela".
- **Tabelas** com cabeçalho semântico (`th scope`), navegação por teclado, ordenação por botão no cabeçalho com `aria-sort`, linha selecionável por Espaço, e "Marcar todos" por caixa no cabeçalho com estado indeterminado quando parcial.
- **Foco** visível (anel por token), ordem lógica, foco devolvido ao botão de origem ao fechar painel ou modal, e foco movido ao título do painel ao abrir. A barra fixa de lote é alcançável por teclado e não tampa a última linha.
- **`aria-live="polite"`** para o resultado de toda ação em lote ("10 notas emitidas, 2 com problema"), para "Enviar estoque ligada" e para o contador de selecionados; **`assertive`** só para falha que bloqueia ("A emissão parou: o SEFAZ não respondeu").
- Confirmações são diálogos com `role="dialog"`, título com o verbo, foco no botão seguro ("Cancelar") quando a ação é fiscal ou financeira, e a ação principal com o **mesmo verbo** do botão que a abriu. A caixa "Entendi que 37 anúncios ficarão sem estoque" é caixa de seleção de verdade, com rótulo.
- Contagem regressiva do prazo é texto, atualizada sem roubar foco, e anunciada só quando muda de faixa (de "vence hoje" para "atrasado").
- Contraste mínimo AA em claro e escuro; alvos de toque de pelo menos 44 px no celular.
- Dado protegido: o texto mascarado é lido como "dado protegido", e não como a sequência de bolinhas.
- Links que saem do sistema dizem "(abre em outra aba)" no texto, não só no ícone.

## 18. Pontos da revisão de UX, com a decisão

Os pontos que o plano levou à revisão e o que ela decidiu.

| # | O ponto | Decisão | Id |
|---|---|---|---|
| 1 | Dono e auxiliar na mesma tela | **Uma fila só para o auxiliar, a da lista de pedidos.** A Visão geral de quem só trabalha os pedidos mostra só o que pede ação. Ação `marketplaces.ship` e grupo "Expedição" | U-7, U-3 |
| 2 | "Sincronização desligada" por padrão pode soar como defeito | Sai a chave única. **Três chaves por conta, em ordem**, com prévia agrupada e confirmação própria para os que zeram | U-1 |
| 3 | Seis abas | Cinco: Visão geral · Anúncios · Repasses · Resultado · Contas. Pendências, ocorrências e saúde moram na Visão geral; a aba "Fila" sai | U-14, U-7 |
| 4 | Vínculo "Parecido" no lote | "Quase igual: confira", desmarcado; sugestão também por código de barras; planilha para quem tem centenas | U-2 |
| 5 | Quantidade por unidade vendida é difícil | Inteira, 1 ou mais, com exemplo vivo ao lado do campo | S-4 |
| 6 | "Emitir nota e imprimir etiqueta" de uma vez | Não: "Emitir todas (12)" com uma confirmação, o estado "Aguardando o canal aceitar a nota" e etiqueta **sem** confirmação. Emitir a partir de pago ou de separado é parâmetro | U-7, revisão §7 |
| 7 | Emissão automática (D-06) | Nota sem clique por **consentimento permanente** da conta, com 2FA e `fiscal.approve`, desligado por padrão | U-9 [PO] |
| 8 | "Cancelar no canal" quebra o fluxo | Padrão único: "… no Mercado Livre (abre em outra aba)" e depois "Já fiz". Se o canal permite cancelar pela API: **continua em aberto** (a MKT-000 lê a documentação) | U-10 |
| 9 | Dado mascarado impede o trabalho | Com `marketplaces.ship`, o auxiliar vê e corrige o endereço de entrega e imprime a etiqueta; o documento segue mascarado | U-3 [PO] |
| 10 | Selo "A confirmar com a contadora" vira ruído | O selo fica só nos parâmetros e no repasse; não gera aviso nem aparece no Resultado | U-13 |
| 11 | Margem sem imposto induz a erro | **Imposto estimado** por percentual informado pelo dono, com chip; sem o parâmetro, "Sem imposto: falta a nota" | U-5 [PO] |
| 12 | Previsto × realizado dobra as colunas | Realizado desde a importação dos repasses; "62% já confirmado pelo repasse"; no celular, realizado quando houver | U-6, §6 |
| 13 | Notificações demais | "Vendido sem saldo" e prazo de despacho vencendo também por e-mail; rotina agrupada. O corte fino da lista com o dono: **continua em aberto** | U-13 |
| 14 | "Conta já conectada em outra empresa" sem saída | Procedimento da plataforma para liberar um vendedor preso no índice; a tela leva ao suporte | S-5 |
| 15 | Reserva de segurança em % ou unidade | **Só unidades** nesta fase: em percentual, a última unidade nunca venderia | U-12 |
| 16 | Previsão de repasse antes da conciliação | O resultado previsto sobe para o M2 e abre a Visão geral; a aba "Previsão" continua no M5 | U-4, revisão §2.1 |
| 17 | Publicar anúncio fora do escopo | Continua fora, com três paliativos: aviso de anúncio novo, "Copiar o código para o SKU do anúncio" e link para criar no canal | U-15 |
| 18 | Onde moram Configurações, pendências, ocorrências e saúde | Configurações → Integrações só tem um cartão com link; a Visão geral passa a ser especificada (seção 2) | U-14 |
| 19 | Etiqueta | PDF 10 × 15 por padrão; a escolha é do usuário e troca no diálogo; pode imprimir de novo | U-11 |
