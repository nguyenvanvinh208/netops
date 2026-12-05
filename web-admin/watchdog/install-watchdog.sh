#!/usr/bin/env bash
# Cài watchdog trên Server 3 (chạy bằng sudo, từ thư mục gốc repo netops):
#   sudo bash web-admin/watchdog/install-watchdog.sh              # cài / cập nhật + gửi tin nhắn thử
#   sudo bash web-admin/watchdog/install-watchdog.sh --setup-heal # tạo key tự khắc phục (tùy chọn)
#   sudo bash web-admin/watchdog/install-watchdog.sh --test       # chỉ gửi tin nhắn thử
#   sudo bash web-admin/watchdog/install-watchdog.sh --uninstall
set -euo pipefail
cd "$(dirname "$0")"
[ "$(id -u)" = 0 ] || { echo "Chạy bằng sudo."; exit 1; }

ENV=/etc/netops-watchdog.env
KEY=/etc/netops-watchdog/heal_ed25519

send_test() {
  . "$ENV"
  [ -n "${TELEGRAM_BOT_TOKEN:-}${DISCORD_WEBHOOK:-}" ] || { echo "!! Chưa có TELEGRAM_BOT_TOKEN hoặc DISCORD_WEBHOOK trong $ENV"; return 1; }
  NETOPS_WATCHDOG_ENV="$ENV" bash -c '. "$NETOPS_WATCHDOG_ENV"
    msg="[NetOps] Tin nhắn thử từ watchdog trên $(hostname). Bạn sẽ nhận cảnh báo tại đây khi Server 1 gặp sự cố."
    [ -n "${TELEGRAM_BOT_TOKEN:-}" ] && curl -fsS -m 15 -X POST "https://api.telegram.org/bot${TELEGRAM_BOT_TOKEN}/sendMessage" --data-urlencode "chat_id=${TELEGRAM_CHAT_ID}" --data-urlencode "text=$msg" >/dev/null && echo "OK: đã gửi Telegram"
    [ -n "${DISCORD_WEBHOOK:-}" ] && curl -fsS -m 15 -H "Content-Type: application/json" -d "{\"content\":\"$msg\"}" "$DISCORD_WEBHOOK" >/dev/null && echo "OK: đã gửi Discord"
    true'
}

case "${1:-}" in
  --uninstall)
    systemctl disable --now netops-watchdog.timer 2>/dev/null || true
    rm -f /etc/systemd/system/netops-watchdog.{service,timer} /usr/local/bin/netops-watchdog
    systemctl daemon-reload; echo "Đã gỡ watchdog (giữ lại $ENV)."; exit 0 ;;
  --test) send_test; exit $? ;;
  --setup-heal)
    mkdir -p "$(dirname "$KEY")"; chmod 700 "$(dirname "$KEY")"
    [ -f "$KEY" ] || ssh-keygen -t ed25519 -N "" -C "netops-watchdog-heal" -f "$KEY" >/dev/null
    sed -i "s#^HEAL_SSH_KEY=.*#HEAL_SSH_KEY=$KEY#" "$ENV"
    echo
    echo "Đã tạo key tự khắc phục. Bước tiếp theo – trên SERVER 1 chạy 1 lệnh sau (1 dòng):"
    echo
    echo "echo 'command=\"cd ~/netops && (docker compose up -d 2>&1 || sudo -n docker compose up -d 2>&1) | tail -n 5\",no-pty,no-port-forwarding,no-agent-forwarding,no-X11-forwarding $(cat "$KEY.pub")' >> ~/.ssh/authorized_keys"
    echo
    echo "Key này CHỈ chạy được đúng lệnh 'docker compose up -d' (command=...), không mở được shell."
    exit 0 ;;
esac

# ------------------------------------------------------------------ cài đặt
apt-get install -y curl python3 >/dev/null 2>&1 || true
install -m 755 netops-watchdog.sh /usr/local/bin/netops-watchdog
install -m 644 netops-watchdog.service netops-watchdog.timer /etc/systemd/system/
mkdir -p /var/lib/netops-watchdog

if [ ! -f "$ENV" ]; then
  install -m 600 watchdog.env.example "$ENV"
  echo ">> Đã tạo $ENV"
fi
. "$ENV"

# Tự tìm chat id Telegram nếu đã có token mà chưa có chat id (cần nhắn trước 1 tin cho bot)
if [ -n "${TELEGRAM_BOT_TOKEN:-}" ] && [ -z "${TELEGRAM_CHAT_ID:-}" ]; then
  id=$(curl -fsS -m 15 "https://api.telegram.org/bot${TELEGRAM_BOT_TOKEN}/getUpdates" \
       | python3 -c 'import json,sys; r=json.load(sys.stdin)["result"]; print(r[-1]["message"]["chat"]["id"] if r else "")' 2>/dev/null || true)
  if [ -n "$id" ]; then sed -i "s#^TELEGRAM_CHAT_ID=.*#TELEGRAM_CHAT_ID=$id#" "$ENV"; echo ">> Tìm được Telegram chat id: $id"
  else echo "!! Chưa tìm được chat id: mở Telegram, nhắn 1 tin bất kỳ cho bot rồi chạy lại script."; fi
fi

if [ -z "${TELEGRAM_BOT_TOKEN:-}${DISCORD_WEBHOOK:-}" ] || [ -z "${SERVER1_HOST:-}" ]; then
  echo
  echo "!! Cần điền cấu hình rồi chạy lại script:"
  echo "   sudo nano $ENV     (SERVER1_HOST, TELEGRAM_BOT_TOKEN ...)"
  exit 0
fi

systemctl daemon-reload
systemctl enable --now netops-watchdog.timer
systemctl start netops-watchdog.service
sleep 1
echo ">> Lần kiểm tra đầu tiên:"
journalctl -u netops-watchdog.service -n 5 --no-pager | tail -n 3 || true
[ -f /var/www/netops-admin/status.json ] && cat /var/www/netops-admin/status.json && echo
send_test || true
echo
echo "Watchdog đang chạy mỗi 60 giây. Xem log: journalctl -u netops-watchdog -f"
