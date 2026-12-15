# ADR 0055 — Precificação: módulo `pricing`, política de preço e motor único

- **Status:** Aceita (28/11/2026)
- **Stories:** [PRC-01](../stories/PRC-01-precificacao-politica-motor.md) (módulo, política, motor); PRC-02 a PRC-05, CAT-08, CAT-03a (próximas)
- **Relaciona:** [Proposta de produto, custo e preço](../produto/produto-custo-preco.md) (decisões do PO de 27/11/2026, §14) · ADR 0003 (ações) · 0006 (módulos e contratos) · 0019 (arredondamento e `xmin`) · 0046 (perfis e módulo oculto) · 0047 (Catálogo e tabela de preço)

## Contexto

O preço sugerido era calculado em dois lugares (`QuotePricing` no orçamento, `MarginRules` no Catálogo), com dois padrões (`pricing.mode` + `pricing.default_pct` do tenant; margem por categoria do Catálogo) e sem impostos nem despesas variáveis sobre o preço. O PO decidiu (27/11/2026) um módulo de Precificação em **todos os perfis, Fábrica inclusive**, oculto até alguém configurar, com impostos, comissão, despesas e tarifa do canal "por dentro" (markup divisor), preço mínimo que bloqueia sem aprovação e tabelas por canal ou cliente resolvidas por `IPriceResolver`.

## Decisão

1. **Módulo `pricing`** (cinco camadas, schema `pricing`), dono da política, das exceções por categoria e, nas próximas stories, da ficha de custo e do custo de referência. Ações `pricing.view` (ver = ver custo, D7) e `pricing.edit`. Está nos quatro perfis (núcleo do `BusinessProfileCatalog`) e em todos os planos; a migration do catálogo grava a liberação nos tenants existentes.
2. **"Aguardando configuração"** é um estado novo, separado do oculto da ADR 0046: o módulo está liberado (a rota abre para quem tem acesso), mas o menu, o dock e a busca o escondem até a política ser gravada. Porta genérica `IModuleSetupState` (BuildingBlocks), consultada pelo `/me/permissions` (`setupPending`) só para módulos liberados. A entrada para configurar fica na seção "Precificação" de Configurações → Parâmetros, para quem tem `pricing.edit`. Sem política, nada muda para o tenant (regressão do perfil `factory`).
3. **Motor único `PriceFormation`** (código puro no `SharedKernel`):
   - despesas % = impostos + comissão + despesas variáveis + tarifa do canal, todas sobre o preço ("por dentro");
   - margem: `preço = custo ÷ (1 − (despesas% + margem%))`; markup: `preço = custo × (1 + markup%) ÷ (1 − despesas%)`;
   - soma ≥ 100% não tem preço (nulo; a API responde 422 "Não existe preço com essa soma de percentuais.");
   - margem exibida = margem de contribuição `(preço − custo − preço × despesas%) ÷ preço`;
   - arredondamento da política: centavo (`AwayFromZero`, padrão), para cima em 0,10, 0,50 ou 1,00, terminação ,90 ou ,99; nunca em preço digitado;
   - o `QuotePricing` e o `MarginRules` chamam o motor; com despesas 0% o resultado é idêntico ao de antes (o Catálogo mantém o "centavo para cima" sobre o preço bruto do motor).
4. **Política uma por tenant** (`pricing.policies`, chave fixa com índice único, `xmin`, auditada). Enquanto não gravada, a tela mostra os padrões antigos (`pricing.mode`, `pricing.default_pct`) como ponto de partida. Depois de gravada, ela é a **fonte única** do modo e do % padrão: o orçamento lê por `IPricingPolicy` e Parâmetros fica só leitura; os campos antigos ficam guardados, sem uso, e não são apagados.
5. **Exceções por categoria do Estoque** (`pricing.category_rules`), campo a campo (vazio = herda da política), exclusão lógica. A categoria do Estoque é a do item (todo perfil tem Estoque); a do Catálogo não existe na Fábrica.
6. **Migração da margem do Catálogo** feita pela aplicação na 1ª gravação da política (sem SQL entre schemas): par por **nome igual** da categoria do Estoque, convertido para o modo da política; sem par, a tela lista. Os campos do Catálogo ficam só leitura (422 na API) e continuam calculando o sugerido do produto até a CAT-08, que os aposenta; removê-los exige ADR.
7. **Próximas decisões já fixadas** (implementadas nas stories seguintes): base de custo padrão = custo médio (última compra e manual como opção); a tabela vence a ficha; tabela por cliente (grupo só com caso real) resolvida pelo `IPriceResolver` no `Catalog.Contracts` (promoção > cliente > canal/loja > padrão); a tarifa do canal entra como despesa % no motor; o preço mínimo (margem mínima ou valor fixo) bloqueia sem aprovação (`quotes.approve`, `sales.approve`, supervisor do PDV; Conecta e IA nunca confirmam abaixo dele); a tabela nunca muda sozinha quando o custo muda ("Preços a revisar").

## Consequências

- Uma fórmula só para orçamento, Catálogo e, depois, ficha, tabela derivada e marketplace.
- A Konebras recebe o módulo liberado, mas nada aparece no menu nem muda no orçamento até alguém configurar; a matriz de Grupos mostra a Precificação (para o Proprietário poder delegar).
- Mais uma leitura por chamada do `/me/permissions` nos tenants com `pricing` liberado (uma linha, indexada).
- Sem 2FA para gravar a política nesta fase: ela não libera venda abaixo de nada. A PRC-04 reavalia o 2FA para baixar a margem mínima, quando ela passar a bloquear.
