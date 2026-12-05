#!/usr/bin/env bash
# Chạy trên Server 3 (web server):  bash web-admin/deploy-web.sh <domain-web-admin> [địa-chỉ-api]
#   vd: bash web-admin/deploy-web.sh netops-admin.koreacentral.cloudapp.azure.com
#
# Web Admin chạy trong container (Nginx) sau Caddy (HTTPS tự động) – giống cách Server 1 chạy API.
# Lần đầu: cài Docker, tắt Nginx/certbot đang cài thẳng trên máy (bản cũ) để nhường cổng 80/443.
# Mỗi lần chạy: git pull -> build image mới -> thay container (vài giây gián đoạn).
# Bản cài thẳng lên máy (không Docker) vẫn còn: web-admin/deploy-web-host.sh
set -euo pipefail
cd "$(dirname "$0")/.."

DOMAIN="${1:?Cách dùng: bash web-admin/deploy-web.sh netops-admin.koreacentral.cloudapp.azure.com [https://netops-api...]}"
API="${2:-https://netops-api.koreacentral.cloudapp.azure.com}"
COMPOSE="docker compose -p netops-web -f web-admin/docker-compose.web.yml"

git pull --ff-only || true

# 1) Docker (lần đầu)
if ! command -v docker >/dev/null; then
  echo ">> Cài Docker..."
  curl -fsSL https://get.docker.com | sudo sh
fi
# cho user SSH (NetOps giám sát Server 3 qua user này) dùng docker không cần sudo
if ! id -nG "$USER" | grep -qw docker; then sudo usermod -aG docker "$USER"; fi

# 2) Chuyển từ bản cũ: Nginx + certbot cài thẳng trên máy -> tắt để nhường cổng 80/443 cho Caddy
if systemctl is-active --quiet nginx 2>/dev/null; then
  echo ">> Tắt Nginx đang chạy trên máy (Web Admin chuyển vào container)..."
  sudo systemctl disable --now nginx
fi
if systemctl list-unit-files 2>/dev/null | grep -q '^certbot.timer'; then
  sudo systemctl disable --now certbot.timer || true     # Caddy tự gia hạn chứng chỉ
fi

# 3) Thư mục status.json của watchdog (gắn chỉ-đọc vào container)
sudo mkdir -p /var/www/netops-admin

# 4) Build + chạy
export WEB_DOMAIN="$DOMAIN" NETOPS_API="$API"
echo ">> Build image Web Admin và khởi động container..."
sudo -E $COMPOSE up -d --build --remove-orphans
sudo docker image prune -f >/dev/null || true

# 5) Chờ container web khỏe
for i in $(seq 1 30); do
  st=$(sudo docker inspect -f '{{.State.Health.Status}}' netops-web-web-1 2>/dev/null || echo starting)
  [ "$st" = healthy ] && break
  sleep 2
done
echo ">> Container:"
sudo docker ps --filter "label=com.docker.compose.project=netops-web" --format 'table {{.Names}}\t{{.Status}}' || true

# 6) Watchdog (systemd, ngoài Docker) – cập nhật script nếu đã cài
if [ -f /etc/netops-watchdog.env ]; then
  sudo install -m 755 web-admin/watchdog/netops-watchdog.sh /usr/local/bin/netops-watchdog
else
  echo ">> Chưa cài watchdog. Cài bằng: sudo bash web-admin/watchdog/install-watchdog.sh"
fi

# 7) Kiểm tra qua HTTPS (lần đầu Caddy cần ~10–30 giây để xin chứng chỉ)
for i in $(seq 1 12); do
  if curl -fsS -o /dev/null "https://${DOMAIN}/"; then echo "OK: https://${DOMAIN}"; exit 0; fi
  sleep 5
done
echo "Chưa truy cập được https://${DOMAIN}. Xem log: sudo docker logs netops-web-caddy-1 --tail 50"
