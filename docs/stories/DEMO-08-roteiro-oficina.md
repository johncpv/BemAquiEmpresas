# DEMO-08 — Roteiro de dados: oficina mecânica (Oficina Roda Fictícia)

| Campo | Valor |
|---|---|
| ID | DEMO-08 |
| Título | Roteiro `services`/`workshop`: 30 serviços, 220 peças, 420 orçamentos com peças e mão de obra, projetos de serviço com etapas e checklist, compra de peça sob demanda, NFS-e e NF-e em homologação, frota com boleto vencido e retorno em garantia |
| Tamanho | M |
| Entrega | Ambientes de demonstração — roteiros de dados por ramo |
| Status | Draft (escrita em 15/12/2026) |
| Requisitos | [Dados por ramo](../demo/02-dados-por-ramo.md) §4 e regras gerais · [roteiro de apresentação](../demo/03-roteiros-de-apresentacao.md) §4 · [lacunas](../demo/01-lacunas-por-ramo.md) §4 · [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §5 |
| Dependências | DEMO-03 (motor) e DEMO-04 (tenants) · resposta D4 (emitente de teste e NFS-e) |
| Bloqueia | DEMO-0z |
| Repositórios | ERP |
| Ordem | 9 da frente DEMO (Fase 3) |

## User story
Como **quem apresenta o BemAqui para oficina mecânica**, quero **uma empresa de exemplo com 90 dias de história coerente e um problema financeiro escondido nos números**, para **mostrar em 15 minutos o que o dono não enxerga hoje**.

## Contexto
- Perfil `services` com o pacote de modelos de etapas; o segmento `workshop` não tem pacote próprio.
- Não existem OS de oficina, cadastro de veículo, histórico por placa, checklist com fotos nem agenda (frente OFI). **Contorno:** placa e modelo no título do orçamento e do projeto ("ABC1D23 — Hatch 1.0 2019"); execução pelo projeto de serviço com o modelo de etapas "Revisão".
- Existem: orçamento com itens e PDF por e-mail, funil comercial, projeto de serviço com etapas e checklist, compras, estoque, NF-e e NFS-e pelo EmissorFiscal, boleto do Inter, régua de cobrança, custo orçado × real do projeto.
- Lançamento de horas (EXE-04) não existe: a mão de obra entra pelo preço do serviço, sem apontamento.

## Critérios de aceite

### Cadastro
1. **Dado** o modelo vazio, **quando** `SeedAsync` roda, **então** existem 30 serviços, 220 peças com garantia padrão e custo, 180 clientes pessoa e 4 frotas, 9 fornecedores, 3 modelos de etapas (Revisão, Reparo, Troca rápida), 6 funcionários e os 4 usuários por papel; as placas seguem o formato de placa sem corresponder a veículo real (geradas e marcadas como fictícias) e os modelos são genéricos, sem marca (teste: integração de contagem; teste de nomes).

### Movimento
2. **Dado** um dia útil, **quando** `RunDayAsync` roda, **então** cria cerca de 6 orçamentos com peças e serviços, aprova, recusa ou deixa em aberto conforme a taxa (78%, 14%, 8%), e cada aprovado vira projeto de serviço com as etapas do modelo (teste: integração).
3. **Dado** os projetos em andamento, **quando** os dias passam, **então** as etapas avançam com o checklist marcado, 35% dos serviços geram pedido de compra de peça com recebimento, e o projeto conclui com o recebimento em Pix ou cartão; frotas recebem boleto mensal (teste: integração de um projeto ponta a ponta).
4. **[Fiscal]** **Dado** os serviços concluídos, **quando** o roteiro fatura, **então** 20 atendimentos do período têm NFS-e do serviço e NF-e das peças **em homologação**, pelo emitente de teste e na série da empresa; os demais ficam com recebimento sem nota; fora da homologação nada é emitido (teste: integração com o emissor simulado; conferência manual de uma nota em homologação, registrada no PR).
5. **Dado** os 90 dias, **quando** terminam, **então** há 420 orçamentos, cerca de 310 projetos concluídos, 12 em andamento (3 parados aguardando peça), 2 retornos em garantia com custo de peça e sem receita, e uma frota com R$ 7.200 vencidos há 20 dias com a régua rodando (teste: carga).

### Números-alvo e momento uau
6. **[Dinheiro]** **Dado** o mês fechado anterior, **quando** confiro, **então**: faturamento R$ 96.000 (peças 55%, mão de obra 45%), ticket R$ 685, margem das peças 32%, resultado R$ 13.400, garantia R$ 1.180, em ±5% (teste: carga).
7. **Dado** o serviço de embreagem do roteiro, **quando** abro o custo do projeto, **então** o real está acima do orçado pela peça comprada mais cara (teste: integração).
8. **Dado** `OpenTodayAsync`, **quando** a vitrine abre, **então** há 8 orçamentos sem resposta há mais de 5 dias e os 3 serviços parados por peça (teste: integração).

### Regras de todo roteiro
- **Dado** o roteiro, **quando** o teste de arquitetura e o de nomes rodam, **então** ele só chama casos de uso, nenhum nome bate com a lista proibida, e-mails terminam em `.example` e documentos são da lista de teste (teste: os da DEMO-03, sem teste novo).
- **Dado** o roteiro rodado duas vezes, **quando** comparo, **então** os totais são iguais (teste: o de determinismo da DEMO-03, com este roteiro num período de 7 dias).
- **Dado** uma lacuna do ramo, **quando** o roteiro é escrito, **então** ele **não** simula a funcionalidade que não existe; o contorno usado é o descrito em [lacunas](../demo/01-lacunas-por-ramo.md).
- **Dado** os usuários por papel, **quando** cada um faz login na vitrine, **então** vê só o que o grupo permite; grupo que não vem do pacote do perfil é criado pelo roteiro, pelo caso de uso de grupos (teste: integração de um login por papel).
- **Dado** o roteiro de apresentação do ramo, **quando** alguém do time o executa na vitrine com cronômetro, **então** cada passo abre a tela e mostra o dado descrito, dentro do tempo; o que divergir é corrigido no roteiro de dados ou no de apresentação, no mesmo PR.

## Permissões
Nenhuma ação nova no catálogo. O roteiro cria usuários e grupos pelos casos de uso do Identity; só roda em empresa de demonstração e só pelo motor (super admin ou job).

## Plano de testes
- **Integração (Testcontainers), com 7 dias de roteiro:** cadastros criados; um dia gera as contagens esperadas; números-alvo proporcionais dentro da tolerância; login por papel.
- **Carga (`[Trait(LoadTest.Trait, LoadTest.Value)]`, só na rodada completa):** os 90 dias inteiros, com o tempo registrado e os números-alvo do mês fechado em ±5%.
- Sem E2E aqui: o E2E da vitrine é da DEMO-0z.

## Fora do escopo
- Implementar qualquer lacuna do ramo. Material comercial (slides, vídeo).

## Perguntas [PO]
- **D4** NFS-e em homologação depende do município do emitente de teste. **Recomendação:** emitir só onde o emissor atende hoje; se não atender, mostrar a NFS-e pelo emissor simulado com o aviso.
- A frente OFI muda este roteiro inteiro. **Recomendação:** fazer agora no contorno, pequeno, e refazer quando a OFI-01 sair.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da especificação de dados e do roteiro de apresentação. | Claude |
