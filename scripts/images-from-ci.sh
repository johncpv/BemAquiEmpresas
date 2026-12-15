#!/usr/bin/env sh
# Imagens do deploy montadas no GitHub (workflow images.yml), sem build local (05/12/2026: o build local derrubou a máquina duas vezes).
# Uso: sh scripts/images-from-ci.sh <SHA completo> <diretório de saída>
# Reaproveita o artefato images-<SHA> se ainda não expirou (o deploy do SaaS e o da Konebras do mesmo SHA montam uma vez só); senão,
# dispara o workflow, espera e baixa. Deixa <saída>/images.tar.gz, pronto para "gunzip | docker load" na VPS. Precisa do gh logado.
set -eu
SHA="${1:?informe o SHA completo}"
OUT="${2:?informe o diretório de saída}"
REPO="${BQE_REPO:-johncpv/BemAquiEmpresas}"
echo "$SHA" | grep -Eq '^[0-9a-f]{40}$' || { echo "SHA precisa ter 40 caracteres hexadecimais" >&2; exit 64; }
mkdir -p "$OUT"
rm -f "$OUT/images.tar.gz"

run=$(gh api "repos/$REPO/actions/artifacts?name=images-$SHA&per_page=5" \
  --jq '[.artifacts[] | select(.expired == false)][0].workflow_run.id // empty')
if [ -z "$run" ]; then
  # Dois minutos de folga: o relógio local pode estar à frente do GitHub (05/12/2026: o run não foi achado por segundos).
  since=$(date -u -d "-2 min" +%Y-%m-%dT%H:%M:%SZ)
  gh workflow run images.yml -R "$REPO" --ref main -f ref="$SHA" > /dev/null
  echo "imagens: workflow disparado para $SHA"
  tries=0
  while [ -z "$run" ]; do
    tries=$((tries + 1))
    [ "$tries" -le 30 ] || { echo "o workflow images.yml não apareceu em 5 min" >&2; exit 5; }
    sleep 10
    run=$(gh run list -R "$REPO" --workflow images.yml --event workflow_dispatch --limit 10 \
      --json databaseId,createdAt --jq "[.[] | select(.createdAt >= \"$since\")] | sort_by(.createdAt) | .[0].databaseId // empty")
  done
  echo "imagens: run $run (https://github.com/$REPO/actions/runs/$run)"
  gh run watch "$run" -R "$REPO" --interval 30 --exit-status > /dev/null \
    || { echo "o build das imagens falhou: gh run view $run -R $REPO --log-failed" >&2; exit 5; }
else
  echo "imagens: reaproveitando o artefato do run $run"
fi
gh run download "$run" -R "$REPO" -n "images-$SHA" -D "$OUT"
[ -s "$OUT/images.tar.gz" ] || { echo "artefato baixado sem images.tar.gz" >&2; exit 5; }
echo "imagens: $(du -h "$OUT/images.tar.gz" | cut -f1) baixadas"
