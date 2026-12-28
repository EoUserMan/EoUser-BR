#!/data/data/com.termux/files/usr/bin/bash
set -Eeuo pipefail

DEFAULT_HOST="62.210.90.50"
DEFAULT_PORT="20990"
DEFAULT_USER="root"
INSTALL_URL="https://raw.githubusercontent.com/EoUserMan/EoUser-BR/main/vps/install.sh"

command -v pkg >/dev/null 2>&1 || { echo "Este instalador precisa ser executado no Termux."; exit 1; }
pkg update -y
pkg install -y openssh curl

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
