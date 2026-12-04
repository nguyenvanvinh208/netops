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

## 9. Web Admin – web server Nginx trên Server 3

Web Admin là trang web tĩnh (`web-admin/`: HTML + JS, không cần build) chạy trên **web server Nginx** của một VM riêng
(**Server 3**), tách khỏi Server 1/2. Mọi thao tác trên trang đều gọi REST API của Backend C# trên Server 1 (HTTPS + JWT),
nên backend bật **CORS** cho domain của Server 3.

```
Trình duyệt ──HTTPS──► Server 3: Nginx (web-admin) ──REST HTTPS + JWT──► Server 1: Backend C# ──SSH──► Server 2
```

### Chức năng
- **Statistics**: server online, container, cảnh báo, người dùng; biểu đồ 7 ngày (cảnh báo, auto-healing, backup).
- **Users & Roles**: tạo tài khoản, đổi vai trò Admin/Operator/Viewer, khóa/mở khóa, xóa.
- **SSH Keys**: xem key hệ thống, upload public key (chọn server, hạn dùng), thu hồi.
- **Audit Log**: lọc theo nhóm hành động và email.
- Chỉ vai trò **Admin** đăng nhập được. JWT lưu `sessionStorage`, tự refresh khi hết hạn.

### Các file
- `web-admin/index.html`, `web-admin/config.js` (địa chỉ API)
- `web-admin/nginx/netops-admin.conf` – cấu hình site Nginx (header bảo mật, gzip, SPA)
- `web-admin/deploy-web.sh` – cài Nginx + certbot, chép trang vào `/var/www/netops-admin`, xin HTTPS

### Triển khai
1. **Tạo VM** (Azure Portal → Virtual machines → Create): Ubuntu 24.04, size **B1s**, Region Korea Central,
   resource group `NetOps-RG`, tên `netops-web`, Authentication: SSH public key (tải file `.pem`),
   Inbound ports: **22, 80, 443**.
2. VM → **Overview → DNS name → Configure** → DNS name label `netops-admin` → Save
   ⇒ domain `netops-admin.koreacentral.cloudapp.azure.com`.
3. SSH vào Server 3 rồi:
   ```bash
   git clone https://github.com/nguyenvanvinh208/netops.git && cd netops
   ./web-admin/deploy-web.sh netops-admin.koreacentral.cloudapp.azure.com
   ```
4. Trên **Server 1**: thêm `ADMIN_ORIGIN=https://netops-admin.koreacentral.cloudapp.azure.com` vào `.env` → `./deploy.sh`.
5. Mở `https://netops-admin.koreacentral.cloudapp.azure.com` → đăng nhập Admin.

Cập nhật trang sau này: push code → trên Server 3 chạy lại `./web-admin/deploy-web.sh <domain>`.
