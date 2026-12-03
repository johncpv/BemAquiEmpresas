---
titulo: Novo aplicativo parceiro
rota: /plataforma/aplicativos-parceiros/novo
aba:
padrao: true
modulo: plataforma
---

## Para que serve
Cadastrar o aplicativo de um parceiro. Ele nasce em **Rascunho**, sem credencial e sem empresa liberada.

## Como usar
- **Nome**: o que o Proprietário vê ao autorizar. Use letras latinas (com acento), números, espaço e `. , - & ( ) ' /`. Não pode repetir o de outro aplicativo nem conter "Conecta" ou "BemAqui".
- **Identificador** (`client_id`): vem sugerido a partir do nome. **Não muda depois de criado**, porque o parceiro o usa em toda chamada. Letras minúsculas, números, ponto, hífen e sublinhado; não pode começar por `conecta`, `bemaqui`, `teste-` nem `outro-`.
- **Descrição**: até 500 caracteres. Aparece na página do aplicativo para a empresa.
- **Contato técnico**: nome e e-mail obrigatórios, telefone opcional. É a quem a plataforma escreve sobre o aplicativo.
- **Início da conexão**: o endereço `https` do parceiro onde o "Conectar" começa.
- **Endereços de retorno**: de 1 a 10 endereços `https` para onde o ERP devolve a pessoa depois de autorizar. São comparados letra por letra.
- **Endereço de avisos**: opcional. Endereço `https` público do parceiro que recebe os avisos. Não pode ser o da plataforma nem o de uma empresa do BemAqui.
- **Exige código de pareamento**: marque só se o parceiro gera um código para a pessoa digitar ao conectar.
- **Escopos**: o que o aplicativo poderá pedir às empresas. Só aparecem os escopos permitidos a parceiro.
- **Tipos de aviso**: só os permitidos a parceiro e com o escopo marcado.

## Perguntas frequentes
**Por que um escopo não aparece?** Ele não pode ser dado a aplicativo parceiro (por exemplo, configurações, usuários e o WhatsApp do Conecta). Se chegar à mão, a gravação é recusada inteira.

**Errei o identificador.** Enquanto for rascunho que nunca saiu de Rascunho, descarte e cadastre de novo.
