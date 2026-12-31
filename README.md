# EoUser-BR

Portal oficial da região EoUser-BR para Among Us.

## Componentes
- Site estático: GitHub Pages.
- API privada: ASP.NET Core 8, escutando somente em 127.0.0.1:22024.
- Integração do servidor: plugin compilado contra Empostor.Api 2.0.2.
- Dados do portal: perfis, badges e solicitações de CC.
- Admin Panel: autenticação pela senha do Admin Panel do Empostor; o Friend Code do proprietário é apenas o identificador.

## Publicar o site
No GitHub, abra **Settings → Pages → Build and deployment** e escolha **GitHub Actions**. O workflow `.github/workflows/pages.yml` publica a branch `main`.

URL do site: https://eouserman.github.io/EoUser-BR/

## Instalar no VPS (Debian 13 / Empostor 2.0.2)
**Use somente este instalador:** `vps/install.sh`. Ele compila a API e o plugin, instala o plugin em `/opt/eouser-br/plugins`, cria o serviço da API e configura a rota HTTPS `/siteapi` no Caddy. Faz backup do Caddyfile antes de alterá-lo e valida a configuração antes de recarregar o Caddy.

No Termux, conecte-se:
```bash
ssh -p 20990 root@fr2.switched.cloud
```

Já dentro do VPS, execute:
```bash
curl -fsSL https://raw.githubusercontent.com/EoUserMan/EoUser-BR/main/vps/install.sh -o /root/install-eouser-br.sh
bash /root/install-eouser-br.sh
```

O instalador pode solicitar uma senha forte para o Admin Panel caso a senha atual esteja vazia ou seja padrão. Digite-a diretamente no terminal do VPS; nunca a envie no chat.

## Verificações após instalar
```bash
systemctl status eouser-br.service --no-pager
systemctl status eouser-br-site-api.service --no-pager
curl -fsS http://127.0.0.1:22024/health
curl -fsS https://eouser-br.duckdns.org:20991/siteapi/health
journalctl -u eouser-br-site-api.service -n 60 --no-pager
```

## Jogar Comigo API

A API inclui um serviço persistente de fila e chat para o UserMods. Ele usa a identidade privada emitida pelo ticket do comando `/site`; Friend Code digitado em formulário não autentica ninguém.

Endpoints autenticados pelo Bearer token:
- `GET /community/state`
- `POST /community/room/open` e `POST /community/room/close`
- `POST /community/queue/join`, `/leave`, `/confirm` e `/next`
- `POST /community/chat/send` e `/community/chat/report`
- `POST /community/moderation/{delete|mute|kick|ban}`
- `GET /community/moderators` e `POST /community/moderators`

A sala é aberta manualmente pelo proprietário. A fila chama o próximo participante com uma janela de dez segundos. A vaga permanece com o participante até ele confirmar a entrada; se não conseguir, a chamada exige orientação manual. Somente o proprietário pode nomear moderadores. Ações e denúncias são registradas em `jogar-comigo.json` no diretório de dados privado da API.

O serviço foi compilado pelo workflow da API e pelo workflow Pages. Para ativá-lo no VPS existente, execute o procedimento oficial da seção **Instalar no VPS** para que o instalador baixe e publique a versão atual do repositório.

Limites da primeira versão:
- A fila e o chat usam atualização por consulta HTTP; não são WebSocket.
- Notificações push em segundo plano ainda não estão integradas a um provedor push.
- A entrada automática na sala do Among Us ainda não existe; o jogador copia o código, abre o jogo e confirma a entrada manualmente.
- O filtro de linguagem é uma lista básica inicial e precisa de revisão contínua.

## Conta pessoal e coleção de códigos
- O comando `/site` (e o alias `#site`) abre um ticket privado para conectar o navegador à conta identificada pelo Friend Code.
- A aba **Minha conta** mostra partidas concluídas, status do perfil e a coleção dos 30 códigos personalizados, além de permitir alterar o nome de exibição no portal.
- Uma partida é contada quando o evento de encerramento chega ao plugin após o jogo ter começado. Partidas interrompidas por reinicialização ou falha podem não ser contabilizadas.
- Um código entra na coleção do anfitrião quando ele cria uma sala usando o código personalizado que foi atribuído a seu Friend Code no Admin Panel.
- O catálogo tem as categorias Fácil, Médio, Difícil, Insano, Mega Insano, Ultra e ????.

## Proprietário e segurança
O Friend Code de proprietário configurado é `closesense#5474`. O perfil é criado com selo verificado, CC e função owner no armazenamento do portal. O Friend Code é público e não é senha. O Admin Panel exige também a senha do Empostor; não é seguro conceder administração somente por digitar um Friend Code.

## Limites de integração
- O comando `/site` do plugin responde com o Friend Code da conexão que enviou o comando.
- O site pode exibir o selo de verificado no perfil e administrar solicitações de CC.
- O plugin atual ainda não sincroniza automaticamente perfis de jogadores comuns com o banco do site nem prova posse do Friend Code fora da conexão atual.
- O selo dentro do chat, reunião e lista de jogadores exige também um mod cliente compatível; o plugin de servidor sozinho não desenha ícones na interface do Among Us.
- A disponibilidade de operações administrativas depende dos endpoints oferecidos pelo Empostor 2.0.2. O Admin Panel nativo continua disponível em `https://eouser-br.duckdns.org:20991/admin`.
