import { retireStaleSession } from '@/pdv/cash/cash-session'
import { CHAIN_META, type ChainHead, type LocalStore } from '@/pdv/local-store/local-store'

/**
 * O aperto de mão de agora é de outro registro deste aparelho (o id do aparelho mudou: ele foi registrado de novo depois de bloqueado, trocado ou
 * do caixa refeito no servidor). O que era do registro anterior sai do caminho, sem apagar a fila de saída:
 * - o turno guardado (`retireStaleSession`): senão o caixa mostrava "Este caixa já está aberto por Fulano" de um turno que o servidor não tem, mesmo
 *   com o mesmo caixa e o mesmo número de época (a vitrine restaurada volta à época de antes e o registro novo repete o número);
 * - a cabeça da cadeia de eventos: o registro novo começa a sequência em 1; continuar a do anterior mandava as vendas novas para a quarentena.
 * Os eventos já selados pelo registro anterior sobem como estão (o servidor os guarda em quarentena, para conferência). Devolve se houve troca.
 */
export async function startNewRegistration(store: Pick<LocalStore, 'getMeta' | 'setMeta' | 'updateMeta'>, previousDeviceId: string | null | undefined, deviceId: string): Promise<boolean> {
  if (!previousDeviceId || previousDeviceId === deviceId) return false
  await retireStaleSession(store, null)
  // Só a cabeça do registro anterior: se a subida já selou com o registro novo entre as duas gravações, a cabeça dele fica (senão o seq 1 repetia).
  await store.updateMeta(CHAIN_META, (head) => ((head as ChainHead | null | undefined)?.deviceId === deviceId ? head : null))
  return true
}
