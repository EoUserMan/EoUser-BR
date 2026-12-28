# EoUser-BR

Portal oficial da região comunitária EoUser-BR para Among Us.

## Recursos do site
- Salas públicas e estado do servidor lidos da API do Empostor.
- Perfis com Friend Code e selo verificado/Creator.
- Solicitações de CC com fila de aprovação.
- Admin Panel personalizado integrado à autenticação do Admin Panel nativo do Empostor.
- Listagem administrativa de salas, broadcast, fim de partida e alteração de privacidade.
- Reinício de \`eouser-br.service\`, com mensagem personalizada enviada às salas antes do reinício.

## Publicação no GitHub Pages
O workflow \`.github/workflows/pages.yml\` publica a branch \`main\`. Uma vez, no GitHub, selecione **Settings → Pages → Build and deployment → Source: GitHub Actions**.
URL prevista: https://eouserman.github.io/EoUser-BR/

## Instalar a API no VPS
No Termux, entre no servidor:

\`\`\`bash
ssh -p 20990 root@fr2.switched.cloud
\`\`\`

Dentro do VPS, execute:

\`\`\`bash
curl -fsSL https://raw.githubusercontent.com/EoUserMan/EoUser-BR/main/deploy/install.sh -o /root/install-eouser-br-site.sh
bash /root/install-eouser-br-site.sh
\`\`\`

O instalador cria o serviço \`eouser-br-site.service\`, abre a API somente em \`127.0.0.1:22100\`, concede ao usuário da API permissão exclusiva para reiniciar \`eouser-br.service\` e adiciona a rota HTTPS \`/siteapi\` no Caddy, preservando o proxy do Empostor.

## Login administrativo
- Friend Code do proprietário: \`closense#5474\`.
- Esse perfil é criado como verificado.
- A senha solicitada pelo site é a senha já configurada em \`/opt/eouser-br/config.json\`, em \`Admin.Password\`. Ela é validada diretamente pelo endpoint de login do Empostor; não é armazenada pela API do site.
- Friend Code é um identificador público, não uma senha. Somente o código não libera o Admin Panel.

## Diagnóstico
\`\`\`bash
systemctl status eouser-br-site.service --no-pager
journalctl -u eouser-br-site.service -n 50 --no-pager
curl -i http://127.0.0.1:22100/status
curl -i https://eouser-br.duckdns.org:20991/siteapi/status
\`\`\`

## Integrações que dependem de mod do jogo
O site já pode exibir o badge verificado no perfil. O comando de chat \`/site\` e o ícone gráfico dentro do Among Us (chat, reunião e lista de jogadores) dependem de um plugin Empostor e de um mod cliente; o site não consegue alterar a interface do jogo original sozinho. A API também não concede verificação automática só porque alguém digitou um Friend Code em um formulário.
