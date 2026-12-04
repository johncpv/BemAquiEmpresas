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
