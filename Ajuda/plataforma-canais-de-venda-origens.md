---
titulo: Origens confiáveis dos avisos
rota: /plataforma/canais-de-venda/origens
aba:
padrao: true
modulo: plataforma
---

## Para que serve
Cadastrar, para cada canal de venda, os **endereços (IPs) de onde o canal manda os avisos**. O aviso do canal é o recado curto que ele manda quando algo muda na conta de uma empresa (pedido novo, anúncio alterado). Alguns canais, como o Mercado Livre, não assinam esse aviso; por isso o sistema só aceita aviso que vem de um endereço desta lista. A lista vale para **todas as empresas** que vendem naquele canal.

Em produção, **canal sem lista fica com a recepção dos avisos desligada**: todo aviso dele é recusado e as empresas veem, na Saúde da integração, que os avisos ainda não estão ligados. As novidades continuam chegando pela conferência automática, só que com mais demora.

## Exemplo
O Mercado Livre publica a tabela de endereços na página de notificações para desenvolvedores (os endereços abaixo são só ilustração). Você copia a tabela e cola em **Editar lista**:

```
203.0.113.10
203.0.113.11
...
```

A prévia mostra **Entram 92 · saem 0 · ficam 0**. Você digita o 2FA e clica **Salvar lista**. A partir daí, um aviso que chega de `203.0.113.10` é aceito; um que chega de qualquer outro endereço é recusado e aparece em "Recusados hoje por origem fora da lista".

## Como usar
1. No cartão do canal, clique **Cadastrar lista** (ou **Editar lista**).
2. Cole a lista: **um IP ou faixa por linha** (vírgula, ponto e vírgula e espaço também separam). Vale IPv4 (`203.0.113.7`), IPv6 (`2804:14c::1`) e faixa com prefixo (`203.0.113.0/24`).
3. Ou clique **Sincronizar**: o sistema tenta ler a página oficial do canal e monta a lista sozinho. Algumas páginas recusam leitura automática (a do Mercado Livre responde "403"); nesse caso aparece a mensagem e você usa **Abrir a página oficial**, copia e cola. Cada pessoa pode sincronizar até 5 vezes por minuto. Se você mexer na lista depois de sincronizar, ela fica registrada como colada à mão.
4. Clique **Ver prévia** e confira o que **entra**, o que **sai** e quantos **ficam**. Se alguma linha estiver errada, a prévia mostra qual e por quê.
5. Digite o **código do 2FA** e clique **Salvar lista**. A regra nova vale na hora.

## O que a tela mostra
- **Recepção ligada:** só os avisos desses endereços são aceitos.
- **Desligada: falta a lista:** em produção, sem a lista, todo aviso do canal é recusado.
- **Desligada na plataforma:** a recepção de avisos ainda não foi ligada neste servidor; a lista já vale quando ligar.
- **Sem filtro (fora de produção):** em ambiente de teste, canal sem lista aceita aviso de qualquer endereço.
- **Recusados hoje por origem fora da lista** e **Recusados hoje com a recepção desligada:** contagem do dia (horário de Brasília), sem o endereço de quem mandou. Zera à meia-noite e quando a API reinicia.

## Regras da lista
- No máximo **500** entradas por canal. Para mais, junte endereços em faixas.
- A faixa é escrita pelo **início do bloco**: `203.0.113.0/24`, não `203.0.113.5/24` (a prévia sugere a forma certa).
- Faixas muito largas são recusadas: IPv4 a partir de **/16**, IPv6 a partir de **/32**.
- Endereço **interno, local ou reservado** (como `10.x`, `192.168.x`, `127.0.0.1`) é recusado: se o servidor estiver mal configurado, um endereço interno deixaria passar qualquer aviso.
- Lista igual à gravada não é salva ("Nada a salvar").
- Lista **vazia** pode ser salva: é o jeito de desligar a recepção de um canal numa emergência.

## Perguntas frequentes
**Quem pode mexer aqui?** Só quem opera a plataforma, com a sessão da plataforma e o 2FA. Ninguém de empresa vê esta tela.

**Fica registrado?** Sim. Cada lista salva vai para a auditoria da plataforma com quem salvou, quando, de onde, como chegou (colada ou sincronizada) e o que entrou e saiu.

**Copiei a tabela com o cabeçalho.** Sem problema: palavras sem número (como "IP" ou "Endereço") são ignoradas. Só o que parece endereço e está errado aparece na prévia para corrigir.

**Errei o 2FA.** Cinco erros seguidos bloqueiam o seu acesso à plataforma por 15 minutos, como no login.

**A lista dispensa a conferência com o canal?** Não. Mesmo vindo de um endereço da lista, o aviso nunca é verdade sozinho: o sistema sempre consulta o canal com a permissão da conta antes de mexer em qualquer dado.
