import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import {
  LuLayoutDashboard, LuChartColumn, LuUsers, LuKeyRound, LuBell, LuDatabase, LuHeartPulse, LuScrollText,
  LuSearch, LuSun, LuMoon, LuMonitor, LuLogOut, LuMenu, LuUserPlus, LuEye, LuEyeOff, LuServerCog
} from 'react-icons/lu';
import { API_BASE, get, login, logout, session } from './lib/api.js';
import { THEMES, navigate, setTheme, useLoad, useRoute, useTheme } from './lib/hooks.js';
import { fmtTime } from './lib/format.js';
import { Avatar, Field, useToast } from './components/ui.jsx';
import WatchdogBanner from './components/WatchdogBanner.jsx';
import Dashboard from './pages/Dashboard.jsx';
import Analytics from './pages/Analytics.jsx';
import Users from './pages/Users.jsx';
import Keys from './pages/Keys.jsx';
import Alerts from './pages/Alerts.jsx';
import Backups from './pages/Backups.jsx';
import Healing from './pages/Healing.jsx';
import Audit from './pages/Audit.jsx';
import Infra from './pages/Infra.jsx';

const IDLE_MS = 30 * 60 * 1000;

export const PAGES = [
  { path: 'dashboard', label: 'Tổng quan', icon: LuLayoutDashboard, group: 'Giám sát', el: Dashboard },
  { path: 'analytics', label: 'Thống kê', icon: LuChartColumn, group: 'Giám sát', el: Analytics },
  { path: 'infra', label: 'Hạ tầng', icon: LuServerCog, group: 'Quản lý', el: Infra, badge: 'approvals' },
  { path: 'users', label: 'Người dùng', icon: LuUsers, group: 'Quản lý', el: Users },
  { path: 'keys', label: 'SSH key', icon: LuKeyRound, group: 'Quản lý', el: Keys },
  { path: 'alerts', label: 'Cảnh báo', icon: LuBell, group: 'Quản lý', el: Alerts, badge: 'alerts' },
  { path: 'backups', label: 'Sao lưu', icon: LuDatabase, group: 'Quản lý', el: Backups },
  { path: 'healing', label: 'Tự phục hồi', icon: LuHeartPulse, group: 'Quản lý', el: Healing },
  { path: 'audit', label: 'Nhật ký', icon: LuScrollText, group: 'Hệ thống', el: Audit }
];

/** Thông tin người đang đăng nhập + số cảnh báo mở (hiện trên menu). */
const AppCtx = createContext({ me: null, counts: {}, refreshCounts: () => {} });
export const useApp = () => useContext(AppCtx);

export default function App() {
  const [authed, setAuthed] = useState(() => !!session.get()?.token);
  const toast = useToast();

  useEffect(() => {
    const onExpired = () => { setAuthed(false); toast('Phiên đăng nhập đã hết hạn. Đăng nhập lại để tiếp tục.', 'bad'); };
    window.addEventListener('netops:session-expired', onExpired);
    return () => window.removeEventListener('netops:session-expired', onExpired);
  }, [toast]);

  const doLogout = useCallback(reason => { logout(); setAuthed(false); if (reason) toast(reason, 'info', 8000); }, [toast]);
  if (!authed) return <Login onDone={() => setAuthed(true)} />;
  return <Shell onLogout={doLogout} />;
}

// ====================================================================== đăng nhập
function Login({ onDone }) {
  const [email, setEmail] = useState('');
  const [pw, setPw] = useState('');
  const [show, setShow] = useState(false);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const submit = async e => {
    e.preventDefault();
    if (!email.trim() || !pw) { setErr('Nhập email và mật khẩu.'); return; }
    setBusy(true); setErr('');
    try { await login(email.trim(), pw); onDone(); }
    catch (ex) { setErr(ex.status === 401 ? 'Email hoặc mật khẩu không đúng.' : ex.message); }
    finally { setBusy(false); }
  };
  return (
    <main className="login">
      <section className="login-art" aria-hidden="true">
        <div className="wordmark"><span className="logo-mark"><i /><i /></span>NetOps</div>
        <blockquote>Mọi server, container và bản sao lưu — trong một tủ rack.</blockquote>
        <div className="rack-demo">
          {['Server 1 · API', 'Server 2 · Database', 'Server 3 · Web Admin'].map((n, i) => (
            <div key={n} className="unit" style={{ gridTemplateColumns: '1fr auto', minHeight: 54 }}>
              <div className="id"><span className="power on" /><b>{n}</b></div>
              <div className="leds">{[0, 1, 2, 3].map(k => <span key={k} className={'led ' + (i === 1 && k === 3 ? 'warn' : 'on')}><i /></span>)}</div>
            </div>
          ))}
        </div>
      </section>
      <section className="login-panel">
        <h1>Đăng nhập quản trị</h1>
        <p className="muted">Dùng tài khoản NetOps có vai trò Admin.</p>
        <div style={{ marginTop: 20 }}><WatchdogBanner /></div>
        <form onSubmit={submit} noValidate>
          <Field label="Email">
            <input className="input" type="email" autoComplete="username" value={email} onChange={e => setEmail(e.target.value)} autoFocus />
          </Field>
          <Field label="Mật khẩu">
            <div style={{ position: 'relative' }}>
              <input className="input" type={show ? 'text' : 'password'} autoComplete="current-password" value={pw} onChange={e => setPw(e.target.value)} style={{ paddingRight: 44 }} />
              <button type="button" className="btn btn-ghost btn-sm btn-icon" style={{ position: 'absolute', right: 4, top: 4 }}
                aria-label={show ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'} onClick={() => setShow(s => !s)}>{show ? <LuEyeOff /> : <LuEye />}</button>
            </div>
          </Field>
          {err && <div className="alert-inline" role="alert">{err}</div>}
          <button className="btn btn-primary" disabled={busy}>{busy ? 'Đang đăng nhập…' : 'Đăng nhập'}</button>
        </form>
        <p className="note">API: <span className="mono">{API_BASE || '(chưa cấu hình config.js)'}</span></p>
      </section>
    </main>
  );
}

// ====================================================================== khung sau đăng nhập
function Shell({ onLogout }) {
  const route = useRoute();
  const theme = useTheme();
  const [navOpen, setNavOpen] = useState(false);
  const [palette, setPalette] = useState(false);
  const me = useLoad(() => get('/api/Profile/me'), []);
  const counts = useLoad(async () => {
    const [al, ac] = await Promise.all([
      get('/api/Alerts?filter=active&take=1'),
      get('/api/Infra/actions?take=100').catch(() => [])          // backend cũ chưa có /api/Infra thì bỏ qua
    ]);
    return { alerts: al.active, approvals: ac.filter(a => a.status === 'AwaitingApproval').length };
  }, [], { interval: 30000 });
  const [lastSync, setLastSync] = useState(new Date());

  const page = PAGES.find(p => p.path === route.path) || PAGES[0];
  const Page = page.el;

  useEffect(() => { document.title = page.label + ' · NetOps Admin'; setNavOpen(false); }, [page]);
  useEffect(() => { if (counts.data) setLastSync(new Date()); }, [counts.data]);

  // tự đăng xuất khi không thao tác 30 phút
  const idle = useRef(null);
  useEffect(() => {
    const reset = () => {
      clearTimeout(idle.current);
      idle.current = setTimeout(() => onLogout('Bạn đã được đăng xuất sau 30 phút không thao tác.'), IDLE_MS);
    };
    const evs = ['mousemove', 'keydown', 'click', 'scroll', 'touchstart'];
    evs.forEach(e => window.addEventListener(e, reset, { passive: true }));
    reset();
    return () => { clearTimeout(idle.current); evs.forEach(e => window.removeEventListener(e, reset)); };
  }, [onLogout]);

  // Ctrl+K / Cmd+K mở bảng lệnh
  useEffect(() => {
    const onKey = e => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); setPalette(p => !p); }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  const ctx = useMemo(() => ({ me: me.data, counts: counts.data || {}, refreshCounts: counts.reload }), [me.data, counts.data, counts.reload]);
  const ThemeIcon = theme === 'light' ? LuSun : theme === 'dark' ? LuMoon : LuMonitor;
  const groups = [...new Set(PAGES.map(p => p.group))];
  const online = !counts.error;

  return (
    <AppCtx.Provider value={ctx}>
      <div className={'shell' + (navOpen ? ' nav-open' : '')}>
        <nav className="sidebar" aria-label="Điều hướng chính">
          <div className="wordmark"><span className="logo-mark"><i /><i /></span><div>NetOps<small>Trang quản trị</small></div></div>
          {groups.map(g => (
            <div key={g}>
              <div className="nav-group">{g}</div>
              {PAGES.filter(p => p.group === g).map(p => {
                const n = p.badge ? ctx.counts[p.badge] : 0;
                return (
                  <a key={p.path} className="nav-link" href={'#/' + p.path} aria-current={p === page ? 'page' : undefined}>
                    <p.icon aria-hidden="true" />{p.label}
                    {n > 0 && <span className="count" aria-label={`${n} đang mở`}>{n}</span>}
                  </a>
                );
              })}
            </div>
          ))}
          <div className="spacer" />
          <div className="me">
            <Avatar name={me.data?.displayName || session.get()?.email} />
            <div className="who"><b>{me.data?.displayName || session.get()?.email}</b><span>Admin</span></div>
            <button className="btn btn-ghost btn-sm btn-icon" onClick={() => onLogout()} aria-label="Đăng xuất" title="Đăng xuất"><LuLogOut /></button>
          </div>
        </nav>
        {navOpen && <div className="drawer-bg" style={{ zIndex: 29 }} onClick={() => setNavOpen(false)} />}

        <div className="main">
          <header className="topbar">
            <button className="btn btn-ghost btn-icon menu-btn" aria-label="Mở menu" onClick={() => setNavOpen(true)}><LuMenu /></button>
            <div className="crumbs">{page.group} / <b>{page.label}</b></div>
            <div className="grow" />
            <span className={'live' + (online ? '' : ' off')} title={online ? 'Đồng bộ lần cuối' : 'Mất kết nối tới API'}>
              <i />{online ? 'Cập nhật ' + fmtTime(lastSync) : 'Mất kết nối API'}
            </span>
            <button className="btn cmd-trigger" onClick={() => setPalette(true)}>
              <span style={{ display: 'inline-flex', gap: 8, alignItems: 'center' }}><LuSearch /><span className="label">Tìm trang, thao tác…</span></span>
              <span className="kbd">Ctrl K</span>
            </button>
            <button className="btn theme-btn" onClick={() => setTheme(THEMES[theme].next)}
              aria-label={`${THEMES[theme].label}. Bấm để chuyển sang ${THEMES[THEMES[theme].next].label.toLowerCase()}`}
              title={`Đang dùng: ${THEMES[theme].label}`}>
              <ThemeIcon /><span className="label">{THEMES[theme].label}</span>
            </button>
          </header>
          <main className="content" key={page.path}>
            <WatchdogBanner showStale />
            <Page params={route.params} />
          </main>
        </div>
      </div>
      {palette && <Palette onClose={() => setPalette(false)} onLogout={onLogout} />}
    </AppCtx.Provider>
  );
}

// ====================================================================== bảng lệnh Ctrl+K
function Palette({ onClose, onLogout }) {
  const [q, setQ] = useState('');
  const [i, setI] = useState(0);
  const items = useMemo(() => [
    ...PAGES.map(p => ({ label: 'Mở ' + p.label.toLowerCase(), icon: p.icon, hint: p.group, run: () => navigate('#/' + p.path) })),
    { label: 'Thêm người dùng', icon: LuUserPlus, hint: 'Người dùng', run: () => navigate('#/users?new=1') },
    { label: 'Cấp SSH key mới', icon: LuKeyRound, hint: 'SSH key', run: () => navigate('#/keys?new=1') },
    { label: 'Sao lưu database ngay', icon: LuDatabase, hint: 'Sao lưu', run: () => navigate('#/backups?new=1') },
    { label: 'Tạo server mới', icon: LuServerCog, hint: 'Hạ tầng', run: () => navigate('#/infra?new=1') },
    { label: 'Giao diện sáng', icon: LuSun, hint: 'Giao diện', run: () => setTheme('light') },
    { label: 'Giao diện tối', icon: LuMoon, hint: 'Giao diện', run: () => setTheme('dark') },
    { label: 'Giao diện theo hệ thống', icon: LuMonitor, hint: 'Giao diện', run: () => setTheme('system') },
    { label: 'Đăng xuất', icon: LuLogOut, hint: 'Tài khoản', run: () => onLogout() }
  ], [onLogout]);
  const norm = s => s.toLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/g, 'd');
  const shown = items.filter(x => norm(x.label + ' ' + x.hint).includes(norm(q)));
  const run = useCallback(x => { onClose(); x?.run(); }, [onClose]);
  const onKey = e => {
    if (e.key === 'Escape') onClose();
    else if (e.key === 'ArrowDown') { e.preventDefault(); setI(v => Math.min(shown.length - 1, v + 1)); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setI(v => Math.max(0, v - 1)); }
    else if (e.key === 'Enter') run(shown[i]);
  };
  return (
    <div className="palette" onMouseDown={e => { if (e.target === e.currentTarget) onClose(); }}>
      <div className="box" role="dialog" aria-modal="true" aria-label="Bảng lệnh">
        <input autoFocus placeholder="Gõ để tìm trang hoặc thao tác…" value={q} onKeyDown={onKey}
          onChange={e => { setQ(e.target.value); setI(0); }} role="combobox" aria-expanded="true" aria-controls="pal-list" />
        {shown.length === 0 ? <div className="none">Không có thao tác nào khớp.</div> : (
          <ul id="pal-list" role="listbox">
            {shown.map((x, k) => (
              <li key={x.label} role="option" aria-selected={k === i} onMouseEnter={() => setI(k)} onClick={() => run(x)}>
                <x.icon aria-hidden="true" />{x.label}<span className="hint">{x.hint}</span>
              </li>
            ))}
          </ul>
        )}
      </div>
    </div>
  );
}
