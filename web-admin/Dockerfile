# Web Admin chạy trong container: bước 1 build React bằng Node, bước 2 chỉ giữ trang tĩnh trên Nginx nhỏ gọn.
# Máy chạy không cần cài Node. Địa chỉ API truyền bằng biến môi trường NETOPS_API lúc chạy (không phải build lại).

FROM node:20-alpine AS build
WORKDIR /src
COPY package.json ./
RUN npm install --no-audit --no-fund
COPY . .
RUN npm run build

FROM nginx:1.27-alpine
# template: Nginx tự thay ${NETOPS_API} khi khởi động (CSP connect-src)
COPY docker/default.conf.template /etc/nginx/templates/default.conf.template
# ghi /config.js từ biến NETOPS_API khi khởi động
COPY docker/40-netops-config.sh /docker-entrypoint.d/40-netops-config.sh
RUN chmod +x /docker-entrypoint.d/40-netops-config.sh && mkdir -p /run/netops-status
COPY --from=build /src/dist /usr/share/nginx/html
ENV NETOPS_API=https://netops-api.koreacentral.cloudapp.azure.com
EXPOSE 80
HEALTHCHECK --interval=30s --timeout=5s --retries=3 CMD wget -qO- http://127.0.0.1/healthz >/dev/null || exit 1
