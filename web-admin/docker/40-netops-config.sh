#!/bin/sh
# Chạy khi container khởi động: ghi địa chỉ API cho trang Web Admin.
set -e
API="${NETOPS_API%/}"
printf "// Sinh tự động khi khởi động container (biến NETOPS_API).\nwindow.NETOPS_API = '%s';\n" "$API" > /usr/share/nginx/html/config.js
echo "netops: config.js -> $API"
