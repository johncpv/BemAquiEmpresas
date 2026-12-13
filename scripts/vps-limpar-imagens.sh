#!/usr/bin/env sh
# Roda NA VPS (enviado por "ssh ... sh -s -- <prefixo> <manter>" pelos deploy-saas.sh e deploy-homolog.sh), só depois da fumaça ok.
# Apaga versões antigas das imagens PRÓPRIAS (<prefixo>-api, -web e -backup), mantendo as <manter> mais recentes de cada
# repositório pela data de criação; nunca apaga imagem usada por contêiner (rodando ou parado); depois "docker image prune -f"
# (só imagem sem tag). Não mexe em volumes nem em imagem de outro projeto. Qualquer falha vira aviso e sai com 0.
# Uso: sh -s -- ghcr.io/johncpv/bemaqui-empresas 10
PFX=${1:?prefixo das imagens}
KEEP=${2:-10}
case "$KEEP" in ''|*[!0-9]*) echo "AVISO: BQE_KEEP_IMAGES inválido ($KEEP); limpeza de imagens pulada" >&2; exit 0 ;; esac
[ "$KEEP" -ge 2 ] || KEEP=2
echo "disco antes da limpeza de imagens:  $(df -h / | tail -n 1)"
USED=$(mktemp) || exit 0
{
  docker ps -a --format '{{.Image}}'
  docker ps -aq | xargs -r docker inspect --format '{{.Image}}'
} > "$USED" 2>/dev/null || echo "AVISO: não consegui listar os contêineres; limpeza pulada" >&2
if [ -s "$USED" ]; then
  for name in api web backup; do
    repo="$PFX-$name"
    docker image ls "$repo" --format '{{.CreatedAt}}|{{.Tag}}' 2>/dev/null | sort -r | tail -n +$((KEEP + 1)) | while IFS='|' read -r _ tag; do
      [ -n "$tag" ] && [ "$tag" != "<none>" ] || continue
      id=$(docker image inspect --format '{{.Id}}' "$repo:$tag" 2>/dev/null) || continue
      if grep -qxF -e "$repo:$tag" -e "$id" "$USED"; then continue; fi
      docker rmi "$repo:$tag" > /dev/null 2>&1 && echo "imagem antiga removida: $repo:$tag" \
        || echo "AVISO: não removi $repo:$tag" >&2
    done
  done
  docker image prune -f > /dev/null 2>&1 || echo "AVISO: docker image prune falhou" >&2
fi
rm -f "$USED"
echo "disco depois da limpeza de imagens: $(df -h / | tail -n 1)"
exit 0
