#!/usr/bin/env sh
# Ambientes de demonstração (DEMO-04, ADR 0063): cria, para cada ramo, o modelo (modelo-<ramo>, sem host), a vitrine (demo-<ramo>) e o laboratório
# (lab-<ramo>); gera o modelo (90 dias pelo roteiro) e, quando ele termina, restaura a vitrine e recarrega o laboratório.
# Roda NA VPS, em /opt/projetos/bemaqui-saas, depois de:
#   1. o deploy com a DEMO-02 e a DEMO-03, DEMO_ENABLED=true no .env do SaaS (os sufixos já são o padrão do compose) e o secret
#      demo-admin-connection do role bemaqui_demo_admin;
#   2. os dois certificados curinga e o vhost bemaqui-demo.conf (docs/operacao/ambientes-de-demonstracao.md).
# A senha comum das demonstrações fica num arquivo FORA do git (padrão /opt/projetos/bemaqui-saas/secrets/demo-password, uma linha, mínimo de
# 12 caracteres), com permissão 600 e dono 1654 (o usuário do container). O script confere os dois antes de usar. O arquivo entra no container do
# CLI montado só leitura e é lido por --password-file: a senha não passa por variável de ambiente (que aparece no docker inspect) nem pela linha de
# comando, e a fila recebe só o hash.
# Antes do primeiro build, roda o migrate (tenant Active de imagem anterior fica com schema velho) e, por ramo, o tenant seed dos três tenants.
# Idempotente: tenant Active é pulado; o que ficou em Provisioning é retomado (--resume, até 3 vezes) e o script PARA se algum dos três do ramo não ficar Active e o build do modelo retoma do último dia.
# Uso: sh demo-provisionar.sh [ramo ...]        (sem ramo: os seis, na ordem do backlog)
#      sh demo-provisionar.sh --so-restaurar loja  (depois que o modelo terminou: vitrine e laboratório)
# Nunca toca o tenant konebras nem empresa real: o CLI só aceita chave demo-, lab- e modelo-, e o motor só abre tenant de tipo Demo.
set -eu
cd "$(dirname "$0")"
PASSWORD_FILE=${BQ_DEMO_PASSWORD_FILE:-secrets/demo-password}
PASSWORD_OWNER=1654
PASSWORD_IN_CONTAINER=/run/demo/password
RUN="docker compose run -T --rm --pull never"
# Toda chamada do CLI passa por aqui: -T (sem TTY) e stdin em /dev/null, para o docker compose run nunca consumir a entrada do script (laço,
# here-doc, ssh ou "sh < arquivo"), que fazia a chamada seguinte do laço falhar sem saída (16/12: o tenant seed do lab-<ramo>).
cli() { $RUN "$@" </dev/null; }
ONLY_RESTORE=0
MIGRATED=0
MIGRATE_LOG=
trap 'rm -f "$MIGRATE_LOG"' EXIT
if [ "${1:-}" = "--so-restaurar" ]; then ONLY_RESTORE=1; shift; fi
BRANCHES=${*:-"industria loja lanchonete restaurante supermercado oficina"}

name_of() {
  case "$1" in
    lanchonete) echo "Lanches Faz de Conta (DEMO)" ;;
    restaurante) echo "Restaurante Sabor Inventado (DEMO)" ;;
    supermercado) echo "Mercado Bairro Modelo (DEMO)" ;;
    oficina) echo "Oficina Roda Fictícia (DEMO)" ;;
    loja) echo "Casa Exemplo Utilidades (DEMO)" ;;
    industria) echo "Amostra Plataformas e Estruturas (DEMO)" ;;
    *) echo "ramo desconhecido: $1" >&2; exit 64 ;;
  esac
}

# Saída do CLI sem o ruído do Serilog/EF: mostra as etapas, erros e a mensagem final.
show() { grep -Ev '^\s*$|^\[[0-9:. ]+(INF|DBG)\]' || true; }

# Provisiona um tenant de demonstração e só volta com sucesso se ele ficar Active (bug de 15/12: o migrator era morto no meio das migrations, sem mensagem).
# Já existe e está Active: segue. Existe e não está Active (ou o provision falhou): --resume até 3 vezes. Se não fechar, para com erro.
provision_tenant() {
  n=$1; role=$2; b=$3
  case "$role" in model) key="modelo-$b" ;; showcase) key="demo-$b" ;; *) key="lab-$b" ;; esac
  if cli migrator tenant status --key "$key" >/dev/null 2>&1; then echo "   $key já existe e está Active."; return 0; fi
  if ! cli migrator tenant status --key "$key" 2>&1 | grep -q "não existe"; then
    echo "   $key existe mas não está Active: retomando."
  else
    cli migrator tenant provision --legal-name "$n" --demo-role "$role" --demo-branch "$b" 2>&1 | show || true
  fi
  i=1
  while [ "$i" -le 3 ]; do
    if cli migrator tenant status --key "$key" 2>&1 | tee /dev/stderr | grep -q ": Active"; then return 0; fi
    echo "   $key ainda não está Active: --resume, tentativa $i de 3."
    cli migrator tenant provision --key "$key" --resume 2>&1 | show || true
    i=$((i + 1))
  done
  if cli migrator tenant status --key "$key" >/dev/null 2>&1; then return 0; fi
  echo "ERRO: $key não ficou Active depois de 3 retomadas. Se o contêiner foi morto sem mensagem (código 137), confira a memória do migrator (limite 1g) com: docker inspect bqe-saas-migrator." >&2
  return 1
}

if [ "$ONLY_RESTORE" -eq 0 ]; then
  [ -f "$PASSWORD_FILE" ] || { echo "Senha das demonstrações não encontrada em $PASSWORD_FILE (arquivo fora do git)." >&2; exit 65; }
  perm=$(stat -c "%a %u" "$PASSWORD_FILE")
  [ "$perm" = "600 $PASSWORD_OWNER" ] || [ "$perm" = "400 $PASSWORD_OWNER" ] || {
    echo "$PASSWORD_FILE está com \"$perm\" (permissão e dono). Esperado: 600 (ou 400) e dono $PASSWORD_OWNER. Ajuste com chown $PASSWORD_OWNER:$PASSWORD_OWNER e chmod 600." >&2
    exit 65
  }
  case "$PASSWORD_FILE" in /*) host_file=$PASSWORD_FILE ;; *) host_file="$(pwd)/$PASSWORD_FILE" ;; esac
  PASSWORD_MOUNT="$host_file:$PASSWORD_IN_CONTAINER:ro"
  for b in $BRANCHES; do
    n=$(name_of "$b")
    for role in model showcase lab; do
      echo "== $b: $role"
      provision_tenant "$n" "$role" "$b" || exit 1
    done
    for role in modelo demo lab; do
      cli migrator tenant status --key "$role-$b" >/dev/null 2>&1 || { echo "ERRO: $role-$b não está Active; o modelo de $b não entra na fila." >&2; exit 1; }
    done
    # O --resume não migra tenant que já estava Active, e o build recusa schema desatualizado (demo_schema_outdated): migra todos os tenants uma
    # vez por execução, antes do primeiro build. O migrate também reaplica os pacotes de dados iniciais dos perfis (idempotente).
    if [ "$MIGRATED" -eq 0 ]; then
      echo "== migrar os bancos de tenant antes de gerar o modelo"
      MIGRATE_LOG=$(mktemp)
      rc=0
      cli migrator migrate >"$MIGRATE_LOG" 2>&1 || rc=$?
      show <"$MIGRATE_LOG"
      [ "$rc" -eq 0 ] || { rm -f "$MIGRATE_LOG"; echo "ERRO: migrate terminou com código $rc; o modelo de $b não entra na fila." >&2; exit 1; }
      MIGRATED=1
    fi
    if [ -n "$MIGRATE_LOG" ] && grep -Eq "FALHOU +(modelo|demo|lab)-$b " "$MIGRATE_LOG"; then
      echo "ERRO: a migração falhou em um tenant de $b (veja acima); o modelo de $b não entra na fila." >&2; exit 1
    fi
    # Reparo do bug de 16/12 (CLI sem Commercial e Pos): aplica os pacotes de dados iniciais que faltaram (loja do PDV etc.). Idempotente.
    for role in modelo demo lab; do
      echo "== $b: dados iniciais de $role-$b"
      rc=0
      out=$(cli migrator tenant seed --key "$role-$b" 2>&1) || rc=$?
      printf "%s\n" "$out" | show
      [ "$rc" -eq 0 ] || { echo "ERRO: dados iniciais de $role-$b não aplicados (código $rc); o modelo de $b não entra na fila." >&2; exit 1; }
    done
    echo "== $b: gerar o modelo (na fila da API; acompanhe em Plataforma → Tenants → modelo-$b)"
    cli -v "$PASSWORD_MOUNT" migrator demo model build --branch "$b" --password-file "$PASSWORD_IN_CONTAINER"
  done
  echo "Quando cada modelo terminar (demo_runs com Succeeded), rode: sh demo-provisionar.sh --so-restaurar <ramo>"
  exit 0
fi

for b in $BRANCHES; do
  echo "== $b: restaurar a vitrine e recarregar o laboratório"
  cli migrator demo showcase restore --branch "$b"
  # A restauração segura a trava do ramo: se ela ainda estiver rodando, a recarga volta com código 2 (ramo ocupado). Rode de novo em alguns minutos.
  cli migrator demo lab reload --branch "$b" --confirm-tenant "lab-$b" || echo "   recarga de lab-$b não enfileirada (ramo ocupado?): rode de novo depois"
done
