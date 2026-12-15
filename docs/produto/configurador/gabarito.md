# Configurador de produto: gabarito de testes (tenant piloto)

Parte do [plano do configurador](00-plano.md). Os resultados esperados ficam fora do repositório (seção 5).

## 1. O que é e para que serve

São 15 combinações de obra com a lista de materiais que a planilha do tenant piloto (`Konebras-configuracao-ERP.xlsx`, v4, aba "Regras por obra") entrega para cada uma. O configurador do piloto, depois de cadastrado, deve entregar **os mesmos itens e as mesmas quantidades**. É o critério técnico para aposentar a planilha.

- **Entrega 1:** cada combinação é conferida no "Simular" antes de liberar o configurador (história CFG-E1).
- **Entrega 2:** as combinações viram casos de teste gravados no configurador, e a liberação trava se alguma falhar (CFG-02c).

O gabarito é **dado do tenant piloto**. Ele não entra em código, seed nem teste automatizado do produto; os testes do produto usam um produto fictício.

## 2. Como foi calculado, e o limite disso

A planilha foi gerada sem os resultados gravados nas células (só as fórmulas). Os números abaixo saíram de um avaliador escrito para este fim, que lê as fórmulas da própria planilha e as calcula (`SE`, `ÍNDICE`, `CORRESP`, `PROCV`, `ARREDONDAR.PARA.CIMA` e as demais usadas), com a mesma precisão de 15 dígitos do Excel. A combinação G01 foi conferida à mão.

**Situação: não conferido no Excel.** Falta uma pessoa da área técnica abrir a planilha, digitar as entradas de pelo menos três combinações (sugestão: G03, G05 e G10) e confirmar que a lista bate (dúvida D-03). Falta também trocar ou acrescentar combinações de **obras reais** (dúvida D-02): as daqui foram escolhidas para cobrir as variações da planilha, não vieram de obras.

## 3. Regra de comparação

1. **Item:** o código tem de ser o mesmo.
2. **Quantidade:** igual com 4 casas decimais.
3. **Linha com quantidade zero** (polia de desvio; operador e barreira com porta semiautomática) **não entra** na lista do configurador. Na tabela ela aparece como 0.
4. **"Consultar", "Definir" e "Combinação não padrão"** correspondem, no configurador, a uma **pendência** na linha ("Consultar a Engenharia" ou "A definir"), e não a um item ou quantidade. O teste confere que a pendência existe na mesma linha.
5. A lista da planilha não traz perda. A perda (5% em cabos de aço, 10% em fiação) é atributo da linha da BOM e é conferida à parte, pela aba "Estruturas padrão" (dúvida D-04).

## 4. Entradas

|  | G01 | G02 | G03 | G04 | G05 | G06 | G07 | G08 | G09 | G10 | G11 | G12 | G13 | G14 | G15 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Paradas | 4 | 6 | 8 | 8 | 6 | 12 | 16 | 24 | 3 | 4 | 4 | 6 | 5 | 32 | 4 |
| Pé-direito (m) | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 2,8 | 3,5 | 3 | 2,8 | 3 | 3 | 3 |
| Passageiros | 8 | 8 | 10 | 13 | 10 | 8 | 12 | 13 | 4 | 16 | 18 | 8 | 6 | 10 | 8 |
| Poço (m) | 1,5 | 1,5 | 1,5 | 1,5 | 1,5 | 1,5 | 1 | 1,5 | 1,2 | 1,5 | 1,5 | 1,8 | 1,5 | 1,5 | 1,5 |
| Última altura (m) | 4 | 4 | 4 | 4 | 4 | 4 | 4 | 4,5 | 3,6 | 4 | 4 | 4,5 | 4 | 4,5 | 4 |
| Margem de variação | 10% | 10% | 10% | 10% | 10% | 10% | 10% | 10% | 10% | 10% | 10% | 15% | 10% | 10% | 10% |
| Tipo de máquina | Redutor | Redutor | Redutor | Redutor | Gearless | Gearless | Gearless | Gearless | Redutor | Redutor | Redutor | Gearless | Redutor | Gearless | Redutor |
| Tiragem informada | — | — | — | — | — | — | — | — | — | — | — | 1 | — | — | — |
| Velocidade informada (m/s) | — | — | — | — | — | — | — | — | — | — | — | 1,5 | — | — | — |
| Tipo de porta | Central | Central | Central | Central | Telescópica | Central | Central | Central | Semiautomática | Central | Central | Central | Telescópica | Central | Central |
| Vão livre (mm) | 800 | 800 | 900 | 1100 | 900 | 800 | 900 | 900 | 700 | 1100 | 1100 | 1100 | 700 | 900 | 700 |
| Porta de pavimento | Inox | Inox | Inox | Inox | Epóxi | Inox | Inox | Inox | Epóxi | Epóxi | Inox | Inox | Inox | Inox | Inox |
| Cabine | Inox | Inox | Inox | Inox | Inox | Inox | Inox | Inox | Aço carbono | Aço carbono | Inox | Inox | Inox | Inox | Inox |
| Uso | Passageiros | Passageiros | Passageiros | Passageiros | Passageiros | Passageiros | Passageiros | Passageiros | Passageiros | Carga | Passageiros | Passageiros | Passageiros | Passageiros | Passageiros |
| Guia informada | — | — | — | — | — | — | — | — | — | — | — | T114 | — | — | — |
| Peso da cabine informado (kg) | — | — | — | — | — | — | — | — | — | — | — | 800 | — | — | — |

- **G01: Obra-base: 4 paradas, 8 passageiros, redutor.** Faixa 2 a 4 paradas, 7,5 HP, porta central 800 inox, cabine inox, guia T89.
- **G02: Valores iniciais da planilha: 6 paradas, 8 passageiros, redutor.** Faixa 5 a 8 paradas (1,0 m/s), freio e amortecedor no limite de 1,0 m/s.
- **G03: 8 paradas, 10 passageiros, redutor.** Motor 10 HP, cabo 3/8", 5 cabos.
- **G04: 8 paradas, 13 passageiros, redutor.** Motor 15 HP, 6 cabos, polia 520.
- **G05: 6 paradas, 10 passageiros, gearless.** Gearless com tiragem 2:1 sugerida (até 8 paradas), porta telescópica 900, pavimento epóxi.
- **G06: 12 paradas, 8 passageiros, gearless.** Faixa 9 a 14 paradas (1,5 m/s), gearless com tiragem 1:1, freio progressivo e amortecedor hidráulico.
- **G07: 16 paradas, 12 passageiros, gearless, linha de guia de 50 m.** Faixa 15 a 22 paradas (2,0 m/s), 15 HP gearless; borda de arredondamento (linha de 50 m exata).
- **G08: 24 paradas, 13 passageiros, gearless.** Faixa 23 a 30 paradas (2,5 m/s), 20 HP sob consulta: células "definir" da tabela.
- **G09: 3 paradas, 4 passageiros, porta semiautomática.** Carga 300 kg (guia T70), semiautomática 700 sem operador nem barreira, cabine aço carbono, pavimento epóxi.
- **G10: Elevador de carga: 4 paradas, 16 passageiros (1.200 kg).** Uso Carga: operador mecânico, cabo 1/2", polia mínima 508 mm, guia mínima T114, 2 amortecedores sob a cabine.
- **G11: Elevador pesado de passageiros: 4 paradas, 18 passageiros (1.350 kg).** Carga acima de 1.250 kg com uso Passageiros: pesado pela carga, guia T127.
- **G12: Entradas opcionais informadas.** Velocidade, tiragem, guia, peso da cabine e margem digitados vencem a sugestão.
- **G13: Borda das faixas: 5 paradas, 6 passageiros (450 kg).** Primeira parada da faixa 5 a 8 e último quilo da guia T70; porta telescópica 700.
- **G14: Fora da linha: 32 paradas.** Acima de 30 paradas: velocidade, potência e motor em "Consultar".
- **G15: Combinação de porta fora da tabela: central com vão de 700 mm.** "Combinação não padrão" nas portas; o restante calcula.

## 5. Onde estão os resultados esperados

Os cálculos e a lista de materiais esperada de cada combinação (43 linhas por combinação) **não ficam neste repositório**, que está público: são dado técnico do tenant piloto (revisão, seção 9). Estão em `D:LEVAR-PARA-O-OUTRO-PC-Konebrasgabarito-configurador` (`gabarito-completo.md`, `gabarito.json` e os scripts que os geraram a partir da planilha). Quando o repositório voltar a privado, o PO decide se entram aqui.

## 6. O que o gabarito mostrou sobre a planilha

Pontos para a área técnica decidir antes do cadastro do configurador (registrados em `duvidas.md`):

1. **Modelo × calculadora (D-23).** A aba "Estruturas padrão" trata 10 passageiros em 4 paradas como "Elevador 10 HP" e 12 passageiros como "15 HP". Pela calculadora, com 0,5 m/s, essas obras pedem só 7,5 HP (G01 e a obra de 10 passageiros dão menos de 4 CV). O motor sobe com a velocidade, e não só com os passageiros: 10 HP aparece com 10 passageiros a 1,0 m/s (G03).
2. **Velocidade em "Consultar" (D-24).** Acima de 30 paradas (G14), máquina, quadro, polia e cabo ficam em "Consultar", mas o freio e o amortecedor saem como "instantâneo" e "mola", porque a fórmula cai no caso padrão. No configurador, a regra deve deixar os dois em "Consultar".
3. **Elevador pesado com motor pequeno (D-25).** Em G10 e G11 (1.200 e 1.350 kg a 0,5 m/s) a potência pede 7,5 HP, e a planilha mantém os 4 cabos do 7,5 HP trocando só a bitola para 1/2" e a polia para 520 mm. Confirmar se o número de cabos do elevador pesado é mesmo o do motor.
4. **20 e 25 HP (D-11).** Em G08, a polia sai "Definir" e a metragem de cabo e os tirantes saem "Consultar", porque a tabela técnica não tem número de cabos nem polia para esses motores.
5. **Porta fora da tabela.** Em G15 (central com vão de 700 mm), só as duas linhas de porta ficam pendentes; o restante calcula. É o comportamento esperado do configurador: pendência na linha, não erro geral.
