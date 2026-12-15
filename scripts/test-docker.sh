#!/usr/bin/env sh
# Roda build + testes .NET num container Linux (mesmo ambiente do CI).
# Útil no Windows com Smart App Control ativo, que bloqueia DLLs recém-compiladas.
# Uso: sh scripts/test-docker.sh [argumentos extras do dotnet test]
# BQ_UPDATE_PDF_TEXT=1 regrava o texto dos layouts de PDF (tests/BemAqui.Integration.Tests/Pdf/Fixtures).
# BQ_TEST_IMAGE troca a imagem (ex.: mcr.microsoft.com/dotnet/sdk:10.0-alpine, para o PDF na Alpine, ADR 0022).
# Os testes de carga (Categoria=Carga, dezenas de milhares de linhas) ficam de fora; BQ_CARGA=1 inclui. O CI roda todos.
# Teste preso (ADR 0009, adendo de 13/12/2026): sem andamento por 10 min (30 com BQ_CARGA=1; BQ_HANG_TIMEOUT troca), o processo
# morre e o nome do teste em andamento fica em test-results/*_hang.log, ao lado de um minidump.
set -eu
ROOT=$(cd "$(dirname "$0")/.." && pwd -W 2>/dev/null || pwd)
HANG_TIMEOUT=10m
if [ "${BQ_CARGA:-0}" != "1" ]; then
  set -- --filter-not-trait "Categoria=Carga" "$@"
else
  HANG_TIMEOUT=30m
fi
HANG_TIMEOUT=${BQ_HANG_TIMEOUT:-$HANG_TIMEOUT}
status=0
find "$ROOT/test-results" -name "*_hang.*" -delete 2>/dev/null || true
MSYS_NO_PATHCONV=1 docker run --rm \
  -v "$ROOT:/src" \
  -v bemaqui-nuget:/root/.nuget/packages \
  -v //var/run/docker.sock:/var/run/docker.sock \
  -e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal \
  -e BQ_UPDATE_OPENAPI -e BQ_UPDATE_SNAPSHOT_SQL -e BQ_UPDATE_PDF_TEXT \
  -w /src "${BQ_TEST_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}" \
  dotnet test --solution BemAquiEmpresas.slnx --artifacts-path /tmp/artifacts \
  --hangdump --hangdump-type Mini --hangdump-timeout "$HANG_TIMEOUT" --results-directory /src/test-results "$@" || status=$?
if [ "$status" -ne 0 ]; then
  for f in $(find "$ROOT/test-results" -name '*_hang.log' 2>/dev/null); do
    echo "Teste preso (mais de $HANG_TIMEOUT sem andamento), em $f:"
    cat "$f"
  done
fi
exit "$status"
