# SIG-00 — Spike: PDF (manifesto, selo e normalização) e cotação de provedores

| Campo | Valor |
|---|---|
| ID | SIG-00 |
| Tamanho | P |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | — |
| Bloqueia | SIG-02, SIG-05, SIG-21, SIG-24 |
| Ordem de execução | 1 de 29 (Entrega 1) |

## User story
Como **arquiteto**, quero **provar como juntar a página de assinaturas a um PDF externo, selar o arquivo final e recusar PDF perigoso, e ter os preços reais dos provedores**, para **as stories seguintes não dependerem de suposição.**

## Contexto e referências
- A geração continua no QuestPDF (ADR 0022 e 0045). Falta: anexar páginas a um PDF de fora, aplicar assinatura PAdES do arquivo e normalizar o PDF enviado.
- Só biblioteca de licença permissiva (regra do `CLAUDE.md`: nada de licença comercial; AGPL também fica fora). O `qpdf` já é usado para a marca de sandbox.
- O PDF externo é tratado no worker isolado da ADR 0043, sem rede.
- Os preços do benchmark (plano §3) divergem entre fontes: a cotação é parte desta story.

## Critérios de aceite
1. **Dado** um PDF externo de 1, 20 e 300 páginas, **quando** o protótipo junta a página de assinaturas, **então** as páginas originais ficam idênticas (comparação visual e de texto) e o resultado abre em três leitores (Acrobat, navegador e leitor do celular).
2. **Dado** o PDF final, **quando** o protótipo aplica o selo com um certificado de teste, **então** o leitor mostra a assinatura do arquivo como íntegra, e alterar um byte faz o leitor acusar alteração.
3. **Dado** PDFs de teste com JavaScript, ação automática, arquivo embutido, formulário e senha, **quando** passam pela normalização, **então** cada um é recusado ou achatado, com o motivo, e o relatório lista o que foi detectado.
4. **Dado** o resultado, **quando** o spike fecha, **então** existe um relatório em `docs/assinatura/spike-pdf.md` com a biblioteca escolhida, a licença, o tempo por documento, o consumo de memória no worker e o que ficou sem solução.
5. **Dado** os provedores do plano §3, **quando** o spike fecha, **então** existe `docs/assinatura/cotacao-provedores.md` com preço por documento e por autenticação, ambiente de teste, webhooks e suporte a ICP-Brasil, **lidos na fonte oficial ou em proposta**, com a data.
6. **Dado** o certificado do selo (pergunta P6), **quando** o spike fecha, **então** o relatório traz o custo e o passo a passo de um e-CNPJ da plataforma e onde a chave fica guardada.

## Permissões, eventos e tabelas
- Código só em `spikes/`, sem entrar no produto.
- Nenhuma migration, permissão ou tela.

## Telas e estados
Nenhuma.

## Plano de testes
- Os próprios roteiros do spike, com os PDFs de teste versionados em `spikes/`.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Se nenhuma biblioteca permissiva fizer o selo PAdES com qualidade, a alternativa é selar pelo provedor externo ou adiar o selo para a Entrega 3; o PO decide com o relatório em mãos.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
