#!/data/data/com.termux/files/usr/bin/bash
set -Eeuo pipefail

DEFAULT_HOST="62.210.90.50"
DEFAULT_PORT="20990"
DEFAULT_USER="root"
INSTALL_URL="https://raw.githubusercontent.com/EoUserMan/EoUser-BR/main/vps/install.sh"

# Termux pode estar instalado corretamente mesmo quando PREFIX/PATH não foram carregados.
TERMUX_PREFIX="${PREFIX:-/data/data/com.termux/files/usr}"
if [ -x "$TERMUX_PREFIX/bin/pkg" ]; then
  PKG="$TERMUX_PREFIX/bin/pkg"
  export PREFIX="$TERMUX_PREFIX"
  export PATH="$TERMUX_PREFIX/bin:$TERMUX_PREFIX/bin/applets:$PATH"
elif command -v pkg >/dev/null 2>&1; then
  PKG="$(command -v pkg)"
else
  echo "Não encontrei o pkg do Termux."
  echo "Abra este script no aplicativo Termux, não dentro de uma sessão SSH."
  echo "Caminho verificado: $TERMUX_PREFIX/bin/pkg"
  exit 1
fi

"$PKG" update -y
"$PKG" install -y openssh curl

command -v curl >/dev/null 2>&1 || { echo "O curl não foi instalado corretamente."; exit 1; }
command -v ssh >/dev/null 2>&1 || { echo "O OpenSSH não foi instalado corretamente."; exit 1; }

echo
echo "Instalador EoUser-BR — conexão SSH com o VPS"
read -r -p "IP do VPS [$DEFAULT_HOST]: " HOST </dev/tty
HOST="${HOST:-$DEFAULT_HOST}"
read -r -p "Porta SSH [$DEFAULT_PORT]: " PORT </dev/tty
PORT="${PORT:-$DEFAULT_PORT}"
read -r -p "Usuário SSH [$DEFAULT_USER]: " SSH_USER </dev/tty
SSH_USER="${SSH_USER:-$DEFAULT_USER}"

echo
echo "Conectando em $SSH_USER@$HOST:$PORT"
echo "O SSH solicitará a autenticação do VPS."
echo "A senha não será gravada pelo instalador."
echo

curl -fsSL "$INSTALL_URL" | ssh -tt -o StrictHostKeyChecking=accept-new -p "$PORT" "$SSH_USER@$HOST" "bash -s"
