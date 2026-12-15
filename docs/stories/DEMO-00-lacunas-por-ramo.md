# DEMO-00 — Lacunas por ramo: o que já temos × o piso do mercado

| Campo | Valor |
|---|---|
| ID | DEMO-00 |
| Título | Para cada um dos seis ramos, comparar o que o sistema já faz com o que os concorrentes oferecem, classificar cada item como **já demonstra**, **demonstra com contorno** ou **lacuna**, com prioridade, e responder à pergunta fiscal do certificado |
| Tamanho | P |
| Entrega | Ambientes de demonstração — Fase 0 (planejamento) |
| Status | Ready for Review (escrita em 15/12/2026; aguarda a leitura do PO) |
| Requisitos | [Plano](../demo/README.md) · `CLAUDE.md` (regra do piso de mercado) |
| Dependências | Nenhuma |
| Bloqueia | DEMO-05 a DEMO-10 (o que cada roteiro mostra e esconde) |
| Repositórios | ERP (só documentação) |
| Ordem | 0 da frente DEMO |

## User story
Como **PO do BemAqui**, quero **saber, ramo a ramo, o que já dá para mostrar e o que falta em relação ao mercado**, para **decidir o que cada ambiente apresenta e quais lacunas entram no backlog primeiro**.

## Entrega
[docs/demo/01-lacunas-por-ramo.md](../demo/01-lacunas-por-ramo.md).

## Critérios de aceite
1. **Dado** os seis ramos, **quando** leio o documento, **então** cada um tem os concorrentes com planos e preços (com a fonte e a marca de "comparativo" quando não é a página oficial), o piso do mercado e a tabela de itens classificados, com prioridade A, B ou C e a story que já existe no backlog.
2. **Dado** a pergunta do PO sobre certificado único, **quando** leio a seção fiscal, **então** ela responde que não é possível, explica por quê (certificado do emitente, rejeição 213, credenciamento e CSC por empresa e por estado), mostra como os concorrentes vendem a emissão e o certificado, e trata o caso da oficina (NFS-e e NF-e), com fontes.
3. **Dado** as lacunas, **quando** leio o fim do documento, **então** há uma lista única de candidatas a story, com os ramos que cada uma atende, sem criar story nova.
4. **Dado** o que não pôde ser confirmado na pesquisa, **quando** leio, **então** está marcado como "a confirmar", e não como fato.

## Fora do escopo
- Criar ou priorizar as stories de lacuna: é decisão do PO na revisão.
- Preços e planos do BemAqui.

## Perguntas [PO]
- Qual o próximo ramo a atacar depois da NFC-e: food service (lanchonete e restaurante), oficina (OFI) ou canais (Shopee e Amazon)? **Recomendação: oficina (OFI-01 a 05)**, pela menor distância até o piso e pelo reaproveitamento em todo o perfil Serviços.
- O piso do supermercado tem itens não confirmados em fonte. **Recomendação: validar com um lojista real** antes de priorizar IMP-06 e CAT-04.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 1.0 | Levantamento escrito a partir do código, do backlog e de pesquisa na web. | Claude |
