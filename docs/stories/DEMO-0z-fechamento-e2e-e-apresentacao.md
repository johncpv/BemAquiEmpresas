# DEMO-0z — Fechamento: E2E da vitrine, roteiros cronometrados e apresentação ao time

| Campo | Valor |
|---|---|
| ID | DEMO-0z |
| Título | Fechamento da frente: as stories conferidas, um E2E por fluxo principal (volta diária, travas e um por ramo), a rodada completa do CI verde, os seis roteiros de apresentação executados com cronômetro, o registro de acertos e lacunas criado e a apresentação do plano e dos ambientes ao time |
| Tamanho | M |
| Entrega | Ambientes de demonstração — Fase 4 (fechamento) |
| Status | Draft (escrita em 15/12/2026) |
| Requisitos | [Plano](../demo/README.md) §6 · [roteiros de apresentação](../demo/03-roteiros-de-apresentacao.md) · `CLAUDE.md` (E2E por feature) · MKT-06z (padrão de fechamento) |
| Dependências | DEMO-01 a DEMO-10 |
| Bloqueia | Uso dos ambientes pelo time; qualquer uso comercial da vitrine |
| Repositórios | ERP |
| Ordem | 11 da frente DEMO (última) |

> **Regra do repositório.** E2E é por feature: este é o único lugar da frente que escreve e roda Playwright. A rodada completa do CI (`workflow_dispatch`: E2E e carga) precisa estar verde antes do deploy.

## User story
Como **PO do BemAqui**, quero **a frente de demonstração provada de ponta a ponta e entregue ao time com o processo de uso**, para **que os ambientes comecem a render acertos e lacunas na semana seguinte**.

## Critérios de aceite
1. **Dado** as stories DEMO-00 a DEMO-10, **quando** o fechamento começa, **então** cada uma está concluída no backlog, com o Change Log em dia e as perguntas D1 a D10 respondidas ou com a premissa registrada (teste: revisão).
2. **Dado** os fluxos principais, **quando** o E2E roda, **então** há um spec por fluxo em `src/Web/e2e/demo-*.spec.ts`: (a) a faixa "Ambiente de demonstração" no login e no app, e a Caixa de demonstração recebendo um orçamento enviado por e-mail; (b) vitrine travada (trocar senha e convidar recusados) e laboratório liberado; (c) login do dono sem pedido de 2FA e uma ação que pede código em empresa real seguindo sem código; (d) a volta diária: criar uma venda, restaurar a vitrine e conferir que sumiu; (e) um spec curto por ramo com o passo do "momento uau" do roteiro (a tela abre e mostra o número-alvo), usando um roteiro de dados reduzido (teste: Playwright na rodada completa).
3. **Dado** a rodada completa do CI, **quando** é disparada, **então** E2E e carga ficam verdes, incluindo os 90 dias de cada ramo e a janela da madrugada (teste: rodada completa).
4. **Dado** os seis roteiros de apresentação, **quando** uma pessoa do time que **não** escreveu o roteiro o executa na vitrine em produção, **então** termina entre 10 e 15 minutos, cada passo abre a tela descrita com o dado descrito, e as correções entram em [03-roteiros-de-apresentacao.md](../demo/03-roteiros-de-apresentacao.md) no mesmo PR (teste: tabela de execução com data, quem e tempo, no PR).
5. **Dado** três madrugadas seguidas em produção, **quando** confiro a Plataforma → Demonstração, **então** os seis modelos avançaram e as seis vitrines foram restauradas dentro da janela, sem alerta; disco e memória da VPS conferidos e anotados (teste: registro no PR).
6. **Dado** o processo do plano §6, **quando** o fechamento termina, **então** existem `docs/demo/registro/<ramo>.md` para os seis ramos, com o cabeçalho da tabela e os achados já levantados na execução dos roteiros; e a lista de candidatas de [lacunas](../demo/01-lacunas-por-ramo.md) §8 está atualizada com o que apareceu (teste: revisão).
7. **Dado** a ajuda, **quando** a frente fecha, **então** as telas novas (Caixa de demonstração, Plataforma → Demonstração, Segurança do tenant) têm ajuda completa com exemplo concreto em árvore e linha do tempo, e o teste de cobertura passa (teste: cobertura de ajuda).
8. **Dado** a apresentação ao time, **quando** acontece, **então** cobre o plano, um roteiro ao vivo (indústria), o processo de registro e o sorteio de ramos e papéis da primeira rodada; a data e os presentes ficam no Change Log (teste: registro).
9. **Dado** o fim do trabalho, **quando** o PR é mergeado, **então** o PO é avisado de que os ambientes estão no ar (teste: registro).

## Permissões
Nenhuma nova.

## Fora do escopo
- Uso comercial da vitrine com cliente: começa ramo a ramo, por decisão do PO, depois da primeira rodada do time.
- Vídeos, slides e material de marketing.

## Riscos
- **Roteiro de apresentação descolar do produto** a cada deploy: os specs por ramo (CA 2e) quebram quando a tela do momento uau muda.
- **Ninguém usar os ambientes:** a rodada por ramo com sorteio e a revisão semanal de 30 minutos com o PO são o remédio; sem dono, o registro morre.

## Perguntas [PO]
- Quem é o dono do processo de registro (convoca a revisão semanal e mantém os arquivos)? **Recomendação:** uma pessoa do time, fixa, que não seja quem desenvolve.
- Depois do fechamento, qual ramo vira vitrine comercial primeiro? **Recomendação: indústria**, depois loja.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita no padrão da MKT-06z. | Claude |
