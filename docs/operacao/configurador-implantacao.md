# Runbook: implantação do Configurador de produto num tenant (CFG-E1)

Roteiro genérico para ligar o módulo `configurator` em **qualquer tenant**, da Entrega 1 (ADR 0059). Quem executa é o **terminal de deploy**, com a **área técnica do tenant** revisando pela tela. O roteiro não traz dado de nenhum cliente: o arquivo do configurador do tenant e o gabarito dele são montados **fora do repositório** (que é público) e ficam guardados com o próprio tenant.

Cada passo diz **quem faz**, **como conferir** e **como desfazer**. Não pule a ordem: um passo só começa com o anterior conferido.

| Sigla | Quem |
|---|---|
| Deploy | terminal de deploy (acesso à VPS e à tela da plataforma) |
| Admin | quem administra usuários e grupos do tenant |
| Técnica | área técnica do tenant (Engenharia): revisa e libera pela tela |
| PO | dono do produto no tenant |

## 0. Antes de tudo (Deploy)

1. **Dump do banco do tenant** e do catálogo, conferidos com `pg_restore -l`, conforme [deploy.md](deploy.md). Sem dump conferido, nada começa.
2. **Conferir a versão em produção:** a imagem em produção tem de ser a da Entrega 1 (a que traz a migration `ConfiguratorCfg04a`), e a **rodada completa do CI** (`workflow_dispatch`: unidade, integração, arquitetura, cobertura de ajuda, Vitest, E2E e carga) tem de estar **verde nessa mesma versão**. Registre o número da execução do CI.
3. **Conferir o banco:** as tabelas `configurator.configurators`, `configurator_revisions`, `configurator_tables`, `configurations`, `configuration_lines` e `configuration_checks` existem no tenant (o `TenantMigrator` as cria no deploy).

- **Conferir:** dump listado sem erro; execução do CI verde anotada; as seis tabelas existem.
- **Desfazer:** não há o que desfazer; sem os três itens, pare.

## 1. Liberar o módulo no tenant (Deploy)

O módulo `configurator` fica **fora de todos os perfis e de todos os planos**: só entra por **exceção manual**.

1. Na tela da plataforma (`/plataforma`), abra o tenant, aba **Módulos**, ligue **Configurador de produto** e clique em **Salvar liberação**.
2. Peça a um usuário do tenant para sair e entrar de novo (a liberação vale no próximo acesso).

- **Conferir:**
  - o tenant passa a ver "Configurador de produto" na área Fábrica (ou Retaguarda) do menu;
  - **nenhum outro tenant** o vê: abra a aba Módulos de pelo menos um outro tenant e confira que o módulo está desligado;
  - o módulo **não entrou em plano nem em perfil**: na aba Módulos ele aparece como exceção (não "no plano"), e a lista de módulos de cada perfil de negócio continua igual.
- **Desfazer:** desligue o mesmo botão e salve (ver o passo 8). Não apaga dado.

## 2. Grupos, 2FA e registro profissional (Admin)

A escolha das pessoas é do tenant (decisão D-17); o sistema não indica ninguém.

1. **Engenharia** (quem monta e libera os configuradores): um grupo com `configurator.view`, `create`, `edit`, `approve` e `delete`. Quem tem `approve` **precisa ter o 2FA ativado**, porque **liberar a revisão, validar o memorial e exportar o configurador pedem o código no ato** (a recusa abre o passo "Confirme o código"; sem 2FA, a ação não passa).
2. **Comercial** (quem calcula no orçamento): `configurator.configure` no grupo dos vendedores. Quem só tem `configure` não altera regra nenhuma.
3. **Registro profissional** de quem valida: em Usuários e acessos, menu da linha, **Registro profissional**, gravado por quem administra usuários. É copiado para o memorial que a pessoa validar (sem registro, o memorial é validado "sem registro", e a tela avisa).
4. **Trava do orçamento:** em Configurações → Parâmetros, seção **Orçamento com memorial de cálculo**, escolha quando a validação da Engenharia é exigida (`quotes.configuration_gate`). O padrão é **Antes de enviar o orçamento**; as outras são "Antes de aprovar o orçamento" e "Só antes da lista de materiais". Afrouxar a trava é auditado e avisa quem aprova.

- **Conferir:** com um usuário de cada grupo, a Engenharia vê as abas Configuradores e Memoriais e consegue "Liberar revisão" (pede o código); o vendedor vê "Configurar" no item do orçamento e **não** vê Liberar nem Validar; o 403 `forbidden` aparece para quem não tem o módulo habilitado no grupo.
- **Desfazer:** remova a ação do grupo (a permissão efetiva é a união dos grupos e vale na hora, pelo cache invalidado) e volte a trava para o valor anterior.

## 3. Carga por importação (Técnica, com apoio do Deploy)

O arquivo do configurador do tenant (perguntas, constantes técnicas, tabelas, cálculos, regras e verificações) é **montado fora do repositório, a partir da planilha do tenant**, e **importado pela tela**, por quem tem a permissão. **Nunca por script no banco.**

1. Em Configurador de produto → Configuradores, **Importar arquivo** (ou, para ensaiar antes, **Começar por um exemplo**, que traz o "Portão sob medida", fictício, sem tocar no Estoque).
2. Escolha o arquivo. A **prévia** mostra o que vem, os itens do Estoque e as regras com erro. **Confira o relatório antes de confirmar:**
   - **itens casados por código** e os que **não casaram** ("Não encontrado", "Inativo", "Incompatível"); para cada um, use **Usar item meu** para escolher o item certo, ou cadastre o item no Estoque e volte à prévia. O sistema nunca cria item no Estoque;
   - quantas regras ficam "Com erro" por causa de item sem par;
   - o código do configurador (sugerido, se já existir um igual).
3. Confirme em **Importar** (ou **Importar assim mesmo**, se sobraram itens sem par: as regras ficam "Com erro" até serem corrigidas). Nasce a revisão 0 em **rascunho**.
4. A área técnica **revisa pela tela**: abas Perguntas, Cálculos, Regras de material, Verificações e Dados técnicos. Marque as **constantes técnicas conferidas como validadas** (aba Dados técnicos, "Marcar como validado").
5. **Meta de no máximo 3 fórmulas livres** (as demais regras devem ser regras prontas). Conte os chips "Fórmula livre" nas abas Cálculos, Regras de material e Verificações. Passando de 3, registre **qual tipo de regra pronta faltou** (para a Entrega 2) e siga.

- **Conferir:** a revisão 0 aparece em Rascunho, sem regra "Com erro"; as constantes técnicas estão validadas; a contagem de fórmulas livres foi anotada.
- **Desfazer:** enquanto for rascunho da primeira revisão, **Excluir configurador** (menu Mais ações) apaga tudo, com auditoria. Depois de liberado, só se inativa ou se cria nova revisão.

## 4. Conferência do gabarito pelos cenários do Simular (Técnica)

O **gabarito** são combinações de respostas com a lista de materiais esperada, tiradas da planilha do tenant. Ele é **dado do tenant**: fica **fora do repositório**, guardado com o arquivo do configurador.

1. Para cada combinação do gabarito: em **Simular**, preencha as respostas, **Salvar estas respostas** (dê o nome da combinação) e **Colar a lista esperada** (duas colunas da planilha: código do item e quantidade).
2. **Rodar todos.** O Simular mostra a diferença linha a linha: item igual; **quantidade igual com 4 casas decimais**; pendência ("Consultar a Engenharia", "A definir") **na mesma linha** em que a planilha tem "Consultar" ou "Definir". Linha com quantidade zero na planilha não entra na lista do configurador.
3. Registre o resultado numa **tabela guardada com o gabarito, fora do repositório**: combinação, bateu ou não, diferença, quem conferiu e data.
4. **Só libere a revisão com todas as combinações batendo** ou com **cada diferença explicada e aceita pela área técnica**, por escrito, na mesma tabela.
5. Como os cenários ficam salvos no rascunho, **repita a conferência a cada correção de regra**.
6. Antes de usar o gabarito como critério, uma pessoa da área técnica deve **conferir pelo menos três combinações na própria planilha** (digitar as entradas e comparar).
7. Com tudo conferido, **Liberar revisão**: leia o aviso de responsabilidade, confirme e informe o código de 2FA.

- **Conferir:** a revisão aparece como Liberada, com quem liberou e quando; os cenários continuam salvos; o Simular da liberada mostra a lista esperada.
- **Desfazer:** a revisão liberada não se apaga: crie uma **nova revisão** ("Revisar") e corrija; a anterior continua valendo até a nova ser liberada. Para voltar atrás por completo, desligue o módulo (passo 8).

## 5. Rodada em paralelo (Técnica e PO)

1. Escolha **uma ou duas obras reais** e calcule cada uma **no sistema** (orçamento → Configurar → Aplicar ao item, ou Memoriais → Novo memorial) **e na planilha**, lado a lado.
2. Valide os memoriais (a Engenharia, com o código de 2FA) e compare a lista do memorial com a da planilha. Registre a comparação (obra, diferenças, quem comparou, data), **fora do repositório**.
3. A **decisão de aposentar a planilha é da área técnica do tenant** e fica registrada com **nome e data**. O sistema não decide isso.

- **Conferir:** comparação registrada e decisão assinada.
- **Desfazer:** a planilha continua existindo; enquanto a decisão não for registrada, ela segue valendo. Os memoriais de teste podem ser cancelados ("Cancelar memorial", com motivo).

## 6. O que a Entrega 1 não faz, e como se trabalha sem

| Não faz (Entrega 2) | Como se trabalha |
|---|---|
| Casos de teste que travam a liberação | Os cenários do Simular são conferidos por quem libera (passo 4). |
| Notificação e fila na Minha pauta | A Engenharia usa o filtro **Só as pedidas** na aba "A validar" dos Memoriais. |
| Medida da visita técnica | **Revisar memorial** e recalcular com a medida real. |
| Fluxo de aditivo | Só o aviso na aba BOM ("O memorial validado é diferente do que foi vendido"); o aditivo é combinado fora do sistema. |
| Checklist de Qualidade pelo contrato | Copiado à mão para a Qualidade. |
| Fabricado × comprado pela configuração | A falta de fabricado segue o processo atual do PCP. |
| Editor avançado e comparar revisões | Para comparar, use o histórico e o Simular das duas revisões. |

## 7. Operação no dia a dia (referência)

- O orçamento com item configurado segue a trava escolhida no passo 2; "Pedir validação" avisa a Engenharia pela fila "A validar".
- Mudar regra depois de liberada é sempre por **nova revisão**; memorial já validado não muda (use "Revisar memorial").
- Uma exportação do configurador (menu Mais ações → Exportar arquivo) pede o 2FA e leva **todas as regras de cálculo da empresa**: guarde o arquivo em lugar seguro.

## 8. Desligar (Deploy)

1. Na tela da plataforma, aba **Módulos** do tenant, **desligue** Configurador de produto e salve.

- **O que acontece:** o módulo some do menu, da busca e da ajuda (a rota direta mostra "Funcionalidade não liberada nessa versão do sistema."). **Nenhum dado é apagado.** Contratos e BOMs já feitos continuam íntegros, com a especificação congelada no snapshot.
- **Orçamento em aberto com memorial fica travado** para enviar e aprovar até o módulo voltar **ou** o memorial ser removido do item (botão **Desvincular**, que com o módulo desligado só pede editar o orçamento). A mensagem é: "O módulo Configurador de produto está desligado; ligue-o ou remova o memorial do item."
- **Conferir:** com um usuário do tenant, o menu não mostra o módulo, o orçamento sem memorial segue o fluxo de hoje e a aba BOM não oferece "Criar pelo memorial".
- **Desfazer:** ligar de novo (passo 1) devolve tudo como estava.

---

# Entrega 2: subir e ligar as novidades (CFG-E2)

Vale para qualquer tenant que já usa a Entrega 1 **e** para quem não usa o configurador (a CFG-05a, fabricado × comprado, não depende do módulo). Entraram: CFG-02c, CFG-02d, CFG-03c, CFG-04b, CFG-04c, CFG-05a, CFG-05b (Partes A e B, ADR 0061) e CFG-06. O que a seção 6 dizia que a Entrega 1 não fazia passa a existir; a tabela da seção 6 continua valendo só para quem ainda não subiu a Entrega 2.

**Exemplo concreto usado abaixo** (fictício, o mesmo dos testes): o configurador "Portão sob medida" (código `PORTAO`), liberado na Entrega 1 com o cenário salvo "Obra de 2,5 m" (largura 2500 mm, galvanizado, 4 dobradiças `DOB-001`).

## 9. Ordem do deploy (Deploy)

```
dump do banco de cada tenant ─► rodada completa do CI verde na main ─► migrator ─► api e worker ─► conferências (passo 10)
        (restauracao.md)            (E2E e carga, workflow_dispatch)    (migrations    (código novo)
                                                                         da Entrega 2)
```

1. **Dump** de cada banco de tenant e do catálogo, como em [deploy.md](deploy.md). Conferir o tamanho e a data dos arquivos.
2. **Rodada completa verde**: o run do `workflow_dispatch` do PR da CFG-E2 (ou o noturno da `main` depois do merge) com E2E e carga verdes.
3. **Migration antes do código, pelo `migrator`** (`docker compose run --rm migrator`), que aplica em todos os bancos de tenant:
   - `ConfiguratorCfg02c` e `ConfiguratorCfg02cEngineStateSingle`: `engine_checks`, `engine_check_state`, `configurator_revisions.test_cases_passed`.
   - `ItemSupplyModeCfg05a`: `items.supply_mode` com padrão `Buy` (todo item continua Comprado).
   - `ProductionCfg04cChecklistOrigin`: origem do checklist da OS (padrão `Routing`).
   - `ProductionCfg06RoutingFromConfiguration`: colunas do roteiro pelo memorial na OS.
   - `ComponentOrders` (ADR 0061): OS do conjunto. **É a única parte não aditiva** (troca do CHECK da OS de fabricação). O Up para com mensagem se houver OS de fabricação sem item de projeto; se parar, **não force**: volte a tag, guarde a mensagem e chame o PO.
4. Só depois sobem `api` e `worker` com a tag nova.

**Desfazer o deploy:** volte a `IMAGE_TAG` anterior e o compose. As colunas novas são anuláveis ou têm padrão e o código antigo as ignora; não rode o Down das migrations com dado da Entrega 2 gravado. O Down da `ComponentOrders` só volta se não houver OS de conjunto. Se for preciso voltar o banco, restaure o dump do passo 1 ([restauracao.md](restauracao.md)).

## 10. O que conferir logo depois do deploy (Deploy e Técnica)

| Conferência | Como | Esperado |
|---|---|---|
| Configurador da Entrega 1 calcula igual | Abrir `PORTAO` → Simular → cenário "Obra de 2,5 m" → **Rodar todos** | "Igual ao esperado" em todos os cenários salvos, como antes do deploy |
| Memoriais gravados não mudaram | Abrir um memorial validado antigo | Mesma lista, mesmo "Validado por", sem "Recalcular" pedido por causa do deploy |
| Conferência da atualização (job por tenant) | Editor do configurador → aviso "Conferência da atualização" (Hangfire: `configurator-engine-check`, fila de manutenção) | Roda na subida e todo dia às 04:20; só para tenant com o módulo liberado. Sem casos de teste ainda, não há relatório: é o normal no primeiro deploy |
| Solicitações de compra iguais | Liberar a BOM de uma OS de teste (ou conferir a última SC gerada) | Mesmos itens de antes: nenhum item é Fabricado até alguém marcar (padrão `Buy`) |
| Tenant sem o módulo | Entrar num tenant sem `configurator` | Nenhuma tela nova do configurador; orçamento, OS, BOM e compra como antes |

**Se alguma conferência falhar:** não ligue as novidades (passo 11); registre o caso e volte a tag (passo 9).

## 11. Ligar cada novidade no tenant (Técnica, Compras, PCP)

Linha do tempo sugerida, do deploy até tudo ligado:

```
Dia 0  deploy + conferências (passo 10)
  │
Dia 1  Técnica promove os cenários a casos de teste ───────────────► antes da PRÓXIMA liberação de cada configurador
  │      (a trava já vale: liberar sem caso, ou com caso falhando, é recusado)
Dia 1  Admin confere quem tem configurator.approve ────────────────► recebe a fila na Minha pauta e os avisos
  │
Dia 2  Compras é avisada ─► Técnica/PCP marca os Fabricados em lote ─► próxima BOM liberada já gera SC sem eles
  │
Dia 3+ Engenharia cadastra regras de roteiro e "Conferir na Qualidade" nas perguntas ─► novas OS já nascem ajustadas
```

### 11.1 Casos de teste antes da próxima liberação (Técnica)

A trava (ADR 0059 §7.3) **vale para a próxima liberação** de cada configurador: a revisão já liberada continua valendo e calculando; só liberar de novo exige casos.

1. Abra o configurador → **Revisar** (cria o rascunho) → **Simular**.
2. Em cada cenário salvo (os do gabarito da Entrega 1), **Promover a caso de teste**: confira a lista, marque **Conferi esta lista** e **Promover**.
3. **Rodar casos de teste**: espere "N de N casos passaram · pode liberar a revisão".

```
PORTAO (rascunho rev. 1)
├── Cenário "Obra de 2,5 m"  ── Promover ──►  Caso de teste ✔ (DOB-001 = 4)
├── Cenário "Obra de 4 m"    ── Promover ──►  Caso de teste ✔ (DOB-001 = 6)
└── Liberar revisão  ──►  o servidor roda os 2 casos de novo  ──►  liberada
```

- **Conferir:** a liberação mostra quantos casos passaram (`test_cases_passed`).
- **Desfazer:** **Voltar a cenário** tira a marca (o cenário continua salvo). Sem nenhum caso, a revisão não libera: é a regra, não erro.

### 11.2 Fila de validação e avisos (Admin)

Quem tem `configurator.approve` passa a ver "Memoriais a validar" na **Minha pauta** e a receber o aviso quando alguém usa **Pedir validação**; quem pediu recebe "Memorial CFG-… validado.". **Conferir:** pedir validação num orçamento de teste e ver o item na pauta de quem valida. **Desfazer:** tirar a ação do grupo.

### 11.3 Fabricado × comprado em lote (Compras primeiro, depois Técnica ou PCP)

1. **Avise Compras antes**, com a lista dos itens: a partir da próxima BOM liberada, eles **saem** das solicitações de compra geradas.
2. Estoque → Itens → selecione os itens → **Marcar como fabricado**. A prévia mostra "Saem das solicitações: SC-…" (as abertas que tinham o item). Confirme.
3. Quem compra recebe o aviso no sino.

```
BOM liberada da OS-0041
├── CHP-001 Chapa de aço     (Comprado)  ──►  Solicitação de compra
└── FOL-001 Folha do portão  (Fabricado) ──►  Produção → "Fabricados em falta"  ──►  Gerar OS dos conjuntos
```

- **Conferir:** liberar uma BOM de teste e ver "Para comprar: N · Para fabricar: M"; a SC gerada não traz o Fabricado.
- **Desfazer:** **Marcar como comprado** no mesmo lote; a próxima BOM liberada volta a pedir compra.

### 11.4 OS dos conjuntos, revisão pós-visita, checklist e roteiro (Técnica e PCP)

- **OS dos conjuntos** (ADR 0061): na OS com BOM liberada que tem item Fabricado, **Gerar OS dos conjuntos**; a aba BOM da OS gerada oferece "Criar pela estrutura padrão" quando o item tem estrutura padrão liberada (vale cadastrá-la antes). Desfazer: cancelar a OS do conjunto como qualquer OS.
- **Revisão depois da visita técnica**: no Projeto 360, **Revisar depois da visita técnica**. Se a medida muda o vendido, validar pede "Sei que esta mudança pede aditivo", o projeto mostra "Aditivo pendente" e o contrato **não muda**: o aditivo é feito pelo Comercial (Criar aditivo).
- **Checklist "Conforme contrato"**: marque **Conferir na Qualidade** nas perguntas do configurador (nova revisão). As OS criadas depois trazem o grupo na etapa de qualidade.
- **Roteiro pelo memorial**: aba **Roteiro** do editor (nova revisão). As OS criadas depois mostram "Etapas ajustadas pelo memorial". OS já criada não muda.

## 12. Desligar a Entrega 2 sem voltar a versão

- **Módulo `configurator` desligado:** como no passo 8; os casos de teste, relatórios e regras de roteiro ficam guardados e voltam com o módulo.
- **Fabricado:** marcar os itens de volta como Comprado (11.3).
- **Trava dos casos de teste:** não tem chave; é a regra da liberação desde a Entrega 2 (ADR 0059 §7.3). Para liberar com urgência, promova ao menos um cenário conferido.
