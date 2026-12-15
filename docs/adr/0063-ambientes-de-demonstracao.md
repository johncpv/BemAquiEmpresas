# ADR 0063 — Ambientes de demonstração: tipo de tenant, travas, volta diária e modos de 2FA

| Campo | Valor |
|---|---|
| Status | **Aceita (15/12/2026).** D1 a D10 decididas pelo PO em 15/12/2026, pelas recomendações (§9). Endereços pela opção B: `<ramo>.demo.bemaquiapp.com.br` e `<ramo>.lab.bemaquiapp.com.br` |
| Contexto de produto | [Plano](../demo/README.md) · [lacunas por ramo](../demo/01-lacunas-por-ramo.md) · [dados](../demo/02-dados-por-ramo.md) · [roteiros](../demo/03-roteiros-de-apresentacao.md) |
| Altera | **ADR 0058 §18 / INT-12a** (empresa de teste): `is_sandbox` passa a ser um dos valores de um tipo de tenant; a lista de saídas (`SandboxEffects`) ganha o comportamento por tipo. **ADR 0008** (2FA): a exigência passa a ter modo por tenant, no catálogo. **ADR 0051 §4** (endereços): hosts de demonstração |
| Não altera | ADR 0009 (nenhuma rota anônima nova). ADR 0046 (perfis e segmentos são os de hoje). O ambiente dedicado da Konebras: o tipo "demonstração" **não liga** nele |

## Contexto

O PO pediu, em 14/12/2026, ambientes de demonstração para seis ramos (lanchonete, restaurante, supermercado, oficina, loja e indústria), para validar, amadurecer o produto e, depois, apresentar a clientes. Já decidido por ele: cada ambiente é um tenant do SaaS; dois por ramo (vitrine que volta ao estado inicial toda madrugada e laboratório que guarda os dados); uma marca no catálogo trava os efeitos externos; dados gerados por roteiro em código, pelos casos de uso, com cerca de 90 dias; usuários por papel com login; 2FA desligado nos tenants de demonstração e, nos reais, um modo "desligado" que só o super admin liga.

O que existe hoje (conferido no código em 14/12/2026):

- **Empresa de teste (INT-12a/b):** `catalog.tenants.is_sandbox`, imutável (gatilho e `CHECK` no banco, chave `sbx-`). A lista `SandboxEffects` declara **toda** saída para fora (banco, emissor, e-mail, WhatsApp, IA, webhooks, canais de venda, consultas públicas) e o que cada uma faz em empresa de teste; um teste de arquitetura falha quando um `AddHttpClient` novo não está na lista. Há banco e emissor **simulados** (sem rede), guarda de e-mail, marca d'água em PDF, cotas de arquivo e de escrita, host `{chave}.sandbox.bemaquiapp.com.br` com certificado curinga (DNS-01) e vhost em regex. Quem decide é o catálogo, nunca o nome do host.
- **Fiscal:** `catalog.tenants.fiscal_environment_allowed` (`None`, `Homologation`, `Production`) já limita o ambiente da SEFAZ por tenant (`FiscalEmitterAccess`).
- **Canais de venda:** `Marketplaces__EnvironmentId` pausa contas de um banco copiado de outro ambiente; a Plataforma cadastra usuários de teste do Mercado Livre (`catalog.marketplace_test_users`); existe um conector de teste (MKT-00a). Empresa de teste não resolve conector.
- **2FA:** três regras em OU (`TwoFactorRequirement.cs`): a chave `security.require_2fa` do tenant, o grupo que exige e "quem aprova ou paga, e o Proprietário" (sempre). Além do login, há **2FA por ação** (`IStepUpTwoFactor`) em Financeiro (parâmetros, fechamento de parceiros), Fiscal (certificado, configuração de produção, portal da NFS-e), RH (complemento e fechamento da folha), Comercial (parâmetros), Identity (anonimização, autorização de aplicativo), webhooks e publicação de anúncio.
- **Provisionamento:** `tenant provision` pela CLI e pelo painel, com as etapas Register → CreateRole → CreateDatabase → Migrate → Seed → CreateOwner → Activate. Não existe "zerar" um tenant (INT-12c não foi feita).
- **DNS e nginx (15/12/2026):** o curinga `*.bemaquiapp.com.br` aponta para a VPS; o `zz-bemaquiapp-catchall.conf` recusa todo subdomínio sem vhost próprio e serve o desafio ACME em HTTP. Um host novo só abre com vhost e certificado.

## Decisão

### 1. Tipo de tenant no catálogo, estendendo o `is_sandbox`

- `catalog.tenants` ganha **`kind`**: `live` (padrão), `sandbox` (a empresa de teste de hoje) ou `demo`. Definido na criação e **imutável**, com o mesmo gatilho que já protege `is_sandbox`, `key` e `db_name`.
- `is_sandbox` continua existindo como coluna derivada de `kind = 'sandbox'` (expand/contract: nada do que lê `IsSandbox` quebra). `ResolvedTenant` ganha `Kind`.
- Tenant `demo` tem um **papel**: `showcase` (vitrine), `lab` (laboratório) ou `model` (banco-modelo, sem domínio), e o **ramo** (`demo_branch`), que amarra os três.
- Chaves: `demo-<ramo>`, `lab-<ramo>` e `modelo-<ramo>`, com `CHECK` do prefixo pelo papel, como o `sbx-` de hoje.
- O tipo `demo` só pode ser criado onde `Platform:Demo:Enabled=true` (só o SaaS). No dedicado da Konebras fica desligado e um tenant `demo` que apareça no catálogo é suspenso na subida, com alerta, como já acontece com a empresa de teste.

**Por que estender e não criar outra marca:** as travas já passam todas por um ponto (`SandboxEffects`) coberto por teste de arquitetura. Uma segunda marca (`is_demo`) duplicaria cada decisão e criaria a combinação inválida "teste e demonstração". Um tipo com valores mantém uma pergunta só, "que tipo de empresa é esta?", com falha fechada: tipo desconhecido ou tenant não resolvido se comporta como o mais restrito.

**Por que não usar a própria empresa de teste:** ela **simula** banco e nota (sem rede), não tem WhatsApp, não libera canais de venda e tem teto de 5 usuários. O PO decidiu que a demonstração usa os **ambientes de teste reais** dos provedores (homologação da SEFAZ, sandbox do Inter, usuário de teste do Mercado Livre), para validar a integração de verdade. São políticas diferentes sobre a mesma lista.

### 2. Travas de efeito externo por tipo

`SandboxEgress` ganha o comportamento em `demo`. A regra geral: **nada sai para um destinatário ou sistema real; sai para o ambiente de teste do provedor ou é desviado.**

| Saída | `sandbox` (hoje) | `demo` |
|---|---|---|
| Emissor fiscal | Simulado, sem rede | **Só homologação** no EmissorFiscal. `fiscal_environment_allowed` nasce `Homologation` e um `CHECK` impede `Production` em `kind = 'demo'`; `FiscalSettingsService` recusa a troca antes de qualquer outra regra. Recurso: emissor simulado quando a homologação estiver fora do ar (§3) |
| Banco Inter | Simulado | **Só sandbox do Inter.** A credencial guarda o ambiente; `BankIntegrationService` recusa credencial de produção em `demo` e o cliente HTTP recusa o host de produção (duas travas). Enquanto o sandbox do BemAqui no Inter não for liberado, usa o banco simulado (D5) |
| Mercado Livre | Barrado | **Só usuário de teste**: a conexão compara o id do vendedor devolvido pelo canal com `catalog.marketplace_test_users`; fora da lista, recusa e descarta os tokens. Na vitrine, o padrão é o **conector de teste** (§5) |
| E-mail de negócio (cobrança, nota, pedido) | Barrado | **Desviado**: o destinatário é trocado pela caixa interna configurada (`Platform:Demo:MailSink`), o original vai no assunto, e a mensagem aparece na **Caixa de demonstração** da tela. Sem caixa configurada, só a tela |
| E-mail de conta (convite, senha) | Liberado para usuário da empresa | Laboratório: liberado só para endereço do domínio do BemAqui. Vitrine: barrado (usuários fixos) |
| WhatsApp (Conecta) | Barrado | **Desviado**: não chama o Conecta; grava na Caixa de demonstração. Número interno real só com decisão do PO (D6) |
| Webhooks da empresa | Barrado | Barrado |
| Avisos a aplicativo parceiro | Liberado | Barrado (não há aplicativo parceiro em demonstração) |
| IA | Barrado | Liberada com teto diário por tenant (o "Pergunte ao BemAqui" faz parte da apresentação) (D7) |
| Importação fiscal de entrada (XML, PDF) | Barrado | Liberada: o XML é enviado pela pessoa e nada sai |
| Consulta de CNPJ e CEP | 10 por dia | 30 por dia |
| Webhooks de entrada | Sem chave | Com chave, aceitos só dos provedores em ambiente de teste (sandbox do Inter, homologação do emissor, usuário de teste do canal) |

Além das saídas:

- **Faixa fixa** "Ambiente de demonstração" em todas as telas, sem botão de fechar, com o papel ("Vitrine: volta ao estado inicial às 3h" ou "Laboratório"). Vem de `GET /api/v1/public/tenant-context` (rota anônima que já existe; ganha um campo), para aparecer também no login. PDFs com marca d'água "DEMONSTRAÇÃO", como a da empresa de teste.
- **Cotas** por tenant, como as da empresa de teste: arquivos (padrão 500 MB), tamanho do banco com alerta (2 GB) e teto de escritas por minuto na vitrine.
- **Módulos:** o tenant de demonstração pode liberar qualquer módulo, inclusive os de exceção manual (`marketplaces`, `marketplace_mercadolivre`, `configurator`, `conecta`), porque as travas estão nas saídas.
- **Vitrine com usuário compartilhado:** trocar senha, trocar e-mail, convidar, excluir usuário e ativar 2FA respondem 409 `demo_showcase_locked` ("Na vitrine, os usuários são fixos."). Sem isso, um visitante tranca os outros até a madrugada.
- **Teste de arquitetura:** toda saída da lista precisa declarar o comportamento nos três tipos; o teste que hoje cobra a lista passa a cobrar a coluna nova.

### 3. Nota fiscal em demonstração: emitente de teste, série própria

A homologação da SEFAZ exige CNPJ real, inscrição estadual e certificado válido. **Empresa fictícia não emite nem em homologação.** Por isso:

- Os tenants `demo` emitem pelo **emitente de teste** já cadastrado no EmissorFiscal ([operação](../operacao/emissor-fiscal.md)). A nota sai com a razão social dele e "EMITIDA EM AMBIENTE DE HOMOLOGAÇÃO - SEM VALOR FISCAL". O roteiro de apresentação avisa.
- Cada tenant usa uma **série própria** (uma por tenant, de uma faixa reservada), para os 18 bancos não disputarem numeração.
- A vitrine volta ao modelo toda madrugada, mas a SEFAZ lembra os números já usados. A restauração **preserva o próximo número** de cada série: lê antes de apagar e reaplica depois, pelo caso de uso de numeração do Fiscal. Sem isso, a primeira nota do dia seria rejeitada por duplicidade.
- O roteiro de dados emite **poucas** notas reais em homologação (dezenas por ramo, não milhares); o resto do histórico fica como venda sem nota ou, quando o caso de uso exigir nota, pelo emissor simulado com marca. A homologação da SEFAZ é lenta e instável e não é lugar para 27 mil cupons.

### 4. Modos de 2FA

- `catalog.tenants` ganha **`two_factor_mode`**: `rules` (padrão: as regras de hoje) ou `off`. Fica no **catálogo**, não em `tenant_settings`, porque o tenant não pode mudar sozinho.
- Um único ponto, `ITwoFactorPolicy` (BuildingBlocks), lido de `ResolvedTenant`, responde duas perguntas: "o login exige 2FA?" e "esta ação pede o código?". `TwoFactorRequirement` e todos os usos de `IStepUpTwoFactor` passam por ele. Um teste de arquitetura proíbe chamar `IStepUpTwoFactor` fora da política.
- **Tenant `demo`:** `two_factor_mode = off` por `CHECK`, em **todas** as regras: tenant, grupo, aprovador e Proprietário, e também por ação. As telas não pedem código e as respostas dizem `twoFactorRequired: false`. Na vitrine, ativar 2FA é recusado (§2).
- **Tenant real em `off`:**
  - Só o **super admin da Plataforma** liga e desliga, em Plataforma → Tenants → Segurança, com motivo obrigatório (mínimo de 20 caracteres), o próprio 2FA de novo e registro na auditoria do catálogo. O Proprietário não vê botão; vê o aviso.
  - **Aviso fixo** em Configurações → Segurança e no painel do Proprietário: "A verificação em duas etapas está desligada nesta empresa desde {data}, a pedido de {quem pediu}. Recomendamos ligar de novo." A opção "Exigir para todos" e a do grupo ficam visíveis e desabilitadas, com a explicação.
  - O login não exige 2FA de ninguém. **Quem já tem 2FA ativo continua usando**: é proteção da pessoa, não regra da empresa.
  - **2FA por ação** em tenant real desligado: a recomendação é manter uma **lista curta que nunca desliga** (credencial do banco, certificado digital, virada do fiscal para produção, anonimização de dados pessoais e autorização de aplicativo) e desligar o resto. É a pergunta D3.
  - Todo e-mail semanal de saúde aos super admins lista os tenants reais em `off`.
- O **super admin da Plataforma** continua com 2FA obrigatório, sem modo.
- A chave `security.require_2fa` continua como está: é uma das regras do modo `rules`.

### 5. Banco-modelo, roteiro de dados e volta diária

```
modelo-<ramo>  ──(toda madrugada)──►  demo-<ramo>   vitrine
       │
       └──(na criação e a pedido)──►  lab-<ramo>    laboratório
```

- **O modelo é um tenant** (`kind = demo`, papel `model`), sem linha em `tenant_domains`: não responde por host e ninguém faz login nele. Por ser tenant, o `TenantMigrator` aplica as migrations nele em todo deploy e os seeds dos módulos rodam como em qualquer outro. Um "banco-modelo" solto, fora do catálogo, ficaria com o schema velho no primeiro deploy.
- **Roteiro de dados** (`IDemoScript`, um por ramo, em um projeto próprio `BemAqui.Demo`): código versionado que resolve os serviços de aplicação dos módulos e os chama. **Não acessa `DbContext` nem SQL**; um teste de arquitetura garante. Três operações: `SeedAsync` (cadastros), `RunDayAsync(dia)` (o movimento de um dia) e `OpenTodayAsync` (o estado da manhã: caixa aberto, pedidos pendentes). Semente fixa por ramo e por dia: o mesmo dia gera sempre o mesmo dado.
- **Relógio:** o roteiro roda cada dia "como se fosse" aquele dia, com um relógio de escopo (`TimeProvider` substituído só no escopo do job do roteiro, nunca em request). Código que usa a hora do sistema sem `TimeProvider` grava a data errada; a DEMO-03 começa por um spike que mede isso (ver Consequências).
- **Efeitos externos durante o roteiro:** o histórico usa simuladores (banco e emissor da INT-12b) por um escopo "roteiro"; só as poucas notas do §3 vão à homologação.
- **Jobs (Hangfire, sempre com `tenantId`)**, por ramo, em sequência (um ramo por vez, para não disputar a VPS):
  1. `demo.model.advance(tenantId do modelo)`, 03:00: roda `RunDayAsync(ontem)` no modelo. Se a versão do roteiro mudou, ou o modelo tem mais de 120 dias de história, refaz do zero (`SeedAsync` + 90 dias).
  2. `demo.showcase.restore(tenantId da vitrine)`, em seguida: marca a vitrine como "em preparo" → guarda o que sobrevive (§3: próximos números fiscais) → encerra as conexões → `DROP DATABASE` → `CREATE DATABASE … TEMPLATE tenant_modelo_<ramo>` pelo role de provisionamento → troca o dono para o role da vitrine → apaga e copia os arquivos do modelo → reaplica o que sobrevive → `OpenTodayAsync` → invalida os caches (resolução de tenant, permissões) → fumaça (login do dono e painel) → reativa.
- **Falha:** a vitrine fica "em preparo" (503 com a mensagem "Ambiente de demonstração em preparo. Volte em alguns minutos."), o job tenta mais duas vezes e sai alerta de plataforma. Nunca volta ao ar pela metade.
- **Laboratório:** nasce do modelo e não é mais tocado. "Recarregar do modelo" é ação do super admin, com confirmação pelo nome do tenant e um `pg_dump` antes.
- **`CREATE DATABASE … TEMPLATE`** exige que ninguém esteja conectado ao modelo: por isso o modelo não tem host, e os jobs do mesmo ramo rodam em série. É a operação mais rápida do PostgreSQL para copiar um banco (cópia de arquivos), e é a única etapa fora dos casos de uso: copia um banco inteiro produzido pelos casos de uso, não escreve dado.
- **Canais de venda na vitrine:** os tokens do Mercado Livre são de uso único e não sobrevivem à cópia (a conta nasceria pausada pela regra do ambiente de origem). A vitrine da loja usa o **conector de teste**, com pedidos do roteiro; o **laboratório** da loja conecta o usuário de teste real.
- **Backup:** vitrine e modelo ficam **fora** do backup e do dump antes do deploy (são recriáveis); o laboratório entra.

### 6. Domínios, certificado e nginx

O PO decidiu `demo-<ramo>.bemaquiapp.com.br` e `lab-<ramo>.bemaquiapp.com.br`. Com o curinga `*.bemaquiapp.com.br` já apontado para a VPS, não é preciso criar registro de DNS. Há dois jeitos de servir os 12 hosts:

| | A. Nomes decididos pelo PO | B. Subdomínio próprio (recomendada) |
|---|---|---|
| Hosts | `demo-oficina.bemaquiapp.com.br`, `lab-oficina.bemaquiapp.com.br` | `oficina.demo.bemaquiapp.com.br`, `oficina.lab.bemaquiapp.com.br` |
| Certificado | **Um** certificado com os 12 nomes (SAN), por DNS-01 ou HTTP-01 | **Dois** curingas (`*.demo` e `*.lab`), por DNS-01, como o do sandbox |
| Vhost | Um arquivo com os 12 `server_name` | Um arquivo com regex, cópia do `bemaqui-saas-sandbox.conf` |
| Ramo novo (padaria, food truck) | Reemitir o certificado e editar o vhost | Nada na infraestrutura: só o tenant e o domínio no catálogo |
| Demonstração por cliente em potencial | Não cabe | Cabe (`padaria-do-fulano.demo…`), se um dia for pedido |

- **Recomendação ao PO (D1): opção B.** É o padrão que já está em produção para as empresas de teste, com token, renovação e vhost conhecidos, e não exige mexer no servidor a cada ramo. O custo é mudar o formato do endereço.
- **O PO escolheu a opção B (D1, 15/12/2026).** A DEMO-04 implementa os dois curingas (`*.demo` e `*.lab`) e o vhost em regex.
- Nos dois casos: o host só serve para o roteamento; **quem decide que o tenant é de demonstração é o catálogo**. O vhost segue o do tenant (`/webhooks/` responde 404 fora do host da plataforma). O `zz-bemaquiapp-catchall.conf` continua recusando o que não tiver vhost.
- O modelo não tem host.

### 6a. Rollback
Antes de qualquer rollback de imagem para uma versão anterior à DEMO-02, suspenda os tenants demo. O Down da migration `DemoTenants` recusa enquanto houver tenant `Demo` no catálogo: sem as travas, a vitrine viraria empresa real (revisão de segurança do #483, M2).

### 7. Acesso

- Login com usuário e senha, por papel. Nenhuma rota anônima nova.
- Vitrine: usuários fixos, senha no cofre do time, trocada a cada trimestre por nova versão do roteiro. Laboratório: um usuário por pessoa do time, criado pelo Proprietário do laboratório.
- Publicar a senha da vitrine no site (demonstração sem vendedor) fica **fora** desta ADR: exige decisão própria sobre abuso e moderação (D2).

### 8. Nunca no tenant `konebras`

O tipo não liga no ambiente dedicado, a CLI recusa o roteiro em tenant `live`, e `IDemoScript` só executa com `kind = demo` conferido no escopo (falha fechada). Os dados não usam nome, produto, cliente ou fornecedor da Konebras nem de qualquer empresa real; um teste varre os textos do roteiro contra a lista de nomes proibidos (a mesma de hashes usada no repositório).

## 9. Perguntas ao PO

| # | Pergunta | Recomendação |
|---|---|---|
| D1 | Endereços: `demo-<ramo>.bemaquiapp.com.br` (decidido) ou `<ramo>.demo.bemaquiapp.com.br`? | **Mudar para `<ramo>.demo…` e `<ramo>.lab…`**: curinga como o do sandbox, sem mexer no servidor a cada ramo  **Decidido pelo PO em 15/12/2026: como recomendado.** |
| D2 | A senha da vitrine é só do time ou fica pública no site? | **Só do time** até o fechamento (DEMO-0z). Pública, só com decisão própria depois  **Decidido pelo PO em 15/12/2026: como recomendado.** |
| D3 | Tenant real com 2FA desligado: as ações mais sensíveis continuam pedindo código? | **Sim, uma lista curta que nunca desliga**: credencial do banco, certificado digital, virada do fiscal para produção, anonimização e autorização de aplicativo. O resto desliga  **Decidido pelo PO em 15/12/2026: como recomendado.** |
| D4 | Nota em homologação sai com o emitente de teste do EmissorFiscal (razão social real, "sem valor fiscal"). Pode? E qual CNPJ usar? | **Sim**, o emitente de teste atual, com série própria por tenant. Para a NFS-e, só onde o emitente de teste tiver município atendido  **Decidido pelo PO em 15/12/2026: como recomendado.** |
| D5 | O sandbox do Inter para o BemAqui ainda está em análise. Enquanto isso? | **Banco simulado** (INT-12b) nos 12 tenants, trocando para o sandbox do Inter quando sair, sem mudar o roteiro  **Decidido pelo PO em 15/12/2026: como recomendado.** |
| D6 | WhatsApp desviado: só a Caixa de demonstração na tela ou também um número interno real? | **Só a tela.** Número real apenas no laboratório, depois, se o time pedir  **Decidido pelo PO em 15/12/2026: como recomendado.** |
| D7 | IA ("Pergunte ao BemAqui") ligada na demonstração? | **Sim, com teto diário por tenant**  **Decidido pelo PO em 15/12/2026: como recomendado.** |
| D8 | O restaurante não tem salão (mesa, comanda, cozinha). A vitrine dele vai a cliente? | **Não por enquanto**: uso interno até a frente de food service; o ambiente nasce para desenhar essa frente  **Decidido pelo PO em 15/12/2026: como recomendado.** |
| D9 | Volume do supermercado: 300 cupons por dia (27 mil vendas) ou metade? | **300**, que é o tamanho real; reduzir só se a geração não couber na madrugada  **Decidido pelo PO em 15/12/2026: como recomendado.** |
| D10 | O laboratório recebe o "dia de ontem" do roteiro toda madrugada? | **Não.** O laboratório é do time; só "Recarregar do modelo" a pedido  **Decidido pelo PO em 15/12/2026: como recomendado.** |

## Consequências

- Uma coluna de tipo no catálogo substitui o booleano como fonte da verdade; o booleano continua para quem já lê. A lista de saídas passa a ter três colunas, e toda saída nova precisa decidir as três.
- A política de 2FA fica num ponto só; os 12 ou mais lugares que hoje chamam `IStepUpTwoFactor` direto são migrados na DEMO-01, com teste de arquitetura.
- 18 bancos a mais no PostgreSQL do SaaS (6 modelos, 6 vitrines, 6 laboratórios), de 4 a 6 GB, e uma janela de madrugada de até 1 hora. O deploy migra 18 tenants a mais; vitrine e modelo ficam fora do dump.
- **Risco do relógio:** código que grava data sem `TimeProvider` deixa o histórico com data de hoje. O spike da DEMO-03 lista e corrige; o que não der para corrigir vira limite declarado do roteiro.
- **Risco do roteiro acoplado:** o roteiro chama os casos de uso; mudança de assinatura quebra a compilação (bom) e mudança de regra pode quebrar a geração (o job avisa). Os números-alvo têm teste com tolerância.
- **Risco de abuso da vitrine:** senha compartilhada, mas sem dado real, sem efeito externo, com cota, antivírus e volta diária.
- **Risco de confundir demonstração com produção:** faixa fixa, marca d'água e emitente de teste.
- A VPS é a mesma da produção do SaaS: os jobs rodam um ramo por vez, de madrugada, com limite de tempo.

## Alternativas rejeitadas

- **Servidor separado para demonstração:** rejeitada pelo PO; duplicaria deploy e não validaria o SaaS real.
- **Marca nova `is_demo` ao lado de `is_sandbox`:** duplica travas e permite combinação inválida.
- **Usar a empresa de teste como demonstração:** simula tudo; não valida as integrações.
- **Dump SQL versionado como dado de demonstração:** quebra a cada migration, não prova os casos de uso e contraria a decisão do PO.
- **Regerar os 90 dias toda madrugada em cada vitrine:** horas de processamento por noite; o modelo que avança um dia custa minutos.
- **Deslocar as datas por SQL na restauração:** escreveria em todas as tabelas por fora dos casos de uso e quebraria numeração por ano, fechamentos e períodos fiscais.
- **Restaurar por `pg_restore` de um dump do modelo:** funciona, mas é mais lento que a cópia por `TEMPLATE` e exige guardar o dump; fica como plano B se o `TEMPLATE` esbarrar em conexão presa.
- **Guardar o modo de 2FA em `tenant_settings`:** o Proprietário poderia mudar, e o PO quer que só o super admin mude.
