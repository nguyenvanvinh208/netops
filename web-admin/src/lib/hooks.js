// Hook dùng chung: điều hướng bằng hash, chế độ sáng/tối, tải dữ liệu có trạng thái + tự làm mới.
import { useCallback, useEffect, useRef, useState, useSyncExternalStore } from 'react';

// ------------------------------------------------------------------ điều hướng (#/users?new=1)
function readHash() {
  const [path, query] = location.hash.replace(/^#\/?/, '').split('?');
  return { path: path || 'dashboard', params: new URLSearchParams(query || ''), key: location.hash };
}
let hashSnap = readHash();
const subHash = cb => {
  const h = () => { hashSnap = readHash(); cb(); };
  window.addEventListener('hashchange', h);
  return () => window.removeEventListener('hashchange', h);
};
export const useRoute = () => useSyncExternalStore(subHash, () => hashSnap);
export function navigate(hash) {
  if (location.hash === hash) { hashSnap = readHash(); window.dispatchEvent(new HashChangeEvent('hashchange')); }
  else location.hash = hash;
}
/** Xóa tham số trên URL mà không tạo lịch sử/không render lại. */
export const clearParams = path => history.replaceState(null, '', '#/' + path);

// ------------------------------------------------------------------ chế độ sáng / tối
const THEME_KEY = 'netops_theme';
const mq = window.matchMedia('(prefers-color-scheme: dark)');
const themeSubs = new Set();
function readPref() { try { return localStorage.getItem(THEME_KEY) || 'system'; } catch { return 'system'; } }
let themeSnap = readPref();
function apply(pref) {
  const dark = pref === 'dark' || (pref === 'system' && mq.matches);
  document.documentElement.dataset.theme = dark ? 'dark' : 'light';
  document.documentElement.dataset.themePref = pref;
}
export function setTheme(pref) {
  try { localStorage.setItem(THEME_KEY, pref); } catch { /* chế độ riêng tư */ }
  themeSnap = pref;
  apply(pref);
  themeSubs.forEach(f => f());
}
mq.addEventListener?.('change', () => { if (themeSnap === 'system') { apply('system'); themeSubs.forEach(f => f()); } });
export const useTheme = () => useSyncExternalStore(cb => { themeSubs.add(cb); return () => themeSubs.delete(cb); }, () => themeSnap);
export const THEMES = {
  light: { label: 'Giao diện sáng', next: 'dark' },
  dark: { label: 'Giao diện tối', next: 'system' },
  system: { label: 'Theo hệ thống', next: 'light' }
};

// ------------------------------------------------------------------ tải dữ liệu
/**
 * useLoad(fn, deps, { interval }) -> { data, error, loading, reload, setData }
 * - Giữ dữ liệu cũ khi đang tải lại (không nháy trắng).
 * - Bỏ kết quả của lần gọi cũ nếu đã có lần gọi mới hơn.
 * - interval: tự làm mới (tạm dừng khi tab bị ẩn).
 */
export function useLoad(fn, deps = [], { interval = 0 } = {}) {
  const [state, setState] = useState({ data: null, error: null, loading: true });
  const seq = useRef(0);
  const fnRef = useRef(fn);
  fnRef.current = fn;

  const reload = useCallback(async () => {
    const id = ++seq.current;
    setState(s => ({ ...s, loading: true }));
    try {
      const data = await fnRef.current();
      if (id === seq.current) setState({ data, error: null, loading: false });
      return data;
    } catch (error) {
      if (id === seq.current) setState(s => ({ ...s, error, loading: false }));
      return undefined;
    }
  }, []);

  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { reload(); }, deps);

  useEffect(() => {
    if (!interval) return undefined;
    const t = setInterval(() => { if (!document.hidden) reload(); }, interval);
    const vis = () => { if (!document.hidden) reload(); };
    document.addEventListener('visibilitychange', vis);
    return () => { clearInterval(t); document.removeEventListener('visibilitychange', vis); };
  }, [interval, reload]);

  const setData = useCallback(up => setState(s => ({ ...s, data: typeof up === 'function' ? up(s.data) : up })), []);
  return { ...state, reload, setData };
}

/** Giá trị trễ (dùng cho ô tìm kiếm gọi API). */
export function useDebounced(value, ms = 300) {
  const [v, setV] = useState(value);
  useEffect(() => { const t = setTimeout(() => setV(value), ms); return () => clearTimeout(t); }, [value, ms]);
  return v;
}
