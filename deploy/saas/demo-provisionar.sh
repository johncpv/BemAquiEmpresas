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
# Idempotente: tenant que já existe é pulado pelo provisionamento (chave em uso) e o build do modelo retoma do último dia.
# Uso: sh demo-provisionar.sh [ramo ...]        (sem ramo: os seis, na ordem do backlog)
#      sh demo-provisionar.sh --so-restaurar loja  (depois que o modelo terminou: vitrine e laboratório)
# Nunca toca o tenant konebras nem empresa real: o CLI só aceita chave demo-, lab- e modelo-, e o motor só abre tenant de tipo Demo.
set -eu
cd "$(dirname "$0")"
PASSWORD_FILE=${BQ_DEMO_PASSWORD_FILE:-secrets/demo-password}
PASSWORD_OWNER=1654
PASSWORD_IN_CONTAINER=/run/demo/password
RUN="docker compose run --rm --pull never"
ONLY_RESTORE=0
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
      $RUN migrator tenant provision --legal-name "$n" --demo-role "$role" --demo-branch "$b" || echo "   (já existe ou recusado: veja a mensagem acima)"
    done
    echo "== $b: gerar o modelo (na fila da API; acompanhe em Plataforma → Tenants → modelo-$b)"
    $RUN -v "$PASSWORD_MOUNT" migrator demo model build --branch "$b" --password-file "$PASSWORD_IN_CONTAINER"
  done
  echo "Quando cada modelo terminar (demo_runs com Succeeded), rode: sh demo-provisionar.sh --so-restaurar <ramo>"
  exit 0
fi

for b in $BRANCHES; do
  echo "== $b: restaurar a vitrine e recarregar o laboratório"
  $RUN migrator demo showcase restore --branch "$b"
  # A restauração segura a trava do ramo: se ela ainda estiver rodando, a recarga volta com código 2 (ramo ocupado). Rode de novo em alguns minutos.
  $RUN migrator demo lab reload --branch "$b" --confirm-tenant "lab-$b" || echo "   recarga de lab-$b não enfileirada (ramo ocupado?): rode de novo depois"
done
