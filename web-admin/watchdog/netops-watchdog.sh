#!/usr/bin/env bash
# =====================================================================================
# NetOps watchdog – chạy trên Server 3, kiểm tra Server 1 (API) TỪ BÊN NGOÀI mỗi phút.
#
# Vì sao cần: mọi giám sát của NetOps chạy trong API trên Server 1. Nếu Server 1 sập thì
# không còn ai báo động. Watchdog này nằm trên máy khác và gửi cảnh báo qua Telegram
# (kênh không đi qua Server 1). Server 1 vẫn giám sát Server 3 qua SSH -> 2 máy canh nhau.
#
# Mỗi lần chạy (systemd timer gọi mỗi 60 giây):
#   1. GET  $API_URL/health/ready   (200 = ổn, 503 = API sống nhưng DB/vòng giám sát hỏng)
#   2. Nếu không có phản hồi HTTP: dò cổng 443/22 của Server 1 -> phân biệt "máy chết" / "API chết"
#   3. Lỗi liên tiếp >= FAIL_THRESHOLD lần -> gửi cảnh báo; nhắc lại mỗi REMIND_MINUTES phút
#   4. (tùy chọn) lỗi >= HEAL_AFTER lần và VM còn SSH được -> tự chạy "docker compose up -d" trên Server 1
#   4b.(tùy chọn) vẫn lỗi -> gọi Azure: bật / khởi động lại máy ảo Server 1, sau đó redeploy sang host khác
#   5. Hồi phục -> gửi tin "đã hoạt động lại sau X phút"
#   6. Ghi status.json cho Web Admin hiển thị khi không gọi được API
# =====================================================================================
set -uo pipefail

ENV_FILE="${NETOPS_WATCHDOG_ENV:-/etc/netops-watchdog.env}"
[ -f "$ENV_FILE" ] && . "$ENV_FILE"

API_URL="${API_URL:-https://netops-api.koreacentral.cloudapp.azure.com}"
SERVER1_HOST="${SERVER1_HOST:-}"                  # IP/host Server 1 để chẩn đoán (cổng 443/22)
SERVER1_NAME="${SERVER1_NAME:-Server 1}"
FAIL_THRESHOLD="${FAIL_THRESHOLD:-3}"             # 3 lần x 60 giây = báo sau ~3 phút (tránh báo nhầm khi deploy)
REMIND_MINUTES="${REMIND_MINUTES:-30}"
TIMEOUT="${TIMEOUT:-10}"
TELEGRAM_BOT_TOKEN="${TELEGRAM_BOT_TOKEN:-}"
TELEGRAM_CHAT_ID="${TELEGRAM_CHAT_ID:-}"
DISCORD_WEBHOOK="${DISCORD_WEBHOOK:-}"
HEAL_SSH_KEY="${HEAL_SSH_KEY:-}"                  # bỏ trống = không tự khắc phục
HEAL_SSH_USER="${HEAL_SSH_USER:-azureuser}"
HEAL_AFTER="${HEAL_AFTER:-5}"
STATUS_FILE="${STATUS_FILE:-/var/www/netops-admin/status.json}"
# Tự bật lại / redeploy máy ảo Server 1 qua Azure (Managed Identity của Server 3 hoặc Service Principal)
AZURE_VM="${AZURE_VM:-}"                          # tên máy ảo Server 1 trên Azure; trống = không dùng
AZURE_SUBSCRIPTION_ID="${AZURE_SUBSCRIPTION_ID:-}" # trống = đọc từ metadata của Server 3
AZURE_RESOURCE_GROUP="${AZURE_RESOURCE_GROUP:-}"
AZURE_CLIENT_ID="${AZURE_CLIENT_ID:-}"            # trống = Managed Identity
AZURE_CLIENT_SECRET="${AZURE_CLIENT_SECRET:-}"
AZURE_TENANT_ID="${AZURE_TENANT_ID:-}"
AZ_RESTART_AFTER="${AZ_RESTART_AFTER:-4}"         # lần lỗi liên tiếp (phút) trước khi bật/khởi động lại máy
AZ_REDEPLOY_AFTER="${AZ_REDEPLOY_AFTER:-12}"      # phút chờ sau khởi động lại trước khi redeploy
AZ_UP_RESTART_AFTER="${AZ_UP_RESTART_AFTER:-20}"  # máy ảo VẪN SỐNG (còn trả HTTP / mở cổng) mà API lỗi: chỉ khởi động lại
                                                  # máy sau ngần này phút – tránh reboot nhầm khi máy đang bận hoặc đang deploy
STATE_DIR="${STATE_DIR:-/var/lib/netops-watchdog}"
STATE_FILE="$STATE_DIR/state"

mkdir -p "$STATE_DIR"
exec 9>"$STATE_DIR/lock"
flock -n 9 || exit 0                              # lần chạy trước chưa xong thì bỏ qua

now=$(date +%s)
log() { echo "[watchdog] $*"; }
fmt_time() { TZ="${DISPLAY_TZ:-Asia/Ho_Chi_Minh}" date -d "@$1" '+%H:%M %d/%m/%Y'; }
fmt_dur() { local s=$1; if [ "$s" -lt 60 ]; then echo "${s} giây"; elif [ "$s" -lt 3600 ]; then echo "$((s/60)) phút"; else echo "$((s/3600)) giờ $((s%3600/60)) phút"; fi; }
json_str() { python3 -c 'import json,sys; print(json.dumps(sys.argv[1]))' "$1"; }

notify() {   # $1 = nội dung
  local text="$1" sent=0
  if [ -n "$TELEGRAM_BOT_TOKEN" ] && [ -n "$TELEGRAM_CHAT_ID" ]; then
    curl -fsS -m 15 -X POST "https://api.telegram.org/bot${TELEGRAM_BOT_TOKEN}/sendMessage" \
      --data-urlencode "chat_id=${TELEGRAM_CHAT_ID}" --data-urlencode "text=${text}" \
      --data-urlencode "disable_web_page_preview=true" >/dev/null && sent=1 || log "gửi Telegram thất bại"
  fi
  if [ -n "$DISCORD_WEBHOOK" ]; then
    curl -fsS -m 15 -H 'Content-Type: application/json' -d "{\"content\":$(json_str "$text")}" "$DISCORD_WEBHOOK" >/dev/null && sent=1 || log "gửi Discord thất bại"
  fi
  [ "$sent" = 1 ] || log "chưa cấu hình kênh thông báo (TELEGRAM_* hoặc DISCORD_WEBHOOK)"
}

# ------------------------------------------------------------------ đọc trạng thái lần trước
STATE=ok; FAILS=0; SINCE=0; LAST_ALERT=0; ALERTED=0; HEALED=0; AZ_LEVEL=0; AZ_AT=0
[ -f "$STATE_FILE" ] && . "$STATE_FILE"

# ------------------------------------------------------------------ 1. kiểm tra API
body=$(curl -sS -m "$TIMEOUT" -o - -w '\n%{http_code}' "$API_URL/health/ready" 2>&1)
code=$(echo "$body" | tail -n1)
body=$(echo "$body" | sed '$d')

detail=""
if [ "$code" = "200" ]; then
  result=ok
elif [ "$code" = "503" ]; then
  result=degraded
  db_ok=$(echo "$body" | python3 -c 'import json,sys; print(json.load(sys.stdin)["database"]["ok"])' 2>/dev/null || echo "?")
  mon_ok=$(echo "$body" | python3 -c 'import json,sys; print(json.load(sys.stdin)["monitor"]["ok"])' 2>/dev/null || echo "?")
  [ "$db_ok" = "False" ] && detail="API không kết nối được database."
  [ "$mon_ok" = "False" ] && detail="${detail} Vòng giám sát của API bị treo (không cập nhật số liệu)."
  [ -z "$detail" ] && detail="API báo trạng thái degraded."
else
  result=down
  case "$code" in
    000) detail="Không kết nối được tới API (hết thời gian chờ hoặc từ chối kết nối)." ;;
    502|504) detail="Caddy trên ${SERVER1_NAME} còn chạy nhưng container API không phản hồi (HTTP $code)." ;;
    *) detail="API trả mã HTTP $code." ;;
  esac
fi

# ------------------------------------------------------------------ 2. chẩn đoán máy Server 1
vm="unknown"
port_open() { timeout 5 bash -c "</dev/tcp/$1/$2" 2>/dev/null; }
if [ "$result" != ok ]; then
  if [ "$code" != "000" ]; then
    vm="up"        # có phản hồi HTTP (Caddy/API) -> máy ảo chắc chắn còn chạy
  elif [ -n "$SERVER1_HOST" ]; then
    # không có phản hồi HTTP: thử cổng 443 rồi 22 (cổng 22 có thể bị NSG chặn với IP Server 3)
    if port_open "$SERVER1_HOST" 443 || port_open "$SERVER1_HOST" 22; then
      vm="up";   detail="${detail} Máy ảo vẫn mở cổng mạng -> lỗi nằm ở Docker/Caddy/API, không phải máy chết."
    else
      vm="down"; detail="${detail} Máy ảo không phản hồi cổng 443 và 22 -> có thể VM bị tắt, treo hoặc mất mạng (kiểm tra Azure Portal)."
    fi
  fi
fi

# ------------------------------------------------------------------ 3. cập nhật trạng thái + báo động
if [ "$result" = ok ]; then
  if [ "$ALERTED" = 1 ]; then
    notify "[NetOps] ĐÃ HOẠT ĐỘNG LẠI
${SERVER1_NAME} / API phản hồi bình thường lúc $(fmt_time "$now").
Thời gian sự cố: $(fmt_dur $((now - SINCE))) (từ $(fmt_time "$SINCE"))."
    log "hồi phục sau $((now - SINCE)) giây"
  fi
  STATE=ok; FAILS=0; SINCE=0; LAST_ALERT=0; ALERTED=0; HEALED=0; AZ_LEVEL=0; AZ_AT=0
else
  [ "$FAILS" -eq 0 ] && SINCE=$now
  FAILS=$((FAILS + 1)); STATE=$result
  log "lỗi lần $FAILS: $detail"

  if [ "$FAILS" -ge "$FAIL_THRESHOLD" ] && [ "$ALERTED" = 0 ]; then
    notify "[NetOps] SỰ CỐ ${SERVER1_NAME}
$detail
Bắt đầu: $(fmt_time "$SINCE") · đã lỗi $FAILS lần kiểm tra liên tiếp.
Kiểm tra: $API_URL/health/ready
(watchdog chạy trên Server 3)"
    ALERTED=1; LAST_ALERT=$now
  elif [ "$ALERTED" = 1 ] && [ $((now - LAST_ALERT)) -ge $((REMIND_MINUTES * 60)) ]; then
    notify "[NetOps] VẪN CÒN SỰ CỐ ${SERVER1_NAME} – đã $(fmt_dur $((now - SINCE)))
$detail"
    LAST_ALERT=$now
  fi

  # ---------------------------------------------------------------- 4. tự khắc phục (tùy chọn)
  if [ -n "$HEAL_SSH_KEY" ] && [ "$vm" = up ] && [ "$FAILS" -ge "$HEAL_AFTER" ] && [ "$HEALED" = 0 ]; then
    log "thử khởi động lại Docker Compose trên ${SERVER1_NAME}"
    # Phía Server 1, key này bị giới hạn bằng command="..." trong authorized_keys:
    # chỉ chạy được đúng lệnh "docker compose up -d", không mở được shell.
    out=$(ssh -i "$HEAL_SSH_KEY" -o BatchMode=yes -o ConnectTimeout=10 -o StrictHostKeyChecking=accept-new \
          "${HEAL_SSH_USER}@${SERVER1_HOST}" 2>&1 | tail -n 8)
    rc=$?
    HEALED=1
    notify "[NetOps] Watchdog đã chạy 'docker compose up -d' trên ${SERVER1_NAME} ($( [ $rc = 0 ] && echo 'thành công' || echo "lỗi $rc")).
${out}"
  fi
fi

# ------------------------------------------------------------------ 4b. sửa ở tầng máy ảo (Azure)
az_token() {
  if [ -z "$AZURE_CLIENT_ID" ]; then
    curl -fsS -m 10 -H Metadata:true "http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=https%3A%2F%2Fmanagement.azure.com%2F"
  else
    curl -fsS -m 15 -X POST "https://login.microsoftonline.com/${AZURE_TENANT_ID}/oauth2/v2.0/token" \
      --data-urlencode grant_type=client_credentials --data-urlencode "client_id=${AZURE_CLIENT_ID}" \
      --data-urlencode "client_secret=${AZURE_CLIENT_SECRET}" --data-urlencode scope=https://management.azure.com/.default
  fi | python3 -c 'import json,sys; print(json.load(sys.stdin)["access_token"])'
}
az_meta() {   # subscription / resource group của chính Server 3 (thường cùng với Server 1)
  curl -fsS -m 3 -H Metadata:true "http://169.254.169.254/metadata/instance/compute?api-version=2021-02-01" \
    | python3 -c "import json,sys; print(json.load(sys.stdin)['$1'])"
}
az_vm() {     # $1 = "" (đọc trạng thái) | start | restart | redeploy
  local sub="${AZURE_SUBSCRIPTION_ID:-$(az_meta subscriptionId)}" rg="${AZURE_RESOURCE_GROUP:-$(az_meta resourceGroupName)}" tok
  tok=$(az_token) || return 1
  local base="https://management.azure.com/subscriptions/${sub}/resourceGroups/${rg}/providers/Microsoft.Compute/virtualMachines/${AZURE_VM}"
  if [ -z "$1" ]; then
    curl -fsS -m 20 -H "Authorization: Bearer $tok" "${base}/instanceView?api-version=2024-03-01" \
      | python3 -c 'import json,sys; s=[x["code"] for x in json.load(sys.stdin).get("statuses",[]) if x["code"].startswith("PowerState/")]; print(s[0].split("/")[1] if s else "unknown")'
  else
    curl -fsS -m 30 -o /dev/null -w '%{http_code}' -X POST -H "Authorization: Bearer $tok" -H 'Content-Length: 0' "${base}/$1?api-version=2024-03-01"
  fi
}

if [ "$result" != ok ] && [ -n "$AZURE_VM" ]; then
  mins_since_level=$(( (now - AZ_AT) / 60 ))
  # Máy ảo không phản hồi gì (tắt/treo/mất mạng) -> bật/khởi động lại sau AZ_RESTART_AFTER phút.
  # Máy ảo còn sống (CPU bận, đang deploy, container lỗi...) -> khởi động lại cả máy là quá tay:
  # chờ lâu hơn (AZ_UP_RESTART_AFTER) để deploy/tải nặng kịp xong và để HEAL (docker compose up) làm trước.
  az_due=0
  if [ "$vm" != up ] && [ "$FAILS" -ge "$AZ_RESTART_AFTER" ]; then az_due=1; fi
  if [ "$vm" = up ] && [ "$FAILS" -ge "$AZ_UP_RESTART_AFTER" ]; then az_due=1; fi
  if [ "$AZ_LEVEL" -eq 0 ] && [ "$az_due" = 1 ]; then
    power=$(az_vm "" 2>/dev/null || echo "error")
    case "$power" in
      deallocated|stopped) op=start ;;
      running|unknown)     op=restart ;;
      starting|stopping|deallocating) op="" ;;            # Azure đang tự xử lý -> chờ lượt sau
      *) op=""; log "không đọc được máy ảo $AZURE_VM qua Azure (quyền Managed Identity?)" ;;
    esac
    if [ -n "$op" ]; then
      code_az=$(az_vm "$op" 2>/dev/null || echo "000")
      AZ_LEVEL=1; AZ_AT=$now
      notify "[NetOps] Watchdog: gửi lệnh ${op} cho máy ảo ${AZURE_VM} (đang ${power}) – HTTP ${code_az}.
${SERVER1_NAME} lỗi từ $(fmt_time "$SINCE")."
    fi
  elif [ "$AZ_LEVEL" -eq 1 ] && [ "$mins_since_level" -ge "$AZ_REDEPLOY_AFTER" ]; then
    code_az=$(az_vm redeploy 2>/dev/null || echo "000")
    AZ_LEVEL=2; AZ_AT=$now
    notify "[NetOps] Watchdog: khởi động lại không giúp được sau ${AZ_REDEPLOY_AFTER} phút -> redeploy ${AZURE_VM} sang host khác (HTTP ${code_az}).
Nếu vẫn lỗi: kiểm tra Boot diagnostics / Serial console trên Azure Portal."
  fi
fi

cat > "$STATE_FILE" <<EOF
STATE=$STATE
FAILS=$FAILS
SINCE=$SINCE
LAST_ALERT=$LAST_ALERT
ALERTED=$ALERTED
HEALED=$HEALED
AZ_LEVEL=$AZ_LEVEL
AZ_AT=$AZ_AT
EOF

# ------------------------------------------------------------------ 5. status.json cho Web Admin
if [ -d "$(dirname "$STATUS_FILE")" ]; then
  tmp=$(mktemp)
  cat > "$tmp" <<EOF
{"state":"$STATE","checkedAt":$now,"since":$SINCE,"fails":$FAILS,"alerted":$( [ "$ALERTED" = 1 ] && echo true || echo false ),"vm":"$vm","httpCode":"$code","detail":$(json_str "$detail"),"target":$(json_str "$SERVER1_NAME")}
EOF
  chmod 644 "$tmp" && mv "$tmp" "$STATUS_FILE"
fi
exit 0
