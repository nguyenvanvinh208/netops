// Lớp gọi API: gắn JWT, tự refresh khi hết hạn (nhiều request cùng hết hạn chỉ refresh 1 lần),
// hủy request quá 20 giây, chuẩn hóa thông báo lỗi tiếng Việt.

export const API_BASE = String(window.NETOPS_API || '').replace(/\/+$/, '');
const STORE = 'netops_admin_session';
const TIMEOUT_MS = 20000;

export class ApiError extends Error {
  constructor(status, message, body) {
    super(message);
    this.status = status;
    this.body = body;
  }
}

/** Phiên đăng nhập lưu trong sessionStorage: đóng tab là hết phiên. */
export const session = {
  get() { try { return JSON.parse(sessionStorage.getItem(STORE) || 'null'); } catch { return null; } },
  set(s) { sessionStorage.setItem(STORE, JSON.stringify(s)); },
  clear() { sessionStorage.removeItem(STORE); }
};

function request(path, opts = {}, timeout = TIMEOUT_MS) {
  const ctl = new AbortController();
  const timer = setTimeout(() => ctl.abort(), timeout);
  const headers = { 'Content-Type': 'application/json', ...(opts.headers || {}) };
  return fetch(API_BASE + path, { ...opts, headers, signal: ctl.signal }).finally(() => clearTimeout(timer));
}

function networkError(err) {
  return new ApiError(0, err && err.name === 'AbortError'
    ? 'Máy chủ không phản hồi sau 20 giây. Thử lại sau ít phút.'
    : `Không kết nối được tới API (${API_BASE}). Kiểm tra mạng, địa chỉ trong config.js hoặc CORS trên backend.`);
}

async function readBody(res) {
  const text = await res.text();
  if (!text) return null;
  try { return JSON.parse(text); } catch { return text; }
}

function messageFor(status, body) {
  if (body && typeof body === 'object' && body.message) return body.message;
  if (status === 403) return 'Tài khoản của bạn không có quyền thực hiện thao tác này.';
  if (status === 404) return 'Không tìm thấy dữ liệu yêu cầu.';
  if (status === 409) return 'Dữ liệu đã thay đổi hoặc bị trùng. Tải lại rồi thử lại.';
  if (status >= 500) return `Máy chủ gặp lỗi khi xử lý (mã ${status}).`;
  return `Yêu cầu không hợp lệ (mã ${status}).`;
}

let refreshing = null;
function refreshToken() {
  if (refreshing) return refreshing;
  refreshing = (async () => {
    const s = session.get();
    if (!s?.refreshToken) return false;
    try {
      const res = await request('/api/Auth/refresh', { method: 'POST', body: JSON.stringify({ refreshToken: s.refreshToken }) });
      if (!res.ok) return false;
      const j = await res.json();
      session.set({ ...s, token: j.token, refreshToken: j.refreshToken });
      return true;
    } catch { return false; }
  })().finally(() => { refreshing = null; });
  return refreshing;
}

/** Gọi API có xác thực. Trả về JSON, ném ApiError khi lỗi. */
export async function api(path, opts = {}, retried = false) {
  const s = session.get();
  const headers = { ...(opts.headers || {}) };
  if (s?.token) headers.Authorization = 'Bearer ' + s.token;
  let res;
  try { res = await request(path, { ...opts, headers }, opts.timeout); } catch (e) { throw networkError(e); }

  if (res.status === 401 && !retried && await refreshToken()) return api(path, opts, true);
  if (res.status === 401) {
    session.clear();
    window.dispatchEvent(new CustomEvent('netops:session-expired'));
    throw new ApiError(401, 'Phiên đăng nhập đã hết hạn. Đăng nhập lại để tiếp tục.');
  }
  if (opts.raw) {
    if (!res.ok) throw new ApiError(res.status, messageFor(res.status, await readBody(res)));
    return res;
  }
  const body = await readBody(res);
  if (!res.ok) throw new ApiError(res.status, messageFor(res.status, body), body);
  return body;
}

export const get = path => api(path);
export const post = (path, data) => api(path, { method: 'POST', body: JSON.stringify(data ?? {}) });
export const put = (path, data) => api(path, { method: 'PUT', body: JSON.stringify(data ?? {}) });
export const del = path => api(path, { method: 'DELETE' });

function browserName() {
  const u = navigator.userAgent;
  if (/Edg\//.test(u)) return 'Edge';
  if (/Chrome\//.test(u)) return 'Chrome';
  if (/Firefox\//.test(u)) return 'Firefox';
  if (/Safari\//.test(u)) return 'Safari';
  return 'Browser';
}

/** Đăng nhập; chỉ vai trò Admin được giữ phiên. */
export async function login(email, password) {
  let res;
  try {
    res = await request('/api/Auth/login', { method: 'POST', body: JSON.stringify({ email, password, deviceName: 'Web Admin (' + browserName() + ')' }) });
  } catch (e) { throw networkError(e); }
  const body = await readBody(res);
  if (!res.ok) throw new ApiError(res.status, messageFor(res.status, body), body);
  if (body.role !== 'Admin') {
    request('/api/Auth/logout', { method: 'POST', body: JSON.stringify({ refreshToken: body.refreshToken }) }).catch(() => {});
    throw new ApiError(403, `Tài khoản này có vai trò ${body.role}. Chỉ Admin được dùng trang quản trị.`);
  }
  session.set({ token: body.token, refreshToken: body.refreshToken, email: body.email });
  return body;
}

export function logout() {
  const s = session.get();
  if (s?.refreshToken) request('/api/Auth/logout', { method: 'POST', body: JSON.stringify({ refreshToken: s.refreshToken }) }).catch(() => {});
  session.clear();
}

/** Tải file có xác thực (vd bản sao lưu) rồi lưu bằng trình duyệt. */
export async function download(path, fileName) {
  const res = await api(path, { raw: true, timeout: 30 * 60 * 1000 });
  const blob = await res.blob();
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url; a.download = fileName; a.click();
  setTimeout(() => URL.revokeObjectURL(url), 2000);
}
