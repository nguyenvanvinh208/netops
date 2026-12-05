#!/usr/bin/env bash
# DỰ PHÒNG – cài Web Admin thẳng lên máy (Nginx + certbot, không Docker).
# Cách chính hiện nay: bash web-admin/deploy-web.sh (chạy trong container).
# Chạy trên Server 3 (web server):  bash web-admin/deploy-web-host.sh <domain-web-admin> [địa-chỉ-api]
#   vd: bash web-admin/deploy-web.sh netops-admin.koreacentral.cloudapp.azure.com
# Lần đầu: cài Nginx + certbot + Node.js, cấu hình site, xin chứng chỉ HTTPS.
# Mỗi lần chạy: git pull -> npm install -> vite build -> chép dist/ vào /var/www/netops-admin.
set -euo pipefail
cd "$(dirname "$0")/.."

DOMAIN="${1:?Cách dùng: bash web-admin/deploy-web.sh netops-admin.koreacentral.cloudapp.azure.com [https://netops-api...]}"
API="${2:-https://netops-api.koreacentral.cloudapp.azure.com}"
WEBROOT=/var/www/netops-admin
SITE=/etc/nginx/sites-available/netops-admin

git pull --ff-only || true

# 1) Web server (lần đầu)
if ! command -v nginx >/dev/null; then
  sudo apt-get update -y
  sudo apt-get install -y nginx certbot python3-certbot-nginx
fi

# 2) Node.js >= 18 để build React (Vite). apt của Ubuntu 22.04 chỉ có Node 12 -> dùng NodeSource 20.x
NODE_MAJOR=$(node -v 2>/dev/null | sed 's/^v\([0-9]*\).*/\1/' || echo 0)
if [ "${NODE_MAJOR:-0}" -lt 18 ]; then
  echo ">> Cài Node.js 20..."
  sudo apt-get install -y ca-certificates curl gnupg
  curl -fsSL https://deb.nodesource.com/setup_20.x | sudo -E bash -
  sudo apt-get install -y nodejs
fi
echo ">> Node $(node -v), npm $(npm -v)"

# VM nhỏ (1 GB RAM) dễ hết bộ nhớ khi build -> tạo swap 1 GB nếu chưa có
if [ "$(swapon --show | wc -l)" -eq 0 ] && [ "$(free -m | awk '/Mem:/{print $2}')" -lt 1800 ]; then
  echo ">> Tạo swap 1 GB..."
  sudo fallocate -l 1G /swapfile && sudo chmod 600 /swapfile && sudo mkswap /swapfile && sudo swapon /swapfile
  grep -q '^/swapfile' /etc/fstab || echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab >/dev/null
fi

# 3) Build React app -> web-admin/dist
pushd web-admin >/dev/null
npm install --no-audit --no-fund
npm run build
popd >/dev/null

# 4) Chép bản build (xóa file cũ để không sót asset của bản trước)
sudo mkdir -p "$WEBROOT"
sudo find "$WEBROOT" -mindepth 1 ! -name status.json -delete      # giữ status.json của watchdog
sudo cp -r web-admin/dist/. "$WEBROOT/"
sed "s#window.NETOPS_API = .*#window.NETOPS_API = '${API}';#" web-admin/public/config.js | sudo tee "$WEBROOT/config.js" >/dev/null
sudo chown -R www-data:www-data "$WEBROOT"

# 5) Cấu hình site (chỉ tạo lần đầu, để không mất phần HTTPS certbot đã thêm)
if [ ! -f "$SITE" ]; then
  sed -e "s#__DOMAIN__#${DOMAIN}#" -e "s#__API__#${API}#" web-admin/nginx/netops-admin.conf | sudo tee "$SITE" >/dev/null
  sudo ln -sf "$SITE" /etc/nginx/sites-enabled/netops-admin
  sudo rm -f /etc/nginx/sites-enabled/default
fi
# Snippet cache: /assets/* có mã băm trong tên -> cache 1 năm; index.html luôn kiểm tra lại
sudo cp web-admin/nginx/netops-admin-assets.conf /etc/nginx/snippets/netops-admin-assets.conf
if ! sudo grep -q "netops-admin-assets.conf" "$SITE"; then
  sudo sed -i "0,/index index.html;/s//index index.html;\n    include snippets\/netops-admin-assets.conf;/" "$SITE"
fi
sudo nginx -t
sudo systemctl reload nginx

# 6) HTTPS (Let's Encrypt) lần đầu
if ! sudo test -d "/etc/letsencrypt/live/${DOMAIN}"; then
  sudo certbot --nginx -d "$DOMAIN" --non-interactive --agree-tos --register-unsafely-without-email --redirect
fi

# 7) Watchdog canh Server 1 (cài nếu chưa có; cập nhật script nếu đã cài)
if [ -f /etc/netops-watchdog.env ]; then
  sudo install -m 755 web-admin/watchdog/netops-watchdog.sh /usr/local/bin/netops-watchdog
else
  echo ">> Chưa cài watchdog. Cài bằng: sudo bash web-admin/watchdog/install-watchdog.sh"
fi

curl -fsS -o /dev/null "https://${DOMAIN}/" && echo "OK: https://${DOMAIN}" || echo "Chưa truy cập được, xem: sudo tail /var/log/nginx/netops-admin.error.log"
