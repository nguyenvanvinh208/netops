# NetOps – Hướng dẫn triển khai bản cuối kì

Bản này hoàn thiện mọi tính năng trong sơ đồ "Final term – new": realtime SignalR, metrics lịch sử,
cảnh báo, auto-healing, quản lý container/image/deploy, live logs, database tracker, backup/restore
(Azure Blob), SSH key manager, RBAC + audit log, cài đặt người dùng. App Android đã nối toàn bộ màn hình
vào API thật (không còn dữ liệu mẫu).

> **Lưu ý:** code được viết khi không có .NET SDK / Android SDK để build thử. Lần build đầu trên máy bạn
> có thể gặp vài lỗi biên dịch nhỏ (thiếu `using`, sai tên hàm thư viện). Đọc kỹ thông báo lỗi, phần lớn
> sửa trong 1 dòng.

---

## 1. Chép code vào repo

Giải nén, chép đè 4 mục sau vào repo `netops` của bạn (giữ nguyên `.git`):

```
backend/   android/   docs/   docker-compose.yml   .env.example
```

Rồi build thử trên máy:

```bash
cd backend/NetOps.Api
dotnet build                 # phải ra "Build succeeded"
```

Android: mở thư mục `android/` bằng Android Studio → Sync Gradle → Build ▸ Make Project.
Không cần thêm thư viện mới (SignalR viết bằng OkHttp WebSocket có sẵn trong Retrofit).

## 2. Chuẩn bị Server 2 (database)

1. User SSH (vd `azureuser`) phải chạy được `docker` không cần sudo, **trên cả 2 server**:
   ```bash
   sudo usermod -aG docker azureuser   # đăng xuất, đăng nhập lại
   ```
2. Tên container phải khớp `.env`: `postgres` và `sql-server` (`docker ps` để xem).
3. SQL Server: tạo database dùng để demo backup (hoặc đổi `MSSQL_DATABASE` thành DB bạn đã có):
   ```bash
   docker exec -it sql-server /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -Q "CREATE DATABASE NetOpsDemo"
   ```
4. Server 2 cần có `curl` (Ubuntu có sẵn) để upload backup lên Azure Blob.

## 3. Azure

**Blob Storage (backup):**
1. Storage account → Containers → tạo container `backups` (Private).
2. Container `backups` → *Shared access tokens* → Permissions: **Read, Add, Create, Write, Delete, List**,
   hạn 1 năm → *Generate SAS token and URL* → copy **Blob SAS URL** vào `BACKUP_BLOB_SAS_URL`.

**Container Registry (tùy chọn, cho màn Images / Deploy):**
1. ACR → *Access keys* → bật **Admin user** → điền `ACR_LOGIN_SERVER`, `ACR_USERNAME`, `ACR_PASSWORD`.
2. Trên **mỗi server** đăng nhập 1 lần để `docker pull` được image riêng:
   ```bash
   docker login <ten>.azurecr.io -u <username>
   ```
Không có ACR thì màn Images vẫn chạy (đọc `docker images` trên các server).

## 4. Deploy lên Server 1

```bash
cp .env.example .env      # điền giá trị thật (xem chú thích trong file)
./deploy.sh
```

Khi API khởi động lần đầu:
- Migration `OpsFeatures` tự tạo các bảng mới (Alerts, HealingEvents, Backups, SshKeys, AuditLogs...).
- Nếu bảng Users trống và có `ADMIN_EMAIL`/`ADMIN_PASSWORD` thì tự tạo tài khoản Admin.
- `MonitorWorker` bắt đầu đo server mỗi 20 giây; `BackupWorker` tạo lịch backup mặc định (02:00 / 03:00 UTC).

Kiểm tra log: `docker compose logs -f api`.

## 5. Kiểm thử nhanh bằng Postman

Import `docs/postman/NetOps API.postman_collection.json` + environment → chạy **Login** (tự lưu token) → thử
các thư mục: Servers, Containers, Images, Alerts, Auto-Healing, Database & Backup, SSH Keys, Admin.

Kịch bản demo auto-healing:
1. Trên Server 2: `docker kill sql-server` (giả lập crash).
2. Trong ≤ 20 giây: app hiện cảnh báo *"sql-server stopped unexpectedly"*, rồi auto-healing `docker start`
   lại, cảnh báo tự chuyển *Resolved*, màn Auto-healing có dòng *"Container started … recovered in Xs"*.
3. Bấm **Stop** trong app → container dừng và **không** bị bật lại (Desired = Stopped).

## 6. Danh sách API mới

| Nhóm | Endpoint |
|---|---|
| Servers | `GET api/Servers`, `GET api/Servers/{id}/metrics?range=1h\|24h\|7d\|30d` |
| Containers | `GET api/Containers`, `GET api/Containers/{sid}/{name}`, `GET …/logs`, `POST …/{start\|stop\|restart}`, `PUT …/policy`, `POST api/Containers/deploy`, `DELETE api/Containers/{sid}/{name}` |
| Images | `GET api/Images?refresh=true` |
| Alerts | `GET api/Alerts?filter=`, `GET api/Alerts/{id}`, `POST …/ack`, `POST …/resolve` |
| Healing | `GET api/Healing`, `GET api/Healing/policies`, `GET api/Healing/rules` |
| Database | `GET api/Databases`, `GET/POST api/Databases/{key}/backups`, `GET/PUT api/Databases/{key}/schedule` |
| Backups | `POST api/Backups/{id}/restore`, `GET api/Backups/{id}/download`, `DELETE api/Backups/{id}` |
| SSH keys | `GET api/SshKeys`, `POST api/SshKeys`, `DELETE api/SshKeys/{id}` |
| Profile | `GET api/Profile/me`, `PUT api/Profile/update`, `PUT api/Profile/settings` |
| Admin | `GET api/Admin/users`, `PUT/DELETE api/Admin/users/{id}`, `GET api/Admin/audit`, `GET api/Admin/stats` |
| Realtime | WebSocket `wss://<domain>/hubs/netops?access_token=<JWT>` – sự kiện `metrics`, `alert`, `healing`, `backup`, `container`, `log`; hàm `StartLogs`, `StopLogs`, `RunCommand` |

## 7. Phân quyền (RBAC)

| Vai trò | Được làm |
|---|---|
| **Admin** | Mọi thứ: restore, đổi lịch backup, upload/thu hồi SSH key, quản lý user, xem audit log, xóa container/backup |
| **Operator** | Start/Stop/Restart/Deploy container, bật/tắt auto-heal, trigger backup, tải backup, chạy lệnh terminal |
| **Viewer** | Chỉ xem (nút thao tác trên app bị mờ) |

Mọi thao tác thay đổi hệ thống đều ghi vào bảng `AuditLogs` (ai, lúc nào, làm gì, kết quả).

## 8. Các file chính đã thêm / sửa

**Backend** (`backend/NetOps.Api`)
- `Services/SshRunner.cs` – SSH dùng chung (timeout, streaming log, SFTP).
- `Services/MonitorWorker.cs` – BackgroundService: đo → lưu mẫu → cảnh báo → auto-healing → realtime.
- `Services/AlertEngine.cs`, `Services/HealingService.cs` – luật cảnh báo, vòng lặp đối chiếu auto-healing.
- `Services/BackupService.cs`, `Services/BackupWorker.cs` – pg_dump / BACKUP DATABASE, Azure Blob, lịch, retention.
- `Services/RegistryService.cs`, `Services/TerminalService.cs`, `Services/AuditService.cs`, `Services/MonitorState.cs`.
- `Hubs/NetOpsHub.cs` – SignalR hub + live logs.
- Controllers mới: `Servers`, `Images`, `Alerts`, `Healing`, `Databases` (+ `Backups`), `SshKeys`, `Admin`.
- `Models/OpsModels.cs`, `Migrations/20261203120000_OpsFeatures.cs` (+ snapshot).

**Android** (`android/app/src/main/java/com/example/netops`)
- `net/Realtime.java` – client SignalR (WebSocket, tự kết nối lại, tự refresh JWT).
- `net/ApiService.java`, `net/Models.java`, `net/ApiClient.java` (tự gắn JWT), `Net.java`, `Fmt.java`.
- Tất cả Fragment dùng API thật; `Data.java` chỉ còn hằng số giao diện.

## 9. Web Admin – React SPA trên web server Nginx (Server 3)

Web Admin viết bằng **React 19 + Vite** (`web-admin/`), build ra trang tĩnh và chạy trên **web server Nginx** của một VM riêng
(**Server 3**), tách khỏi Server 1/2. Mọi thao tác gọi REST API của Backend C# trên Server 1 (HTTPS + JWT), nên backend bật
**CORS** cho domain của Server 3.

```
Trình duyệt ──HTTPS──► Server 3: Nginx (React build) ──REST HTTPS + JWT──► Server 1: Backend C# ──SSH──► Server 1/2/3
```

### Đối chiếu tiêu chí chấm
| Tiêu chí | Đáp ứng |
|---|---|
| Front-end dùng React/Angular/Vue | React 19 + Vite, component tái sử dụng (DataTable, Modal, Chart, Topology) |
| Thống kê (chart, sơ đồ, hợp lý) | Trang **Thống kê**: KPI có định nghĩa (độ sẵn sàng, MTTR, tỉ lệ phục hồi, tỉ lệ sao lưu), biểu đồ đường CPU/RAM theo server có ngưỡng, cột chồng theo ngày, vành khuyên phân bố, top N, bảng so sánh server (TB/P95/đỉnh), mục **Kiểm tra tính hợp lý** đối chiếu chéo số liệu, xuất CSV. Trang **Tổng quan** có **sơ đồ hệ thống** vẽ từ dữ liệu thật |
| CRUD trên bảng/collection | Người dùng (C/R/U/D + đặt lại mật khẩu, khóa, chi tiết), SSH key (C/R/U/D), Lịch sao lưu (C/R/U/D), Bản sao lưu (C/R/D + tải, khôi phục), Cảnh báo (R/U/D), Chính sách tự phục hồi (R/U/D), Nhật ký (R + CSV) |
| Chuyên nghiệp | Tìm kiếm không dấu, sắp xếp, phân trang, chọn nhiều dòng; xác nhận gõ chữ cho thao tác nguy hiểm; chặn tự khóa/xóa mình và Admin cuối; refresh token, tự đăng xuất sau 30 phút; Ctrl+K; giao diện Sáng / Tối / Theo hệ thống |

### Cấu trúc
- `web-admin/src/lib` – gọi API (JWT, refresh, timeout), định dạng, hook (router, theme, tải dữ liệu)
- `web-admin/src/components` – DataTable, Modal/Confirm/Toast, biểu đồ d3, sơ đồ Topology
- `web-admin/src/pages` – Dashboard, Analytics, Users, Keys, Alerts, Backups, Healing, Audit
- `web-admin/public/config.js` – địa chỉ API (deploy-web.sh tự ghi)
- `web-admin/nginx/*` – site Nginx (header bảo mật, gzip, SPA, cache asset)
- `web-admin/deploy-web.sh` – cài Nginx + Node 20 + certbot, build, chép `dist/` vào `/var/www/netops-admin`

Chạy thử trên máy: `cd web-admin && npm install && npm run dev` (sửa `public/config.js` trỏ tới API).

### API mới cho Web Admin (chỉ Admin)
| Method | Endpoint | Mục đích |
|---|---|---|
| GET | `/api/Admin/users`, `/api/Admin/users/{id}` | Danh sách / chi tiết (thiết bị, hoạt động) |
| POST | `/api/Admin/users` | Thêm người dùng |
| PUT | `/api/Admin/users/{id}` | Sửa email, tên, vai trò, khóa |
| POST | `/api/Admin/users/{id}/password` | Đặt lại mật khẩu |
| DELETE | `/api/Admin/users/{id}` | Xóa người dùng |
| GET | `/api/Admin/audit?skip&take&action&email&success&from&to` | Nhật ký có lọc + phân trang |
| GET | `/api/Admin/backups`, `/api/Admin/schedules` | Danh sách sao lưu, lịch của mọi DB |
| GET | `/api/Admin/analytics?days=7..90` | Số liệu trang Thống kê |
| PUT / DELETE | `/api/SshKeys/{id}`, DELETE `/api/SshKeys/{id}/record` | Sửa tên/hạn key, xóa bản ghi key đã thu hồi |
| DELETE | `/api/Alerts/{id}` | Xóa cảnh báo đã đóng |
| DELETE | `/api/Databases/{key}/schedule` | Xóa lịch sao lưu |
| PUT / DELETE | `/api/Healing/policies/{id}` | Sửa / xóa chính sách tự phục hồi |

### Triển khai
1. **Tạo VM** (đã làm): Ubuntu, size B1s, tên `netops-web`, mở cổng 22/80/443, DNS `netops-admin`.
2. SSH vào Server 3:
   ```bash
   cd netops
   bash web-admin/deploy-web.sh netops-admin.koreacentral.cloudapp.azure.com
   ```
   Lần đầu script tự cài Node.js 20 và tạo swap 1 GB (VM 1 GB RAM) rồi build; mất khoảng 2–4 phút.
3. Trên **Server 1**: `.env` có `ADMIN_ORIGIN=https://netops-admin.koreacentral.cloudapp.azure.com` → `./deploy.sh`.
4. Mở `https://netops-admin.koreacentral.cloudapp.azure.com` → đăng nhập Admin.

Cập nhật sau này: push code → trên Server 3 chạy lại lệnh ở bước 2.

### Web Admin chạy trong container (cách hiện tại)
`deploy-web.sh` chạy Web Admin bằng Docker, giống cách Server 1 chạy API:
```
Server 3:  caddy (HTTPS tự động, cổng 80/443)  ──►  web (Nginx + bản build React)
           watchdog (systemd, NGOÀI Docker – vẫn sống khi Docker hỏng) ──ghi──► /var/www/netops-admin/status.json ──(gắn chỉ-đọc)──► web
```
- Image build 2 bước (`web-admin/Dockerfile`): Node build React → chỉ chép trang tĩnh vào `nginx:alpine`. Máy không cần cài Node.
- Địa chỉ API truyền bằng biến `NETOPS_API` lúc chạy (container tự ghi `config.js` và CSP), không phải build lại.
- Lần đầu script tự cài Docker, tắt Nginx/certbot cài thẳng trên máy để nhường cổng 80/443; Caddy tự xin chứng chỉ mới.
- Vì là container, NetOps giám sát được Web Admin như mọi ứng dụng khác: tự phục hồi khi chết, tự cài lại khi bị xóa, xem log trên app.
- Lệnh hữu ích: `sudo docker compose -p netops-web -f web-admin/docker-compose.web.yml ps` · `sudo docker logs netops-web-caddy-1 --tail 50`.
- Muốn quay về cách cài thẳng lên máy: `sudo docker compose -p netops-web -f web-admin/docker-compose.web.yml down` rồi `bash web-admin/deploy-web-host.sh <domain>`.

## 10. Watchdog – Server 3 canh chừng Server 1

**Vấn đề:** mọi giám sát chạy trong API trên Server 1. Nếu Server 1 sập thì không còn ai báo động.
**Cách giải:** Server 3 chạy một watchdog nhỏ (systemd timer, mỗi 60 giây) kiểm tra Server 1 **từ bên ngoài** và báo qua
**Telegram**, một kênh không đi qua Server 1. Server 1 vẫn giám sát Server 3 qua SSH, nên hai máy canh lẫn nhau.

```
Server 3 (watchdog) ──HTTPS /health/ready──► Server 1 (Caddy → API → DB)
        │  lỗi 3 lần liên tiếp
        ├──► Telegram (điện thoại)      ├──► status.json → băng cảnh báo trên Web Admin
        └──► (tùy chọn) SSH giới hạn lệnh: docker compose up -d
```

- `GET /health/ready` (API mới): 200 nếu database kết nối được và vòng giám sát còn chạy; 503 nếu không.
- Chẩn đoán: có phản hồi HTTP 502 → Caddy sống, container API chết; không có phản hồi → dò cổng 443/22 để biết máy ảo còn sống không.
- Không spam: báo sau 3 lần lỗi (~3 phút, tránh báo nhầm lúc deploy), nhắc lại mỗi 30 phút, báo khi hồi phục kèm thời gian sự cố.
- Web Admin đọc `status.json` (cùng web server) nên vẫn hiện được sự cố dù API đã sập.

### Cài đặt
1. Telegram: mở **@BotFather** → `/newbot` → đặt tên → copy **token**. Mở bot vừa tạo, bấm **Start**, nhắn một tin bất kỳ.
2. Trên Server 3:
   ```bash
   cd netops && git pull
   sudo bash web-admin/watchdog/install-watchdog.sh      # lần đầu: tạo /etc/netops-watchdog.env
   sudo nano /etc/netops-watchdog.env                     # điền SERVER1_HOST (IP Server 1) và TELEGRAM_BOT_TOKEN
   sudo bash web-admin/watchdog/install-watchdog.sh      # tự tìm chat id, bật timer, gửi tin nhắn thử
   ```
3. Thử: trên Server 1 chạy `docker stop netops-api-1` → khoảng 3 phút sau Telegram báo sự cố, Web Admin hiện băng đỏ →
   `docker start netops-api-1` → Telegram báo "đã hoạt động lại".

### Tự khắc phục (tùy chọn)
`sudo bash web-admin/watchdog/install-watchdog.sh --setup-heal` tạo key riêng và in ra 1 lệnh để dán trên Server 1.
Key bị giới hạn bằng `command="..."` trong `authorized_keys`: chỉ chạy được `docker compose up -d`, không mở được shell.
Sau 5 lần lỗi (máy ảo còn sống), watchdog tự chạy lệnh đó một lần cho mỗi sự cố.

Lệnh hữu ích: `journalctl -u netops-watchdog -f` (xem log) · `systemctl list-timers netops-watchdog.timer` · `--test` (gửi tin thử) · `--uninstall`.

## 11. Tự sửa hạ tầng (auto-remediation) + cảnh báo nền không dùng Firebase

### 11.1 Hệ thống làm được gì
| Sự cố | Hệ thống tự làm | Thời gian mặc định |
|---|---|---|
| Container chết / lỗi health check | Khởi động lại (tự phục hồi, mục 7) | ~20 giây |
| Container **bị xóa mất** | Dựng lại từ "công thức" chụp bằng `docker inspect` (image, env, cổng, volume, mạng, GPU); container do compose tạo thì chạy lại bằng compose. Volume dữ liệu giữ nguyên | sau 2 phút vắng mặt |
| Máy ảo mất SSH (Server 2, Server 3, máy NetOps tạo) | Gọi Azure **Start** (nếu đang tắt) / **Restart** → vẫn chết thì **Redeploy** (chuyển host vật lý) → vẫn chết và có bật "Tự dựng lại" thì **Dựng lại** (chờ Admin duyệt) | 3 → +8 → +20 phút |
| Dựng lại máy | Giữ card mạng (giữ IP riêng) → xóa máy hỏng (giữ ổ OS cũ để điều tra) → tạo máy mới cùng tên/cỡ/image/SSH key, cloud-init cài Docker → dựng lại mọi container → khôi phục database từ **bản mới nhất trên Azure Blob** (đọc thẳng Blob vì DB NetOps nằm trên chính Server 2) | 10–20 phút |
| Server 1 (máy chạy API) chết | Watchdog trên Server 3: báo Telegram → `docker compose up -d` qua SSH (tùy chọn) → Azure Start/Restart → Redeploy | 3 → 4 → +12 phút |
| CPU ≥ 85% trong ít nhất 80% của 15 phút (≥ 12 phút), hoặc RAM trung bình ≥ 90% | Đề xuất (hoặc tự) đổi lên cỡ kế tiếp trong thang `B2ats_v2 → B2als_v2 → B2as_v2 → B4als_v2 → B4as_v2` (cùng dòng B-series v2 với máy đang dùng, đổi được tại chỗ), có trần, nghỉ 60 phút giữa 2 lần | kiểm tra mỗi 5 phút |
| Container cần GPU (`--gpus`) mà máy không có | Đề xuất chuyển sang máy GPU `Standard_NC4as_T4_v3` + cài driver NVIDIA (VM extension) + NVIDIA Container Toolkit. **Luôn chờ duyệt** vì tốn tiền; GPU là phần cứng nên không "cắm thêm" được, phải đổi dòng máy | — |
| Admin cần thêm server | App / Web Admin → Hạ tầng → Tạo server: tạo máy ảo Ubuntu trong cùng VNet, cài Docker, gắn SSH key NetOps, tự đưa vào giám sát | 3–8 phút |

Nguyên tắc thiết kế (nên trình bày với thầy):
- **Không phụ thuộc thứ cần sửa**: trạng thái hạ tầng lưu ở file `/app/data/infra.json` (volume trên Server 1), không lưu trong PostgreSQL ở Server 2; tìm bản sao lưu bằng cách đọc thẳng Azure Blob.
- **Leo thang từ nhẹ đến nặng**, mỗi bước có thời gian chờ; mỗi server chỉ 1 thao tác cùng lúc.
- **Thao tác tốn tiền / có thể mất dữ liệu cần duyệt** (dựng lại, GPU, đổi cỡ ở chế độ "Đề xuất"); máy chạy API không tự tắt/dựng lại chính nó.
- **Ghi đủ dấu vết**: nhật ký từng bước, audit log, thông báo qua app + Telegram.
- Hạn chế: đổi cỡ dọc gây gián đoạn vài phút (thực tế ưu tiên mở rộng ngang bằng VM Scale Set + Automatic Instance Repairs); dựng lại mất dữ liệu sau lần sao lưu cuối (RPO = chu kỳ sao lưu); tài khoản Azure for Students thường không có quota GPU.

### 11.2 Cấp quyền Azure cho Server 1 (Managed Identity – không lưu mật khẩu)
Azure Portal → mở **Cloud Shell** (biểu tượng `>_`, chọn Bash), thay tên cho đúng rồi chạy:
```bash
RG=NetOps-RG
VM1=netops-server1            # tên máy ảo Server 1 trên Portal
az vm identity assign -g $RG -n $VM1
PID=$(az vm show -g $RG -n $VM1 --query identity.principalId -o tsv)
RGID=$(az group show -n $RG --query id -o tsv)
az role assignment create --assignee-object-id $PID --assignee-principal-type ServicePrincipal --role "Virtual Machine Contributor" --scope $RGID
az role assignment create --assignee-object-id $PID --assignee-principal-type ServicePrincipal --role "Network Contributor" --scope $RGID
```
(Làm bằng giao diện: máy ảo Server 1 → Identity → System assigned **On** → Azure role assignments → Add → Scope *Resource group* → vai trò như trên.)

Trên **Server 1**, thêm vào `.env` rồi `./deploy.sh`:
```
SERVER1_AZURE_VM=netops-server1
SERVER2_AZURE_VM=netops-server2
# tùy chọn: để Server 1 giám sát + tự sửa Server 3
SERVER3_HOST=<IP Server 3>
SERVER3_AZURE_VM=netops-web
TELEGRAM_BOT_TOKEN=<giống watchdog>
TELEGRAM_CHAT_ID=<giống watchdog>
```
Mở Web Admin → **Hạ tầng**: dải trên cùng phải báo "Đã kết nối Azure bằng Managed Identity". (Muốn giám sát Server 3: chép public key NetOps vào `~/.ssh/authorized_keys` của Server 3 và mở cổng 22 từ Server 1.)

### 11.3 Cấp quyền cho watchdog (Server 3 → chỉ được bật/restart Server 1)
```bash
VM3=netops-web
az vm identity assign -g $RG -n $VM3
PID3=$(az vm show -g $RG -n $VM3 --query identity.principalId -o tsv)
VM1ID=$(az vm show -g $RG -n $VM1 --query id -o tsv)
az role assignment create --assignee-object-id $PID3 --assignee-principal-type ServicePrincipal --role "Virtual Machine Contributor" --scope $VM1ID
```
Trên Server 3: `sudo nano /etc/netops-watchdog.env` → thêm `AZURE_VM=netops-server1` → `cd netops && git pull && sudo bash web-admin/watchdog/install-watchdog.sh`.

### 11.4 App Android – cảnh báo khi đóng app (không Firebase)
- Foreground Service giữ kết nối SignalR sẵn có; dòng thông báo cố định "NetOps đang giám sát · 3/3 server online".
- Cảnh báo nghiêm trọng → kênh ưu tiên cao (rung); Viewer chỉ nhận nghiêm trọng; đề xuất hạ tầng cần duyệt → Admin.
- Mất mạng tự nối lại; nối lại xong và mỗi 5 phút gọi API lấy cảnh báo bị lỡ. Bấm thông báo → mở đúng màn chi tiết.
- Bật/tắt: Settings → *Enable Notifications*. Khởi động lại điện thoại → tự bật lại (cần bật *Remember session* khi đăng nhập).
- Telegram là lớp dự phòng cho cảnh báo nghiêm trọng (tới được cả khi điện thoại tắt app hoặc hết pin rồi mở lại).

### 11.5 Kịch bản demo
1. **Container bị xóa**: Server 2 → `docker rm -f sqlserver` → ~2–3 phút sau tự dựng lại, app + Telegram báo "Đã tự xử lý: Cài lại container". (Công thức được chụp 10 phút/lần; có thể bấm *Container → Chụp lại ngay* trước khi demo.)
2. **Máy ảo chết**: Azure Portal → Server 2 → **Stop** → ~3 phút sau NetOps tự **Start**, Telegram báo từng bước, Web Admin → Hạ tầng → Lịch sử có nhật ký.
3. **Quá tải**: Server 2 → `for i in 1 2; do docker run -d --rm --name burn$i alpine sh -c 'while :; do :; done'; done` → ~15 phút sau có đề xuất đổi cỡ (chờ duyệt) trên app → Từ chối, rồi `docker rm -f burn1 burn2`.
4. **Thiếu GPU**: Server 2 → `docker create --name ml-worker --gpus all ubuntu sleep infinity` → sau lần chụp công thức có đề xuất "Chuyển sang máy GPU" (bấm Từ chối nếu không có quota), sau đó `docker rm ml-worker` trên app.
5. **Tạo server**: app → Profile → Hạ tầng → `+` → `netops-worker1`, Docker trống, B2ats_v2 → 3–8 phút sau server mới xuất hiện trong Tổng quan. Xóa lại khi xong để không tốn tiền.
6. **Dựng lại** (chỉ khi đã có bản sao lưu trên Blob): Hạ tầng → Server 2 → Dựng lại → gõ tên xác nhận → theo dõi nhật ký 7 bước.
7. **Server 1 chết**: Portal → Server 1 → Stop → watchdog báo Telegram và tự Start (~4–5 phút).
8. **Cảnh báo khi tắt app**: vuốt tắt app → làm kịch bản 1 hoặc 2 → thông báo hiện trên điện thoại.

### 11.6 API mới
| Method | Endpoint | Quyền |
|---|---|---|
| GET | `/api/Infra/status`, `/api/Infra/servers`, `/api/Infra/actions`, `/api/Infra/actions/{id}` | Admin, Operator |
| POST | `/api/Infra/servers/{id}/actions` `{kind: start\|restart\|reinstall}` | Admin, Operator |
| POST | `/api/Infra/servers/{id}/actions` `{kind: redeploy\|deallocate\|resize\|gpu\|rebuild, size?}` | Admin |
| PUT | `/api/Infra/servers/{id}/policy` | Admin |
| GET / POST / DELETE | `/api/Infra/servers/{id}/specs`, `/specs/capture`, `/specs/{name}` | Admin, Operator / Admin |
| POST / DELETE | `/api/Infra/servers`, `/api/Infra/servers/{id}` | Admin |
| POST | `/api/Infra/actions/{id}/approve`, `/reject` | Admin |

