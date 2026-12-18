# ITG-06 — Baixar roteiro em PDF (P)

- Situação: implementada (18/12/2026), aguardando revisão, merge e deploy.
- Decisões provisórias do PO (registradas no pedido da story):
  1. "Sem login a quem recebe" quer dizer que o arquivo é baixado e repassado. **Não há link público nem rota anônima.** Para baixar, o usuário precisa poder
     ver o cartão: a mesma leitura e a mesma camada 2 da Central.
  2. O PDF traz os passos do catálogo com o texto da ajuda já resolvido pelo `BusinessVocabulary`; Marque/Não marque e o prazo, quando houver; a situação de
     hoje de cada passo, com a data anotada; a data e a hora em America/Sao_Paulo; o nome da empresa. **Nunca** traz segredo, client id, chave, certificado,
     nome de quem autorizou, telefone ou e-mail.
  3. Um PDF por checklist: Inter **por conta** (com o apelido da conta, como a tela mostra; a tela não mostra número de conta), fiscal, Conecta e WhatsApp.

## História
Como Proprietário, quero baixar o roteiro de uma integração em PDF, para mandar ao gerente do banco, à contadora ou ao financeiro o que falta fazer e o que
marcar, sem dar acesso ao sistema.

## Critérios de aceite
1. "Baixar roteiro" em cada checklist gera um PDF (QuestPDF) com os passos, o que marcar e o que não marcar, a situação de hoje e a data. Sem nenhum segredo.
2. O arquivo serve sem login a quem o recebe, porque é um arquivo: o gerente do banco, a contadora, o financeiro.

## Como ficou
- **Endpoint:** `GET /api/v1/settings/integrations/{key}/roadmap-pdf?subjectId=` (`DownloadIntegrationRoadmapPdf`), módulo `settings` e `settings.view` (a
  mesma leitura da Central), rate limit próprio `integration-roadmap-pdf` (10 por minuto por usuário e tenant: cada geração calcula a Central e roda o QuestPDF).
  Resposta `application/pdf` com `Content-Disposition: attachment` e os cabeçalhos de download do repo (`AttachmentEndpoints.ApplyDownloadHeaders`:
  `private, no-store`, `nosniff`, CSP `sandbox`). Nome do arquivo sanitizado: `roteiro-<chave>[-<apelido da conta>]-<aaaa-mm-dd>.pdf`, só `a-z`, `0-9` e
  hífen (acento tirado, 40 caracteres no máximo para o apelido).
- **Mesmo retrato da Central (segurança):** `IntegrationRoadmapService` (BuildingBlocks, `Integration/Overview/IntegrationRoadmap.cs`) chama
  `IIntegrationOverviewService.ForUserAsync` de quem baixa e usa o cartão de lá. Valem, portanto, as três camadas por cartão da ITG-02 (módulo dono liberado,
  habilitado em grupo do usuário, leitura do cartão) e o filtro por usuário depois do cache por tenant (nenhum dado de usuário no cache por tenant; o PDF não é
  guardado). Sem o cartão: 404 `not_found` ("Roteiro não encontrado."). Cartão com cadeado: 403 `module_not_released`. Fonte com falha: 503.
- **Chaves aceitas:** `inter`, `fiscal`, `conecta`, `whatsapp` (`IntegrationRoadmapRules.Keys`); outra chave, 404.
- **Inter por conta (IDOR):** o `subjectId` precisa ser uma linha do cartão (`IntegrationItem.SubjectId`), que só tem conta 077 **ativa** do próprio tenant.
  Conta de outro banco, de outro tenant ou inexistente: 404. Sem `subjectId`: com uma conta, a do cartão; sem conta, o checklist "sem conta"; com mais de uma,
  422 `bank_account_required` (o roteiro é por conta). `subjectId` em outra integração: 404.
- **Conteúdo (`IntegrationRoadmapModel`, decisão 2):**
  - faixa de dados: integração, conta (apelido), situação de hoje (o chip), "Situação em dd/mm/aaaa hh:mm (horário de Brasília)"; o próximo passo do cartão
    (ou da conta); "Empresa de teste: a situação é simulada." na empresa de teste (o renderer já põe a marca d'água);
  - **Passos** numerados com o texto da seção "Passos na Central" da ajuda, com os termos do perfil (`BusinessVocabulary.Apply` sobre o vocabulário do tenant,
    como o `HelpAccess`), e a situação: "Feito em 02/12/2026" (data anotada), "Feito", "A fazer", "A fazer (fora do sistema)", "Fora do sistema" ou "Não se
    aplica"; embaixo, quem faz, quantos itens faltam, a situação dita pela fonte (`Note`) e o prazo do banco ("pedido há N dias úteis; o banco informa até 30");
  - **Marque** e **Não marque**: seções da ajuda cujo título começa com "Marque"/"Não marque" (hoje só o Inter);
  - **Texto pronto para cobrar o banco**, com a data do pedido preenchida, só quando o prazo já pede a cobrança (15 dias úteis, ITG-03);
  - **Funcionando**: as datas da conta (validade do certificado, último aviso, última conferência), as mesmas da tela;
  - rodapé fixo: "Este roteiro não traz chave, senha, client id, certificado nem dado de contato."
- **Empresa no cabeçalho, sem contato e sem quem baixou:** o frame padrão (ADR 0045 §1) traz razão social e CNPJ. `IntegrationRoadmapRules.SafeFrame` tira o
  telefone e o e-mail da empresa e troca o "Emitido por {usuário}" por "Emitido por Central de integrações do BemAqui": o arquivo é repassado, e o nome de quem
  baixou não precisa ir junto (decisão 2: nenhum nome de pessoa, telefone ou e-mail). A data e a hora da geração continuam no rodapé.
- **Tela:** `RoadmapDownload` no fim de cada checklist do expansor **Passos** (no Inter, um por conta em **Ver contas** e no do cartão quando há uma conta só).
  Aparece para quem vê o cartão (decisão 1), não só para quem edita. Estados: **Baixar roteiro**, "Gerando o roteiro…" (desabilitado, `aria-busy`) e o
  erro na linha com o que fazer. Botão de 44 px, só tokens de cor. Cliente pelo Orval (`getDownloadIntegrationRoadmapPdfUrl`) e `apiDownload`.
- **Ajuda:** `configuracoes-integracoes.md` (o que o PDF traz e não traz, e a pergunta "posso mandar ao gerente?"), e a seção "Checklist na Central" do Inter,
  do Emissor fiscal, do Conecta e do WhatsApp.
- **Sem migration** e sem permissão nova (o `ModuleCatalog` não muda: a leitura é `settings.view`).

## Lacunas
- **Vocabulário:** o mecanismo existe no backend (`BusinessVocabulary.Apply` e o vocabulário no `ResolvedTenant`); as seções de passos de hoje não têm marca de
  termo, então nada muda no PDF até a ajuda ganhar uma.
- **"Nome de quem autorizou" no Conecta:** a fonte do Conecta já não põe quem autorizou nem a conta do Conecta em nenhum campo do cartão (ITG-05); o PDF só usa
  os campos do cartão. O teste de integração confere client id, titular do certificado e o nome de quem baixou; o do Conecta é coberto pelo modelo (o módulo
  `conecta` fica oculto no tenant de teste padrão).
- **Retrato de até 30 s:** o PDF usa a Central, que tem cache de 30 s por tenant; uma mudança feita há menos de 30 s em outra instância pode não aparecer.
- **E2E:** fica para a ITG-99, como no backlog.

## Testes
- Unidade (`BuildingBlocks.Tests/IntegrationRoadmapTests`): texto dos passos da ajuda com o termo do perfil e o código no lugar sem a ajuda; situação com a data
  anotada e os detalhes (quem faz, faltam, nota, prazo); Marque/Não marque e o texto de cobrança só com o prazo pedindo; linha da conta do Inter com a data de
  São Paulo; nome do arquivo sanitizado; PDF renderizado sem o telefone e o e-mail da empresa e sem o nome de quem baixou, com a data e a hora de São Paulo.
- Integração (`Settings.IntegrationRoadmapTests`, Testcontainers): Inter por conta, Inter sem `subjectId` e fiscal com 200, `application/pdf`, attachment com
  nome sanitizado e `no-store`, e o texto extraído (PdfPig) sem client id, titular do certificado, e-mail e nome de quem baixou; `settings.view` sem o
  Financeiro em grupo (404), sem a leitura das Configurações (403) e chave sem checklist (404); conta de outro banco, de outro tenant e inexistente (404) e
  `subjectId` no fiscal (404).
- Front (Vitest, `roadmap-download.test.tsx`): só os checklists têm o botão; baixa com a URL da conta e o estado de carregando; sem conta, sem `subjectId`;
  erro com a mensagem.

## Revisão de segurança (PR #515)
- **M1 (corrigido): motivo livre da recusa ou da suspensão no PDF.** O motivo (`release.Reason`, até 300 caracteres, escrito por quem analisa na
  plataforma) entrava no `Detail` da conta do Inter, no `NextStep` do fiscal e na `Note` do passo `release` do fiscal, e o PDF lia esses campos; o motivo pode
  trazer nome, telefone ou e-mail (decisão 2). Agora o contrato da Central tem o texto do arquivo separado: `IntegrationItem.FileDetail`,
  `IntegrationStatus/IntegrationCard.FileNextStep` e `IntegrationStepState.FileNote` (`[JsonIgnore]`: ficam fora do JSON e do OpenAPI; o cache da Central é
  em memória, então chegam ao PDF). As fontes do Inter e do fiscal preenchem com os textos fixos de `IntegrationFileText` ("Recusada pelo BemAqui: veja o
  motivo na Central." e "Suspensa pelo BemAqui: veja o motivo na Central."), e o PDF usa o `File*` quando existe. A Central continua mostrando o motivo.
  Sem regex nem filtro de texto: o motivo simplesmente não chega ao arquivo.
- **B1 (sem mudar o código):** o apelido da conta do Inter vai no PDF e no nome do arquivo (decisão 3, como a tela). A ajuda da Central avisa isso e sugere
  trocar o apelido antes de baixar se ele tiver algo que não deve sair da empresa.
- **B2 (testes):** integração com o perfil da empresa com telefone e e-mail e a liberação recusada com motivo que tem telefone e e-mail: o texto extraído
  (PdfPig) não tem nenhum dos quatro, tem o texto fixo, e o `Author` e o `Title` do PDF não trazem quem baixou. Unidade do cartão do Conecta com a conexão
  `Active` com `GrantorName` e `AccountLabel`: nenhum dos dois em Label, NextStep, Summary, passos (código, quem faz, nota) nem itens.
- **B3 (corrigido):** o botão usa o nome do `Content-Disposition` da resposta (com o apelido da conta, sanitizado no servidor); sem o cabeçalho, o nome
  montado na tela. `apiDownload(url, nome, { serverFileName: true })` e `dispositionFileName` (`filename*` antes de `filename`), com Vitest.
- **B4 (corrigido):** o endpoint declara `ProducesProblem` para 403, 404, 422, 429 e 503; o `openapi.json` e o cliente do Orval vêm do workflow `openapi.yml`.
- Testes: `IntegrationStatusRulesTests.Motivo_livre_da_liberacao_fica_na_tela_e_o_arquivo_usa_o_texto_fixo`,
  `ConectaChecklistRulesTests.Conecta_ativo_nao_leva_quem_autorizou_nem_a_conta_a_nenhum_texto_do_cartao`,
  `IntegrationRoadmapTests.Motivo_livre_da_recusa_e_contato_da_empresa_nao_vao_ao_PDF`, `http.test.ts` e `roadmap-download.test.tsx`.
