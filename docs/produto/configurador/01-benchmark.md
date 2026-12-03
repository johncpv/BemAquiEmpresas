# Configurador de produto: benchmark (piso e melhor de mercado)

Parte do [plano do configurador](00-plano.md). Pesquisa de 02/12/2026.

**Como ler as fontes.** "(trecho)" marca a afirmação tirada do trecho devolvido pela busca, porque a página não abriu na leitura direta (as páginas de `learning.sap.com`, `centraldeatendimento.totvs.com` e `tdn.totvs.com` recusaram a leitura automática). As demais foram lidas na própria página. "Sem fonte" quer dizer que não foi encontrada documentação pública, e não que o produto não tem o recurso.

## 1. Por produto

### 1.1 SAP Variant Configuration (LO-VC e Advanced Variant Configuration)

| Recurso | Como faz | Fonte |
|---|---|---|
| Regras | Quatro tipos de dependência: precondição, condição de seleção, procedimento e restrição. Globais (reutilizáveis) ou locais | [help.sap.com, tipos de dependência](https://help.sap.com/saphelp_470/helpdata/en/92/58c228417011d189ec0000e81ddfac/content.htm) |
| Linguagem | Sintaxe própria, que não é ABAP; função ABAP só entra como "variant function" (trecho) | [learning.sap.com](https://learning.sap.com/learning-journeys/implementing-variant-configuration-in-sap-s-4hana-cloud-private-edition/explaining-the-paradigms-of-the-sap-configurator-and-introduction-to-the-syntax) |
| Restrição | Declarativa, numa rede ligada ao perfil de configuração; o autor não controla a ordem de execução | [help.sap.com, constraints](https://help.sap.com/saphelp_470/helpdata/en/92/58c2f8417011d189ec0000e81ddfac/content.htm) |
| Tabela técnica | Tabelas de variantes com as combinações válidas, usadas em condições, restrições e procedimentos (trecho) | [learning.sap.com](https://learning.sap.com/learning-journeys/implementing-variant-configuration-in-sap-s-4hana-cloud-private-edition/understanding-variant-tables-functions-and-pmevc) |
| Lista e roteiro "máximos" | Super BOM e super roteiro com todos os componentes e operações; a condição de seleção decide o que entra (trecho) | [help.sap.com](https://help.sap.com/doc/3365b6531de6b64ce10000000a174cb4/2.6/en-US/1a40b953495bb44ce10000000a174cb4.html) |
| Quantidade por fórmula | Procedimento altera a quantidade do item da BOM por característica de referência (trecho) | [help.sap.com](https://help.sap.com/saphelp_crm70/helpdata/en/92/58c3ae417011d189ec0000e81ddfac/content.htm) |
| Preço | Condições de preço por variante, ligadas a valor de característica (trecho) | [learning.sap.com](https://learning.sap.com/learning-journeys/implementing-variant-configuration-in-sap-s-4hana-cloud-private-edition/exploring-pricing-and-variant-configuration-in-sales) |
| Simulação e rastro | Ambiente de simulação do modelo com BOM explodida e roteiro; rastro (trace) que registra cada dependência processada e onde um valor mudou | [SAP Press](https://blog.sap-press.com/what-is-the-avc-simulation-environment-in-sap-s4hana) |
| Ajuste depois de configurar | BOM do pedido, que guarda as alterações manuais sobre a super BOM (trecho) | [help.sap.com](https://help.sap.com/saphelp_46c/helpdata/en/d1/2e410ca61711d2b423006094b9d648/content.htm) |
| Validade | Dependências e conteúdo de tabela de variantes mudam por data, com número de modificação (trecho) | [help.sap.com](https://help.sap.com/saphelp_46c/helpdata/en/6e/5f3275e24bd111950d0060b03c6b76/content.htm) |
| Motor novo | O AVC usa um resolvedor de restrições, que restringe as opções das outras características a cada escolha | [SAP Press](https://blog.sap-press.com/what-is-sap-avc-and-how-does-it-compare-to-lo-vc) |

### 1.2 TOTVS

| Linha | O que tem | Fonte |
|---|---|---|
| **Datasul** | Módulo Configurador de Produtos: modelo do item com opções de estrutura, operações, variáveis e fórmulas; escolha de componentes e quantidades por configuração; manutenção e **aprovação** da configuração; geração das ordens de produção com reservas e operações (trecho) | [Central TOTVS, fluxo do configurador](https://centraldeatendimento.totvs.com/hc/pt-br/articles/16778037470487-Manufatura-Linha-Datasul-MCF-Fluxo-b%C3%A1sico-do-m%C3%B3dulo-configurador-de-produtos) |
| **Datasul** | Item "Configurado" no pedido de venda; o preço sai do item pai (trecho) | [Central TOTVS, item configurado no pedido](https://centraldeatendimento.totvs.com/hc/pt-br/articles/360057619493-Cross-Segmentos-Linha-Datasul-MPD-Item-Composto-ou-Configurado-no-Pedido-de-Venda) |
| **Datasul** | Tela nova que numera a configuração e lista pendências (trecho) | [TDN](https://tdn.totvs.com/display/public/LDT/DT_Configurador_de_Produtos_HTML5) |
| **Protheus** | Grupos e itens opcionais na estrutura, com escolha no pedido de venda, e grade de produto. Não foi encontrado configurador paramétrico (trecho) | [TDN](https://tdn.totvs.com/x/PJSYF) |
| **RM** | Sem fonte | — |

Sem fonte no Datasul: regra de incompatibilidade, tabela técnica e teste do modelo.

### 1.3 Odoo

| Recurso | Como faz | Fonte |
|---|---|---|
| BOM por variante | Uma BOM serve várias variantes; "Apply on Variants" liga cada componente e cada operação às variantes | [Documentação Odoo 17](https://www.odoo.com/documentation/17.0/applications/inventory_and_mrp/manufacturing/advanced_configuration/product_variants.html) |
| Vendas | Ao incluir o produto na cotação, abre "Configure a product" com atributos e opcionais | mesma fonte |
| Quantidade por fórmula | A documentação oficial não descreve: só inclusão ou exclusão por variante | mesma fonte |
| Módulo da comunidade | OCA `product-configurator` (licença AGPL-3.0), com assistente também a partir da ordem de produção | [GitHub OCA](https://github.com/OCA/product-configurator) |

### 1.4 Microsoft Dynamics 365 Supply Chain

| Recurso | Como faz | Fonte |
|---|---|---|
| Modelo | Componentes com atributos, restrições (declarativas), cálculos, linhas de BOM e operações de roteiro | [Microsoft Learn, modelos](https://learn.microsoft.com/en-us/dynamics365/supply-chain/pim/product-configuration-models) |
| Restrição | Por expressão ou por tabela (matriz de combinações permitidas, ou linhas de uma tabela do ERP) | [Microsoft Learn, restrições](https://learn.microsoft.com/en-us/training/modules/set-up-configurable-products/expression-constraints) |
| Limite | Decimal não entra em restrição: só em cálculo | [Microsoft Learn, modelos](https://learn.microsoft.com/en-us/dynamics365/supply-chain/pim/product-configuration-models) |
| BOM e roteiro | Linha com condição de inclusão; quantidade fixa ou mapeada a um atributo calculado | [Microsoft Learn, construir o modelo](https://learn.microsoft.com/en-us/dynamics365/supply-chain/pim/build-product-configuration-model) |
| Teste | Valida expressão, tabela e o modelo inteiro; o teste simula a sessão e tenta gerar BOM e roteiro | mesma fonte |
| Versão | Precisa ser **aprovada e ativada** antes do uso | mesma fonte |
| Preço | Modelo de preço por atributo, com detalhamento anexado à linha | [Microsoft Learn, preço por atributo](https://learn.microsoft.com/en-us/dynamics365/supply-chain/pim/attribute-based-product-configurator) |

### 1.5 ERPs brasileiros de pequena e média empresa

| Produto | O que foi encontrado | Fonte |
|---|---|---|
| Omie | Estrutura fixa; itens incluídos ou excluídos direto na ordem de produção; grade com até 2 variações (trecho) | [Ajuda Omie](https://ajuda.omie.com.br/producao/criando-a-estrutura-dos-seus-produtos) |
| Senior (Venda+ com Mega) | "Produtos configurados": o vendedor escolhe componentes de um modelo; preço = base + componentes. Sem regra nem fórmula descrita | [Documentação Senior](https://documentacao.senior.com.br/venda-mais/manual-do-usuario/representante/produtos-configurados) |
| CIGAM | Módulo "Configurador de Produto" com "regras de engenharia" e "valor por expressão" (só os títulos foram vistos) | [Wiki CIGAM](https://www.cigam.com.br/wiki/index.php/FAQ_CP) |
| Nomus, Sankhya, Bling | Sem fonte | — |

Leitura: no que foi possível verificar, o padrão do ERP de PME é estrutura fixa com ajuste manual na ordem. Fórmula e regra aparecem no Datasul e no CIGAM, que atendem empresas maiores.

### 1.6 CPQ dedicado (o melhor de mercado)

| Produto | Diferencial | Fonte |
|---|---|---|
| Tacton | Motor por restrições: escolha em qualquer ordem e filtro das opções em tempo real; resolução de conflito com alternativas (alegações do fornecedor) | [Tacton](https://www.tacton.com/cpq-blog/constraint-based-vs-rules-based-configuration) |
| Tacton | Geração de modelo 3D e desenhos (trecho) | [Autodesk](https://www.autodesk.com/developer-network/certified-apps/tacton-design-automation) |
| Epicor CPQ | Regras visuais por blocos e automação de CAD (trecho, fornecedor); avaliações citam curva de aprendizado alta (trecho) | [KBMax](https://kbmax.com/solution/complex-configuration-for-manufacturing/) · [G2](https://g2.com/products/epicor-cpq/reviews) |

## 2. Checklist de paridade

Piso = o que SAP, Dynamics 365 e Datasul têm. Melhor = o que só SAP AVC, Dynamics 365 e os CPQ têm.

| Recurso | Mercado | Este plano | Onde |
|---|---|---|---|
| Parâmetros com tipo, faixa e opções | Piso | **Tem** | Perguntas (CFG-01b) |
| BOM condicional (linha entra ou não) | Piso | **Tem** | "Quando entra" (CFG-02a) |
| Quantidade por fórmula | Piso | **Tem** | Regra de material (CFG-02a) |
| Seleção de componente por regra | Piso | **Tem** | Item pela faixa, pela combinação ou conforme a condição (CFG-01c, CFG-02a) |
| Configuração no orçamento ou pedido | Piso | **Tem** | CFG-03b |
| Aprovação da configuração antes da produção | Piso (Datasul, D365) | **Tem** | Validação nominal do memorial de cálculo, com 2FA no ato (CFG-03a) |
| Ida para a ordem de produção | Piso | **Tem, com pessoa no meio** | BOM em rascunho, liberada como hoje (CFG-04a) |
| Ajuste manual depois de configurar | Piso (SAP, Datasul, Omie) | **Tem** | Ajuste com motivo (CFG-03a) |
| **Roteiro condicional e tempo por fórmula** | Piso (SAP, D365, Datasul) | **Não tinha: entra como CFG-06** | Ver seção 3 |
| Preço pela configuração | Piso | **Tem** | Custo da lista + política de preço (CFG-03b); especificação no PDF e no contrato (CFG-03d) |
| Regra de incompatibilidade | Piso (SAP, D365) | **Tem** | Verificação que bloqueia (CFG-02a) |
| Tabela técnica | Melhor | **Tem** | Tabelas exata e por faixa (CFG-01b) |
| Teste e simulação do modelo | Melhor | **Tem** | Simular, com cenários salvos e comparação com a lista esperada (CFG-02b, Entrega 1) |
| Versão aprovada antes do uso | Melhor | **Tem** | Revisão liberada, com 2FA no ato (CFG-01b) |
| Validade por data | Melhor (SAP) | **Parcial** | Por revisão, sem data de vigência futura |
| Rastro do resultado | Melhor (SAP AVC) | **Tem** | "Por quê?" por linha, para quem tem `configurator.view` (CFG-01a, 02b, 03a) |
| Casos de teste que travam a liberação | Não encontrado em nenhum | **Tem, na Entrega 2** | CFG-02c (na Entrega 1, os cenários do Simular conferem sem travar) |
| Restrições com propagação (resolvedor) | Melhor | **Fora, por decisão** | Ver seção 3 |
| Venda guiada, imagem, 3D, CAD automático | Melhor (CPQ) | **Fora, por decisão** | Ver seção 3 |

## 3. O que o benchmark mudou no plano

1. **Roteiro pela configuração (CFG-06, nova).** SAP, Dynamics 365 e Datasul variam o roteiro com a configuração. O plano inicial não tinha. Entra uma história: etapa do roteiro com "quando entra" e horas padrão por fórmula, aplicadas quando a OS nasce de item configurado. Para o piloto o roteiro é fixo, então a história fica na Entrega 2, mas fica no épico para o produto não nascer abaixo do piso.
2. **Resolvedor de restrições fica fora.** É o que separa SAP AVC, Dynamics 365 e Tacton do resto, e é o que mais custa: motor próprio de terceiros, limites (no Dynamics, decimal nem entra em restrição) e autor sem controle da ordem. O caso de uso deste produto é o inverso: poucas perguntas, muito cálculo com decimal e uma ordem natural de cálculo. A incompatibilidade é atendida por verificação que bloqueia e diz o que mudar.
3. **Venda guiada, imagem e CAD ficam fora.** São de CPQ dedicado e não aparecem em nenhum ERP pesquisado.
4. **Validade por data fica como revisão.** Só o SAP documenta vigência por data. A revisão liberada, guardada em cada configuração, cobre o rastro; vigência futura pode vir depois sem mudar o modelo de dados.

## 4. Linguagens de expressão para regras do usuário (base da ADR 0059)

| Opção | Modelo de segurança | Licença | Fonte |
|---|---|---|---|
| Google CEL | Não é Turing-completa, avalia em tempo linear, sem mutação. Em .NET: portes de terceiros, um deles sem atividade desde 09/2024 e outro que compila para árvore de expressão | Apache-2.0 | [cel-spec](https://github.com/cel-expr/cel-spec) · [Cel.NET](https://github.com/rayokota/cel.net) · [CelDotNet](https://www.nuget.org/packages/CelDotNet) |
| NCalc | Funções e parâmetros só os registrados pelo sistema. A documentação não declara isolamento nem limite de recurso. A pesquisa encontrou um registro de negação de serviço no fatorial (CVE-2026-55254, que seria corrigida na 6.1.1); **a conferir na fonte**, porque a revisão independente não conseguiu confirmá-lo | MIT | [ncalc](https://github.com/ncalc/ncalc) · [OSV](https://osv.dev/vulnerability/CVE-2026-55254) |
| DMN / FEEL | O motor .NET encontrado lê tabelas de decisão DMN, mas avalia com DynamicExpresso, não com FEEL | MIT | [Common.DMN.Engine](https://github.com/adamecr/Common.DMN.Engine) |
| DynamicExpresso | Subconjunto de C# **compilado** para delegate; só tipos registrados; nada sobre término ou tempo | MIT | [DynamicExpresso](https://github.com/dynamicexpresso/DynamicExpresso) |
| Jint | JavaScript completo; os limites são cooperativos e o próprio projeto diz que não é fronteira de segurança | BSD-2-Clause | [jint](https://github.com/sebastienros/jint) |
| HyperFormula | Motor de fórmulas de planilha em JavaScript, não .NET; GPLv3 ou licença comercial | GPL-3.0 / comercial | [licenciamento](https://hyperformula.handsontable.com/docs/guide/licensing.html) |
| Analisador próprio, gramática fechada | Sem acesso a tipo algum; termina sempre (sem laço nem recursão); limites sob nosso controle. Custo: manter e testar | — | Análise deste plano |

Riscos conhecidos da categoria:

- **Injeção de expressão** (entrada do usuário interpretada como expressão): [OWASP](https://owasp.org/www-community/vulnerabilities/Expression_Language_Injection) e [CWE-917](https://cwe.mitre.org/data/definitions/917.html).
- **Execução remota de código em avaliador .NET**: CVE-2023-32571, no System.Linq.Dynamic.Core, por permitir chamar métodos arbitrários ([NCC Group](https://www.nccgroup.com/research/dynamic-linq-injection-remote-code-execution-vulnerability-cve-2023-32571/)).
- **Negação de serviço por expressão cara**: o registro CVE-2026-55254 no NCalc (acima, a conferir). A decisão pelo motor próprio não depende dele.

## 5. Responsabilidade técnica (por que "sugestão a validar")

- **ART.** Todo contrato de execução de obra ou de prestação de serviço de Engenharia fica sujeito à Anotação de Responsabilidade Técnica, que define os responsáveis técnicos para os efeitos legais (Lei 6.496/1977, art. 1º e 2º): [planalto.gov.br](https://planalto.gov.br/ccivil_03/leis/l6496.htm).
- **Norma de elevadores vigente.** ABNT NBR 16858-1 (segurança para construção e instalação de elevadores de passageiros) e NBR 16858-2 (requisitos de projeto, de **cálculos** e de inspeções e ensaios de componentes): [parte 1](https://www.normas.com.br/visualizar/abnt-nbr-nm/12765/nbr16858-1-elevadores-requisitos-de-seguranca-para-construcao-e-instalacao-parte-1-elevadores-de-passageiros-e-elevadores-de-passageiros-e-cargas) · [parte 2](https://www.normas.com.br/visualizar/abnt-nbr-nm/12781/abnt-nbr16858-2-elevadores-requisitos-de-seguranca-para-construcao-e-instalacao-parte-2-requisitos-de-projeto-de-calculos-e-de-inspecoes-e-ensaios-de-componentes).
- **Norma antiga.** A NBR NM 207 foi cancelada e substituída: [normas.com.br](https://www.normas.com.br/visualizar/abnt-nbr-nm/11243/). As datas de exigência da família 16858 divergem entre as fontes e devem ser confirmadas na ABNT pela área técnica.
- **Guias.** A ISO 7465:2007, que a planilha do piloto cita, consta como **retirada** no site da ISO: [iso.org](https://www.iso.org/standard/43008.html). A área técnica precisa confirmar qual referência vale hoje (dúvida D-19).
- **Conclusão para o produto.** A lei põe a responsabilidade no profissional da ART, e a norma rege os cálculos. O sistema não pode se apresentar como autor do dimensionamento: entrega sugestão, exige validação nominal e registra quem validou. Datasul e Dynamics 365 também exigem aprovação da configuração ou da versão antes do uso.

Isto é contexto para o desenho do produto, não parecer jurídico. O texto do aviso e o que vai em documento entregue ao cliente são do tenant (dúvida D-14).

## 6. O que ficou sem fonte

Conteúdo completo dos artigos do Datasul e das páginas de treinamento da SAP (só trechos); limites formais da linguagem de dependências da SAP; regras do módulo da comunidade Odoo; Nomus, Sankhya e Bling; rastro e ajuste manual no Dynamics 365. Nada disso muda o checklist de paridade, mas vale conferir com alguém que use esses sistemas antes de usar o benchmark em material de venda.
