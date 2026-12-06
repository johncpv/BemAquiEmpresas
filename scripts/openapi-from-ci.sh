#!/usr/bin/env sh
# Regenera o OpenAPI e o cliente Orval de um branch no GitHub (workflow openapi.yml), sem Docker local.
# Uso: sh scripts/openapi-from-ci.sh <branch>   (o branch precisa estar no GitHub, com o último commit enviado)
# Dispara o workflow, espera e, se ele gravou um commit, traz o commit para o branch local atual (git pull --ff-only).
# O push do workflow não dispara o CI: depois de conferir (lint, tsc, build), faça o seu push; se não houver nada,
# "git commit --allow-empty -m 'CI'" e push. Precisa do gh logado.
set -eu
BRANCH="${1:?informe o branch}"
REPO="${BQE_REPO:-johncpv/BemAquiEmpresas}"
case "$BRANCH" in feat/*|fix/*|ci/*) ;; *) echo "branch precisa começar com feat/, fix/ ou ci/" >&2; exit 64 ;; esac
[ "$(git rev-parse HEAD)" = "$(git rev-parse "origin/$BRANCH" 2>/dev/null || true)" ] || git fetch -q origin "$BRANCH"
[ "$(git rev-parse HEAD)" = "$(git rev-parse "origin/$BRANCH")" ] || { echo "envie (git push) o branch antes: o workflow usa o que está no GitHub" >&2; exit 65; }
# Dois minutos de folga: o relógio local pode estar à frente do GitHub.
since=$(date -u -d "-2 min" +%Y-%m-%dT%H:%M:%SZ)
gh workflow run openapi.yml -R "$REPO" --ref main -f branch="$BRANCH" > /dev/null
echo "openapi: workflow disparado para $BRANCH"
run=""; tries=0
while [ -z "$run" ]; do
  tries=$((tries + 1))
  [ "$tries" -le 30 ] || { echo "o workflow openapi.yml não apareceu em 5 min" >&2; exit 5; }
  sleep 10
  run=$(gh run list -R "$REPO" --workflow openapi.yml --event workflow_dispatch --limit 20 \
    --json databaseId,createdAt,displayTitle \
    --jq "[.[] | select(.createdAt >= \"$since\" and .displayTitle == \"OpenAPI $BRANCH\")] | sort_by(.createdAt) | .[0].databaseId // empty")
done
echo "openapi: run $run (https://github.com/$REPO/actions/runs/$run)"
gh run watch "$run" -R "$REPO" --interval 30 --exit-status > /dev/null \
  || { echo "o workflow falhou: gh run view $run -R $REPO --log-failed" >&2; exit 5; }
git pull -q --ff-only origin "$BRANCH"
echo "openapi: pronto ($(git log -1 --format='%h %s'))"
