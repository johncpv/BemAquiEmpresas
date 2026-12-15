---
titulo: Configurador de produto — Regras de material
rota: /app/configurador/modelos/$id
aba: regras-de-material
padrao: false
modulo: configurator
---

## Para que serve
Dizer qual é o **Produto** do configurador e quais materiais entram na obra: qual item, quanto e quando. Tudo em frases, sem escrever fórmula.

## Como usar
- Comece pelo **Produto deste configurador**: o item acabado que o memorial resulta. Pode ser um item fixo, um item conforme a condição, a escolha numa tabela ou uma fórmula livre.
- **Nova regra de material** tem três blocos: **Qual item**, **Quanto** e **Quando entra** ("Sempre" é o padrão). Também aceita grupo (para organizar a lista), unidade, **perda %** (ou uma constante técnica) e observação.
- Se o item muda conforme a regra, a unidade é obrigatória. A quantidade é convertida para a unidade de estoque do item.
- Use **Duplicar** para copiar uma regra parecida e as setas para ordenar. A ordem da tela é a ordem do memorial.
- O chip **Este item aparece em N regras** avisa quando o mesmo item está em mais de uma regra (com perdas diferentes, na liberação o aviso vira bloqueio).
- Um serviço não entra na lista de materiais, e o Produto precisa ser um item **Produto acabado** ativo.

## Regras prontas, uma a uma
- **Item fixo**: sempre o mesmo item do Estoque. Ex.: PAR-0001 - Parafuso.
- **Item conforme a condição**: um item ou outro, com até 3 condições e "senão". Ex.: Freio progressivo quando velocidade > 1; senão Freio instantâneo.
- **Escolher pela faixa**: lê numa tabela por faixa a linha do valor. Ex.: da tabela Motores, coluna Motor, pelo peso.
- **Escolher pela combinação**: lê numa tabela exata a linha da combinação de colunas. Ex.: da tabela Trilhos, por tipo de abertura e material.
- **Quantidade fixa**: sempre a mesma quantidade. Ex.: 4.
- **Uma por…**: multiplica uma pergunta ou cálculo por um número. Ex.: 2 por folha.
- **Conta simples**: soma, subtrai, multiplica ou divide até 3 valores. Ex.: (paradas − 1) × pé-direito.
- **Comprimento com folga**: uma medida com folga, multiplicada, com margem em %. Ex.: (largura + 0,2) × 2, com 10% de margem.
- **Peças por comprimento**: quantas peças inteiras cobrem um comprimento. Ex.: peças de 6 para cobrir a largura, em 2 linhas.
- **Área**: largura por altura, com quantidade e perda em %. Ex.: largura × altura, com 8% de perda.
- **Fixo mais proporcional**: um valor fixo mais um fator vezes uma medida. Ex.: 20 + 0,5 × peso.
- **O maior / o menor entre**: de 2 a 4 valores. Ex.: o maior entre a polia do motor e 508.
- **Valor conforme a condição**: um número, texto ou sim/não por até 3 condições. Ex.: 2 quando Acabamento é Premium e largura ≤ 8; senão 1.
- **Usar o informado ou o sugerido**: a resposta de uma pergunta opcional ou a sugestão. Ex.: a velocidade informada ou a sugerida pela tabela.
- **Quando entra**: a linha só entra quando até 3 condições são verdadeiras. Ex.: só quando Abertura é Automática.
- **Fórmula livre**: o texto digitado, para o que nenhum tipo cobre (veja "Fórmula livre").

## Perguntas frequentes
**Posso trocar uma regra pronta por fórmula livre?** Sim, com "Trocar para fórmula livre": o campo abre já com a fórmula gerada. Voltar para uma regra pronta não é automático.

**Por que a liberação pede um Produto e uma regra de material?** Sem o Produto e ao menos uma regra, o configurador não gera memorial.
