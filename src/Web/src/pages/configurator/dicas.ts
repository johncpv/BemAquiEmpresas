/** Textos das `<Dica>` do configurador (CFG-01b CA 42). */
export const CONFIGURATOR_DICAS = {
  configurador: 'O modelo de uma família de produto. Reúne as perguntas da obra, os dados técnicos e, nas próximas etapas, as regras que viram lista de materiais.',
  pergunta: 'Um dado que alguém informa em cada obra, como a largura do vão. Tem tipo e "Quem responde".',
  constante: 'Valor numérico da empresa usado nas regras, como rendimento, folga ou perda. Pode ficar vazio até alguém cadastrar.',
  tabelaExata: 'Acha a linha pela combinação exata das colunas "Procurar por".',
  tabelaFaixa: 'Acha a primeira linha cujo valor da coluna "Até" é maior ou igual ao valor consultado.',
  procurarPor: 'Coluna usada para achar a linha. Na tabela por faixa, a coluna que faz esse papel é a "Até".',
  valorNaoCadastrado: 'O valor ainda não foi preenchido. Uma regra que precisar dele fica marcada em vez de usar um número inventado.',
  aValidar: 'Valor novo ou alterado que ainda não foi conferido por quem tem a permissão de aprovar.',
  regraPronta: 'Um jeito pronto de dizer o que entra e quanto, sem escrever fórmula. O sistema monta o cálculo por você e mostra a frase.',
  calculo: 'Um valor intermediário, como a área ou o peso, que outras regras usam.',
  quandoEntra: 'A condição para a linha entrar na lista de materiais. "Sempre" faz a linha entrar em toda obra.',
  verificacao: 'Uma conferência que roda antes de calcular: bloqueia a obra ou só avisa.',
  bloqueiaAlerta: 'Bloqueia impede de seguir até corrigir; Alerta só mostra a mensagem. Use {nome} na mensagem para mostrar o valor.',
  formulaLivre: 'Para o que nenhuma regra pronta cobre. Escreva a expressão com as chaves das perguntas, constantes e cálculos.',
  liberar: 'Torna a revisão a versão em uso. Pede o código da verificação em duas etapas e a leitura do aviso de responsabilidade.',
} as const
