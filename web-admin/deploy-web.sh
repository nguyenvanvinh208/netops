#!/usr/bin/env bash
# Chạy trên Server 3 (web server):  ./web-admin/deploy-web.sh <domain-web-admin> [domain-api]
# Lần đầu: cài Nginx + certbot, cấu hình site, xin chứng chỉ HTTPS.
# Các lần sau: git pull rồi chép trang mới vào /var/www/netops-admin.
set -euo pipefail
cd "$(dirname "$0")/.."

DOMAIN="${1:?Cách dùng: ./web-admin/deploy-web.sh netops-admin.koreacentral.cloudapp.azure.com}"
API="${2:-https://netops-api.koreacentral.cloudapp.azure.com}"
WEBROOT=/var/www/netops-admin
SITE=/etc/nginx/sites-available/netops-admin

git pull --ff-only || true

# 1) Cài web server lần đầu
if ! command -v nginx >/dev/null; then
  sudo apt-get update -y
  sudo apt-get install -y nginx certbot python3-certbot-nginx
fi

# 2) Chép trang web
sudo mkdir -p "$WEBROOT"
sudo cp web-admin/index.html "$WEBROOT/"
sed "s#window.NETOPS_API = .*#window.NETOPS_API = '${API}';#" web-admin/config.js | sudo tee "$WEBROOT/config.js" >/dev/null
sudo chown -R www-data:www-data "$WEBROOT"

# 3) Cấu hình site (chỉ tạo lần đầu, để không mất phần HTTPS mà certbot đã thêm)
if [ ! -f "$SITE" ]; then
  sed -e "s#__DOMAIN__#${DOMAIN}#" -e "s#__API__#${API}#" web-admin/nginx/netops-admin.conf | sudo tee "$SITE" >/dev/null
  sudo ln -sf "$SITE" /etc/nginx/sites-enabled/netops-admin
  sudo rm -f /etc/nginx/sites-enabled/default
fi
sudo nginx -t
sudo systemctl reload nginx

# 4) HTTPS (Let's Encrypt) lần đầu
if ! sudo test -d "/etc/letsencrypt/live/${DOMAIN}"; then
  sudo certbot --nginx -d "$DOMAIN" --non-interactive --agree-tos --register-unsafely-without-email --redirect
fi

curl -fsS -o /dev/null "https://${DOMAIN}/" && echo "OK: https://${DOMAIN}" || echo "Chưa truy cập được, xem: sudo tail /var/log/nginx/netops-admin.error.log"
