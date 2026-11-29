---
titulo: Empresa
rota: /app/configuracoes/empresa
aba: empresa
padrao: true
modulo: settings
---

## Para que serve
Guardar os dados da sua empresa que saem nos documentos (orçamentos, contratos, notas) e o logo que aparece no topo do sistema e na tela de login.

## Como usar
- Na primeira visita, a razão social e o nome fantasia já vêm do cadastro da plataforma. Confira e clique em **Salvar dados da empresa**.
- O botão **Salvar dados da empresa** fica preso no rodapé, logo acima do menu, e avisa **Alterações não salvas** enquanto houver algo para salvar.
- Digite o **CEP** para preencher o endereço. A consulta só completa os campos vazios.
- O **nome fantasia** é o nome que aparece no topo do sistema e no login.
- O logo fica ao lado do formulário (em tela estreita, depois dele). Para trocar, clique em **Trocar logo** e escolha um arquivo PNG, JPG, WebP ou SVG, de qualquer tamanho.
- O sistema ajusta a imagem sozinho: corta a margem vazia em volta, reduz e comprime. Antes de salvar, a **Prévia do logo** mostra como ele fica no tema claro e no escuro, com o tamanho antes e depois. Clique em **Salvar logo**, **Escolher outra** ou **Cancelar**.
- O logo fica **Aguardando verificação** até o antivírus liberar e só depois aparece para todos.

## Perguntas frequentes
**Como mudo o CNPJ?** O CNPJ é alterado pelo suporte da plataforma, porque ele identifica a empresa no sistema.

**Enviei um logo e ele não apareceu.** Ele aparece depois que o antivírus libera o arquivo, o que costuma levar poucos minutos. Enquanto isso, o logo anterior continua valendo.

**Posso enviar SVG?** Pode, pela tela: o sistema converte o SVG em imagem (PNG ou WebP) antes da prévia, e é essa imagem que fica gravada e sai nos documentos. Por segurança, o sistema não guarda o SVG em si; quem envia direto pela API precisa mandar PNG, JPG ou WebP.

**Minha imagem é muito grande. Preciso reduzir antes?** Não. O sistema nunca recusa a imagem por tamanho: ele reduz e comprime até caber.

**Por que a imagem não abriu?** O navegador não conseguiu ler o arquivo (formato diferente ou arquivo corrompido). Envie em PNG, JPG, WebP ou SVG.

**Quem pode alterar estes dados?** Quem tem a ação "Editar" de Configurações no grupo. Os outros veem a tela só para leitura.
