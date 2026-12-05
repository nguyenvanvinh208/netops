// Định dạng hiển thị (giờ địa phương, tiếng Việt).

/** Server trả giờ UTC; chuỗi thiếu múi giờ thì coi là UTC. */
export function toDate(iso) {
  if (!iso) return null;
  if (iso instanceof Date) return iso;
  const s = /[zZ]|[+-]\d\d:?\d\d$/.test(iso) ? iso : iso + 'Z';
  const d = new Date(s);
  return isNaN(d) ? null : d;
}

const dtf = new Intl.DateTimeFormat('vi-VN', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', hour12: false });
const df = new Intl.DateTimeFormat('vi-VN', { day: '2-digit', month: '2-digit', year: 'numeric' });
const tf = new Intl.DateTimeFormat('vi-VN', { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false });
const rtf = new Intl.RelativeTimeFormat('vi', { numeric: 'auto' });
const nf = new Intl.NumberFormat('vi-VN');

export const fmtDateTime = iso => {
  const d = toDate(iso);
  if (!d) return '—';
  const p = Object.fromEntries(dtf.formatToParts(d).map(x => [x.type, x.value]));
  return `${p.day}/${p.month}/${p.year} ${p.hour}:${p.minute}`;     // 02/12/2026 21:18
};
export const fmtDate = iso => { const d = toDate(iso); return d ? df.format(d) : '—'; };
export const fmtTime = d => tf.format(d);
export const fmtNum = n => (n == null ? '—' : nf.format(n));

export function relTime(iso) {
  const d = toDate(iso);
  if (!d) return '—';
  const s = (d - Date.now()) / 1000;
  const a = Math.abs(s);
  if (a < 45) return 'vừa xong';
  if (a < 3600) return rtf.format(Math.round(s / 60), 'minute');
  if (a < 86400) return rtf.format(Math.round(s / 3600), 'hour');
  if (a < 86400 * 30) return rtf.format(Math.round(s / 86400), 'day');
  return fmtDate(iso);
}

export function fmtBytes(b) {
  if (!b) return '0 B';
  const u = ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0, v = b;
  while (v >= 1024 && i < u.length - 1) { v /= 1024; i++; }
  return v.toLocaleString('vi-VN', { maximumFractionDigits: v >= 100 || i === 0 ? 0 : 1 }) + ' ' + u[i];
}

/** Khoảng thời gian dễ đọc: 45 giây, 3 phút 20 giây, 2 giờ 5 phút, 3 ngày 4 giờ */
export function fmtDuration(sec) {
  if (sec == null) return '—';
  sec = Math.round(sec);
  if (sec < 60) return `${sec} giây`;
  const d = Math.floor(sec / 86400), h = Math.floor(sec % 86400 / 3600), m = Math.floor(sec % 3600 / 60), s = sec % 60;
  if (d) return `${d} ngày ${h} giờ`;
  if (h) return `${h} giờ ${m} phút`;
  return s ? `${m} phút ${s} giây` : `${m} phút`;
}

export function initials(name) {
  const s = String(name || '?').split('@')[0].replace(/[^\p{L}\p{N}]+/gu, ' ').trim().split(' ');
  return ((s[0]?.[0] || '?') + (s[1]?.[0] || '')).toUpperCase();
}

/** Bỏ dấu tiếng Việt để tìm kiếm không phân biệt dấu. */
export const fold = s => String(s ?? '').toLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/g, 'd');

export const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
export const passwordOk = p => !!p && p.length >= 8 && /[a-z]/i.test(p) && /\d/.test(p);

/** Mật khẩu ngẫu nhiên an toàn (bỏ ký tự dễ nhầm). */
export function randomPassword() {
  const a = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789';
  const r = crypto.getRandomValues(new Uint32Array(13));
  return [...r].slice(0, 12).map(n => a[n % a.length]).join('') + (r[12] % 10);
}
