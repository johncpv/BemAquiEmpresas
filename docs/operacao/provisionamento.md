# Runbook: provisionamento de tenant e migrações (FND-03a)

O executável da API também funciona como CLI (ADR 0006). Na VPS, ele roda pela mesma imagem, como `docker compose run --rm api <comando>`. No desenvolvimento, use `dotnet run --project src/Host/BemAqui.Host -- <comando>`.

## Pré-requisitos

- **Role de provisionamento** no PostgreSQL. Ele tem `CREATEDB` e `CREATEROLE`, mas **não** é superuser e é diferente do role da aplicação:
  ```sql
  CREATE ROLE bemaqui_provisioner LOGIN CREATEDB CREATEROLE NOSUPERUSER PASSWORD '<senha forte>';
  ```
  - Configuração: `ConnectionStrings__Provisioner=Host=...;Database=postgres;Username=bemaqui_provisioner;Password=...`.
  - Guarde essa senha num secret, nunca no repositório.
- **Catálogo e key ring** configurados, conforme `docs/operacao/segredos-e-chaves.md`.

## Provisionar um tenant

```bash
tenant provision --key konebras --legal-name "WSP Equipamentos por Elevação Ltda" \
  --document 47.225.005/0001-86 --host homolog.konebras.com.br \
  --owner-email dono@konebras.com.br --plan Piloto
```

O comando executa estas etapas, nesta ordem:

| Etapa | O que faz |
|---|---|
| Register | Grava o tenant como `Provisioning` no catálogo, com host e plano. A conexão vai cifrada. |
| CreateRole | Cria o role `tenant_<key>`: login, sem superuser, sem CREATEDB e sem CREATEROLE. A senha tem 32 bytes aleatórios. |
| CreateDatabase | Cria o banco `tenant_<key>` com esse role como dono e aplica `REVOKE CONNECT FROM PUBLIC`. |
| Migrate | Aplica as migrations do TenantDbContext e registra a versão no catálogo. |
| Seed | Roda os dados iniciais dos módulos. Todos os seeds são idempotentes. |
| CreateOwner / SendInvite | Cria o proprietário como usuário convidado e enfileira o e-mail de convite (válido por 72 h, link no host primário). A CLI só grava o e-mail no outbox do tenant; quem envia é a API em execução. Rodar de novo gera um link novo e invalida o anterior. |
| Activate | Muda o tenant para `Active`, e ele passa a responder pelo host. |

- **Logs:** cada etapa grava `Started`, `Succeeded` ou `Failed` em `catalog.provisioning_logs`. Nenhum segredo vai para o log nem para a saída do comando.
- **Saída:** uma linha por etapa e, no fim, o próximo passo. Exemplo: "Convite enviado para … Acesse https://… para concluir o cadastro."
- **Recusas:** o comando recusa uma chave ou um host já usados antes de criar qualquer recurso.

### Se uma etapa falhar

O tenant fica em `Provisioning`, e a saída mostra a etapa e o erro. Corrija a causa e retome:

```bash
tenant provision --key konebras --resume
```

A retomada pula as etapas já concluídas e continua a partir da que falhou. Rodar a retomada de novo, com tudo concluído, não refaz nada.

## Dados iniciais do perfil que faltaram

Até 16/12 a CLI não compunha os módulos Commercial e Pos, e o tenant provisionado por ela ficou sem os dados iniciais desses perfis (a loja e o caixa 01 do Comércio; os modelos de etapas do perfil Serviços). Para aplicar o que falta num tenant Active:

```bash
docker compose run -T --rm migrator migrate                       # antes, se a imagem é nova
docker compose run -T --rm migrator tenant seed --key <chave>
```

A saída diz, por pacote, `APLICADO` ou `JÁ EXISTIA`. Os pacotes são idempotentes: criam só o que falta, não recriam o que o tenant excluiu e nunca alteram nem apagam dado. O `migrate` do deploy também os roda em todos os tenants. Detalhes em [ambientes de demonstração, §6c](ambientes-de-demonstracao.md#6c-tenant-sem-os-dados-iniciais-do-perfil-caso-de-1612).

## Link do convite do proprietário sem e-mail

Use quando o SMTP ainda não existe ou quando o e-mail do convite se perdeu:

```bash
docker compose run --rm migrator tenant invite-owner --key konebras
```

- A saída mostra o link `https://<host do tenant>/convite?token=...` **uma única vez**. Ele vale 72 h. Não cole esse link em chat nem em ticket.
- Cada execução gera um token novo, e o link anterior deixa de valer, inclusive o que foi por e-mail.
- Se o proprietário já criou a senha, o comando recusa e indica "Esqueci minha senha".

## Criar o super admin da plataforma

Não existe cadastro de super admin por rota pública (FND-13, ADR 0012). Para criar, rode no servidor:

```bash
docker compose run --rm api platform-admin create --email voce@bemaquiapp.com.br
```

- A saída mostra, uma única vez, o link `https://plataforma.bemaquiapp.com.br/plataforma/definir-senha?token=...`, válido por 24 h. Não cole esse link em chat nem em ticket.
- Abra o link e defina a senha, com as mesmas regras dos usuários: 12 caracteres ou mais.
- No primeiro login, a configuração do 2FA é obrigatória. Guarde os 10 códigos de recuperação fora do computador.
- Se o link expirar antes do uso, rode o mesmo comando de novo: um link novo é gerado e o anterior deixa de valer. Depois que a senha foi definida, o comando recusa o mesmo e-mail.
- O painel da plataforma só responde para IPs liberados no nginx (ADR 0010 item 7). Fora deles, a resposta é 404. Para entrar de outro lugar, adicione o IP no vhost pelo SSH.
- O painel do Hangfire fica em `https://plataforma.bemaquiapp.com.br/hangfire` e exige a sessão da plataforma. A sessão expira depois de 30 min sem uso ou de 8 h no total (`PlatformAuth`).

## Migrar no deploy

```bash
migrate
```

1. Migra o catálogo e o key ring.
2. Migra o banco de cada tenant ativo ou suspenso. Cada banco é protegido por advisory lock, então dois migrators em paralelo não migram o mesmo banco ao mesmo tempo.
3. Imprime um relatório por tenant: versão anterior, versão nova e duração.

**Código de saída:** `0` quando tudo deu certo, `2` quando algum tenant falhou. Uma falha num tenant não impede os outros.

**Quando o banco de um tenant fica abaixo da versão do build,** a API responde `503 tenant_schema_outdated` para esse tenant até a migração terminar. Um schema **mais novo** que o build é aceito, porque o padrão expand/contract mantém a versão anterior da API compatível.

**Ordem no deploy:** primeiro `migrate`, depois `docker compose up -d api`. Em homologação e produção a API não migra sozinha (`Catalog:AutoMigrate` e `DataProtection:AutoMigrate` ficam `false`).

**Migrations destrutivas:** remover ou renomear tabela, coluna ou schema exige uma ADR citada no arquivo da migration. Um teste de arquitetura reprova o CI se ela faltar.

## Desenvolvimento local

Com `docker compose up -d postgres`, o usuário `bemaqui` do compose também serve como provisionador local. Para criar um tenant que responde em `localhost`:

```bash
ConnectionStrings__Provisioner="Host=localhost;Database=postgres;Username=bemaqui;Password=bemaqui_dev" \
ASPNETCORE_ENVIRONMENT=Development \
dotnet run --project src/Host/BemAqui.Host -- tenant provision --key dev --legal-name "Empresa Dev" \
  --host localhost --owner-email voce@exemplo.com
```
