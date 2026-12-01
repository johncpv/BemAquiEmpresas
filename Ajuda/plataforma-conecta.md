---
titulo: Conecta
rota: /plataforma/conecta
aba:
padrao: true
modulo: plataforma
---

## Para que serve
Registrar este BemAqui Empresas no Conecta (BemAqui Atende) para as empresas daqui poderem conectar o atendimento. O registro troca a configuração feita pelo terminal: a credencial nasce no Conecta, fica cifrada lá e aqui fica só uma impressão dela (o SHA-256). Ninguém copia segredo.

## Como usar
1. Peça ao **Super Admin do Conecta** para criar o ambiente em **Super Admin → Ambientes ERP** com o endereço de uma das empresas daqui (por exemplo, `app.konebras.com.br`). Ele recebe um **código de registro** (`XXXX-XXXX-XXXX`), que vale **10 minutos** e **uma vez só**.
2. Aqui, clique **Registrar no Conecta**, escolha o mesmo endereço, cole o código e digite o **código do 2FA**.
3. O Conecta confere que o endereço abre mesmo este BemAqui Empresas (prova de domínio) e devolve a impressão da credencial. Em seguida, esta tela confirma o registro com o Conecta.
4. Pronto: cada empresa conecta em **Configurações → Integrações → Conecta**, como antes.

## Situações
- **Ativo:** a credencial está valendo.
- **Confirmação pendente:** a impressão foi gravada, mas o Conecta não recebeu a confirmação (por exemplo, ficou fora do ar). Clique **Confirmar de novo**. Enquanto isso, as duas credenciais valem, então nenhuma conexão cai.
- **Confirmação vencida: rotacione:** o prazo do Conecta para confirmar passou. Numa rotação, a credencial nova deixa de valer e só a atual continua; no primeiro registro, a pendente segue valendo. Nos dois casos, peça um código novo no Conecta (**Rotacionar**) e clique **Rotacionar** aqui.
- **Revogado:** a credencial foi desligada aqui.

## Rotacionar e revogar
- **Rotacionar:** o Super Admin do Conecta clica **Rotacionar** no ambiente e passa o código novo; aqui, clique **Rotacionar** no registro e cole o código com o 2FA. A credencial antiga continua aceita por **10 minutos** depois da confirmação, para os pedidos que estavam no caminho.
- **Revogar:** pede o 2FA e desliga a credencial aqui na hora. Revogue também no Conecta: um lado não avisa o outro.

## Perguntas frequentes
**E a configuração antiga (variável do servidor)?** Continua aceita. Quando o registro estiver ativo e uma renovação de conexão passar, ela pode ser removida pelo runbook do Conecta (§1a). Até lá, nada muda para as empresas conectadas.

**Errei o 2FA.** Cinco erros seguidos bloqueiam o seu acesso à plataforma por 15 minutos, como no login.

**"O Conecta não confirmou o endereço".** O endereço escolhido precisa abrir este BemAqui Empresas pela internet, com o certificado válido. Confira o DNS e gere um código novo no Conecta.
