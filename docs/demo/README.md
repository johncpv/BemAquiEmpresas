# Ambientes de demonstração — plano geral

Pedido do PO (John) de 14/12/2026. Este documento é o plano para o time. Os detalhes estão em:

| Documento | O que tem |
|---|---|
| [01-lacunas-por-ramo.md](01-lacunas-por-ramo.md) | DEMO-00: o que o sistema já tem × o piso do mercado, por ramo, e a resposta fiscal |
| [02-dados-por-ramo.md](02-dados-por-ramo.md) | A empresa fictícia, o cadastro, os 90 dias de movimento e os números-alvo de cada ramo |
| [03-roteiros-de-apresentacao.md](03-roteiros-de-apresentacao.md) | Um roteiro de 10 a 15 minutos por ramo (serve também de treinamento) |
| [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) | As decisões técnicas (**aceita** pelo PO em 15/12/2026) |
| [Backlog, frente DEMO](../05-backlog.md) | As stories DEMO-00 a DEMO-0z e a ordem |

## 1. Visão

Hoje só a indústria tem demonstração, e ela é montada à mão ([operação demo](../apresentacao/operacao-demo.md), 17 etapas). Para os outros cinco ramos não há dado nenhum.

A frente cria **12 ambientes sempre prontos**, dois por ramo, que servem para três coisas, nesta ordem:

1. **Validar:** o time usa o produto como o dono de uma lanchonete, de uma oficina ou de um mercado usaria, e vê o que funciona.
2. **Amadurecer:** cada acerto e cada lacuna são registrados por ramo e viram prioridade de backlog.
3. **Vender:** quando um ramo estiver pronto, a vitrine dele vira a apresentação comercial.

O centro de toda demonstração é o objetivo do produto: **visibilidade financeira**. Cada ramo tem 90 dias de história para que custo, margem e fluxo de caixa apareçam com número, e cada roteiro tem um "momento uau" financeiro.

## 2. Os 12 ambientes

Cada ambiente é um **tenant do SaaS** (VPS 2.25.82.127, um banco por tenant), com o perfil e o segmento da ADR 0046. Não há servidor novo.

- **Vitrine (`demo-<ramo>`):** volta ao estado inicial toda madrugada. É onde se apresenta. Pode mexer à vontade: amanhã está igual.
- **Laboratório (`lab-<ramo>`):** guarda os dados. É onde o time testa por vários dias, cadastra do jeito dele e registra lacunas.

| Ramo | Perfil / segmento | Vitrine | Laboratório | Empresa fictícia |
|---|---|---|---|---|
| Lanchonete | `retail` / `snack_bar` | `lanchonete.demo.bemaquiapp.com.br` | `lanchonete.lab.bemaquiapp.com.br` | Lanches Faz de Conta (DEMO) |
| Restaurante | `retail` / `restaurant` | `restaurante.demo.bemaquiapp.com.br` | `restaurante.lab.bemaquiapp.com.br` | Restaurante Sabor Inventado (DEMO) |
| Supermercado | `retail` / `supermarket` | `supermercado.demo.bemaquiapp.com.br` | `supermercado.lab.bemaquiapp.com.br` | Mercado Bairro Modelo (DEMO) |
| Oficina mecânica (serviço e balcão de peças) | `services` / `workshop` + `retail` / `counter` | `oficina.demo.bemaquiapp.com.br` | `oficina.lab.bemaquiapp.com.br` | Oficina Roda Fictícia (DEMO) |
| Loja (balcão, e-commerce e marketplaces) | `retail` / `counter` + `ecommerce` | `loja.demo.bemaquiapp.com.br` | `loja.lab.bemaquiapp.com.br` | Casa Exemplo Utilidades (DEMO) |
| Indústria sob encomenda | `factory` | `industria.demo.bemaquiapp.com.br` | `industria.lab.bemaquiapp.com.br` | Amostra Plataformas e Estruturas (DEMO) |

**Endereços.** O curinga `*.bemaquiapp.com.br` já aponta para a VPS (15/12/2026) e o nginx recusa todo subdomínio sem vhost e certificado próprios. Decisão do PO (D1, 15/12/2026): `<ramo>.demo.bemaquiapp.com.br` (vitrine) e `<ramo>.lab.bemaquiapp.com.br` (laboratório), com dois certificados curinga (DNS-01) e um vhost em regex, igual ao das empresas de teste (`*.sandbox`). Ramo novo não exige mexer no servidor. As chaves dos tenants continuam `demo-<ramo>`, `lab-<ramo>` e `modelo-<ramo>`.

**Parentesco com a empresa de teste.** O tipo "demonstração" estende a marca `is_sandbox` das empresas de teste dos parceiros (INT-12a) e reaproveita as travas dela. A diferença: a empresa de teste **simula** banco e nota; a demonstração usa os **ambientes de teste reais** dos provedores.

Todos os nomes são inventados e levam "(DEMO)". Nenhum cliente, fornecedor ou parceiro real aparece nos dados. **Nada de teste entra no tenant `konebras`.**

### Usuários por papel

Decisão do PO (15/12/2026), válida para a vitrine e o laboratório.

**Como entram:**
- A entrada é com usuário e senha, como em qualquer tenant. Não há rota anônima nova.
- A lista é a mesma em todos os ramos, com os mesmos e-mails em todos os tenants, no domínio `demo.bemaquiapp.com.br`.
- A **senha é uma só** para todos os usuários de todas as demonstrações. Ela nunca entra no repositório: o provisionamento a lê de um arquivo fora do git (ver [instalação](../operacao/ambientes-de-demonstracao.md#5-senha-comum)).
- Os usuários nascem ativos, já com a senha, sem convite e sem link.
- Na volta diária, a senha continua a mesma.

**E-mail:**
- A demonstração não envia e-mail nenhum (trava da DEMO-02).
- O domínio ganha um registro MX nulo (`MX 0 .`) na Cloudflare, para que nenhum servidor tente entregar mensagem nele.

**Grupos:** cada usuário entra no grupo do seu papel, com as permissões reais do grupo. Os grupos vêm do seed (as chaves estão entre parênteses). Os marcados com \* são criados pelo roteiro do ramo, pelo caso de uso de grupos.

| E-mail (`@demo.bemaquiapp.com.br`) | Indústria | Oficina | Loja | Supermercado | Restaurante | Lanchonete |
|---|---|---|---|---|---|---|
| `dono@` | Proprietário (`owner`) | Proprietário | Proprietário | Proprietário | Proprietário | Proprietário |
| `financeiro@` | Financeiro (`finance`) | Financeiro | Financeiro | Financeiro | Financeiro | Financeiro |
| `vendas@` | Comercial (`commercial`) | Comercial e Fiscal de caixa (`cash_supervisor`), supervisora do caixa | Gerente de loja (`store_manager`) | Gerente de loja, supervisor do caixa | Gerente de loja | Gerente de loja, supervisora do caixa |
| `compras@` | Compras\* | Compras\* | Compras\* | Compras\* | Compras\* | Compras\* |
| `estoque@` | Almoxarifado (`warehouse`) | Almoxarifado | Estoquista (`stock_clerk`) | Estoquista | Estoquista | Estoquista |
| `caixa@` | | Operador de caixa (`cashier`, DEMO-08b) | Operador de caixa (`cashier`) | Operador de caixa | Operador de caixa | Operador de caixa |
| `atendente@` | | | | | Atendimento\* | Atendimento\* |
| `mecanico@` | | Operadores (`operators`) e Mecânica\* | | | | |
| `producao@` | Supervisão de produção (`production_supervision`) | | | | | |

O roteiro de apresentação de cada ramo mostra a mesma operação vista por cada perfil. Exemplo, na loja: o caixa vende no PDV e fecha o caixa; o estoque vê a baixa do item; o financeiro vê a venda entrar no caixa e na conciliação; o dono vê a margem do dia no painel.

- Na **vitrine**, os usuários são compartilhados. Neles não se troca nem se recupera a senha, não se convida gente, não se ativa 2FA nem se mexe em grupo ou PIN. A senha errada também não bloqueia o usuário, só o limite por IP (senão um visitante tranca os outros).
- **PIN do caixa** (lanchonete, supermercado e balcão da oficina): operador 739204; supervisor (`vendas@`) 615283, código sem internet 274961. O Proprietário não usa PIN do caixa. Ver o [runbook](../operacao/ambientes-de-demonstracao.md#5a-pin-do-caixa-nas-demonstrações-de-varejo).
- No **laboratório**, valem os mesmos usuários e a mesma senha. Convidar mais gente fica para um PR seguinte da DEMO-02.
- O 2FA fica desligado nos tenants de demonstração, em todas as regras, inclusive por ação (ADR 0063 §4, story DEMO-01).

## 3. A volta diária ao estado inicial

Exemplo concreto, com a lanchonete:

```
modelo-lanchonete   (tenant sem endereço; ninguém entra)
│   90 dias de história gerados pelo roteiro de dados, pelos casos de uso
│
├──► demo-lanchonete   (vitrine)   recriada do modelo toda madrugada
└──► lab-lanchonete    (laboratório) criada do modelo uma vez; depois guarda os dados
```

Linha do tempo de um dia:

```
03:00  job "avançar o modelo"  (Hangfire, com tenantId do modelo-lanchonete)
       roda o roteiro de ONTEM no modelo: as vendas, o fechamento do caixa,
       as compras e os pagamentos de ontem. A história anda junto com o calendário.
03:20  job "restaurar a vitrine" (Hangfire, com tenantId do demo-lanchonete)
       suspende a vitrine → apaga o banco e os arquivos dela →
       recria o banco a partir do modelo → roda "a manhã de hoje"
       (caixa aberto, pedidos em aberto) → reativa e confere a fumaça
03:30  vitrine pronta: histórico até ontem, o dia de hoje começando
08:00  apresentação: o vendedor mexe, vende, cancela, paga
       ...
03:00  tudo de novo: o que foi feito ontem na vitrine some
```

- O modelo também é um tenant. Por isso as migrations do deploy passam por ele como por qualquer outro, e o modelo nunca fica com o banco velho.
- O roteiro de dados é **código versionado** e chama os **casos de uso** do sistema (vender, receber, pagar, fechar caixa). Nunca grava por SQL. Assim o dado de demonstração é o dado que o sistema produz de verdade, e um caso de uso quebrado aparece no roteiro antes de aparecer na frente do cliente.
- Mudou o roteiro (versão nova): o modelo é refeito do zero na madrugada seguinte.
- O laboratório só volta ao modelo quando o super admin pede ("Recarregar do modelo"), com confirmação.
- Se a restauração falhar, a vitrine fica suspensa com a mensagem "Ambiente de demonstração em preparo. Volte em alguns minutos." e sai alerta de plataforma. Não fica meia restaurada.

## 4. Travas de segurança

O tenant ganha no catálogo o tipo **"demonstração"**, definido na criação e imutável. Com ele:

| Efeito externo | No tenant de demonstração |
|---|---|
| Nota fiscal | Só **homologação** no EmissorFiscal (sem valor fiscal). Produção é recusada no código, não só na configuração |
| Banco Inter | Só **sandbox**. Credencial de produção é recusada |
| Mercado Livre | Só **usuário de teste** cadastrado pela Plataforma. Conta real é recusada na conexão |
| E-mail e WhatsApp | **Desviados**: não chegam ao destinatário. Ficam na "Caixa de demonstração" da tela e, se configurado, numa caixa interna do BemAqui |
| Webhooks da empresa, IA, consulta de CNPJ | Barrados ou com teto, como no ambiente de teste (INT-12a) |
| Tela | Faixa fixa **"Ambiente de demonstração"**, que não fecha; PDFs com marca d'água |
| 2FA | Desligado em todas as regras, inclusive por ação |

As travas reaproveitam a lista de saídas do ambiente de teste (`SandboxEffects`): o teste de arquitetura já falha quando alguém cria uma saída nova sem dizer como ela se comporta. A lista ganha a coluna "demonstração".

Riscos aceitos e tratados na ADR 0063: a vitrine roda na VPS de produção (cota de arquivos e de banco por tenant); a senha compartilhada pode vazar (sem dado real, volta diária, sem efeito externo).

## 5. Cronograma em fases

Estimativa em dias de desenvolvimento, com até três frentes em paralelo. As datas dependem do início; a ordem é o que importa.

```
Fase 0  Planejamento (este PR)                       DEMO-00            pronto para o PO
Fase 1  Fundação                         ~2 semanas  DEMO-01 → DEMO-02 → DEMO-03 ; DEMO-04 em paralelo
Fase 2  Primeiros ramos (os mais prontos) ~2 semanas DEMO-10 indústria ; DEMO-07 supermercado → DEMO-09 loja
Fase 3  Demais ramos                      ~2 semanas DEMO-05 lanchonete ; DEMO-08 oficina ; DEMO-06 restaurante
Fase 4  Fechamento                        ~1 semana  DEMO-0z: E2E da vitrine, apresentação ao time
Fase 5  Uso pelo time (contínuo)                     rodadas por ramo, lacunas priorizadas pelo PO
Fase 6  Apresentação comercial                       ramo a ramo, quando o PO liberar
```

A ordem dos ramos segue o que o sistema já entrega hoje (ver [lacunas](01-lacunas-por-ramo.md)): indústria e loja estão quase completas; restaurante é o mais distante do mercado e fica por último, para o ambiente dele nascer já com as lacunas à vista.

## 6. O que o time faz com os ambientes

### A rodada por ramo

1. **Sorteio do papel.** Cada pessoa pega um ramo e um papel (dono, caixa, mecânico) por uma semana.
2. **Roteiro primeiro.** Faz o roteiro de apresentação do ramo na vitrine, do começo ao fim, cronometrando.
3. **Dia de trabalho.** No laboratório, vive um dia do papel: abre o caixa, vende, recebe mercadoria, fecha o caixa, olha o resultado.
4. **Registro.** Tudo o que travou, faltou ou encantou vira uma linha no registro do ramo.
5. **Revisão semanal** de 30 minutos com o PO: o que entra no backlog e com que prioridade.

### Como registrar acerto e lacuna

Um arquivo por ramo em `docs/demo/registro/<ramo>.md` (criado na DEMO-0z), uma linha por achado:

| Campo | Exemplo |
|---|---|
| Data e quem | 20/01/2027, Thiago |
| Papel e tela | Caixa, PDV |
| Tipo | **Acerto**, **Lacuna**, **Erro** ou **Atrito** |
| O que houve | "Cliente pediu X-salada sem tomate e com bacon extra: só consegui pela observação, sem cobrar o bacon" |
| O mercado faz? | Sim (adicionais pagos: Saipos, Consumer) |
| Impacto na venda | Impede / Atrapalha / Detalhe |
| Story | CAT-05 (já existe) ou "candidata" |

- **Acerto** também se registra: é o que entra no roteiro de apresentação e no material comercial.
- **Erro** (o sistema fez errado) vira correção imediata, fora da fila de lacunas.
- **Lacuna** só vira story depois da revisão com o PO. Regra do PO: nunca propor menos que o piso do mercado.
- O que for decidido "não mostrar" entra na seção "o que evitar" do roteiro do ramo.

## 7. Perguntas ao PO

As perguntas com recomendação estão no fim da [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) (D1 a D10) e em cada story. Nenhuma trava o planejamento; as da DEMO-01 e da DEMO-02 precisam de resposta antes do código.
