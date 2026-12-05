// Người dùng: CRUD đầy đủ + đặt lại mật khẩu, khóa/mở khóa, thao tác hàng loạt, ngăn chi tiết (thiết bị, hoạt động).
// Bảo vệ: không tự hạ quyền/khóa/xóa chính mình, không bỏ Admin cuối cùng (server cũng kiểm tra lại).
import { useEffect, useMemo, useState } from 'react';
import { LuUserPlus, LuPencil, LuTrash2, LuLock, LuLockOpen, LuKey, LuX, LuRefreshCw, LuWandSparkles, LuCopy } from 'react-icons/lu';
import { del, get, post, put } from '../lib/api.js';
import { clearParams, useLoad } from '../lib/hooks.js';
import { EMAIL_RE, fmtDateTime, passwordOk, randomPassword, relTime } from '../lib/format.js';
import DataTable from '../components/DataTable.jsx';
import { Avatar, Badge, Field, Modal, PageHead, Seg, Skeleton, useConfirm, useToast } from '../components/ui.jsx';
import { useApp } from '../App.jsx';
import { actionLabel } from './Audit.jsx';

export const ROLES = [
  ['Admin', 'Admin', 'Toàn quyền: quản lý người dùng, SSH key, sao lưu, khôi phục và trang quản trị này.'],
  ['Operator', 'Operator', 'Vận hành: khởi động/dừng container, triển khai image, xử lý cảnh báo. Không quản lý người dùng.'],
  ['Viewer', 'Viewer', 'Chỉ xem số liệu và cảnh báo trên app.']
];
const roleKind = r => (r === 'Admin' ? 'brand' : r === 'Operator' ? 'warn' : '');

function strength(p) {
  if (!p) return 0;
  let s = 0;
  if (p.length >= 8) s++;
  if (p.length >= 12) s++;
  if (/[a-z]/.test(p) && /[A-Z]/.test(p)) s++;
  if (/\d/.test(p) && /[^A-Za-z0-9]/.test(p)) s++;
  return Math.max(1, s);
}

function PasswordField({ value, onChange, error, label = 'Mật khẩu' }) {
  const toast = useToast();
  return (
    <Field label={label} error={error} hint="Tối thiểu 8 ký tự, có cả chữ và số. Gửi mật khẩu cho người dùng qua kênh riêng.">
      <div style={{ display: 'flex', gap: 8 }}>
        <input className="input mono" value={value} onChange={e => onChange(e.target.value)} autoComplete="new-password" aria-invalid={!!error} spellCheck={false} />
        <button type="button" className="btn btn-icon" title="Tạo mật khẩu ngẫu nhiên" aria-label="Tạo mật khẩu ngẫu nhiên" onClick={() => onChange(randomPassword())}><LuWandSparkles /></button>
        <button type="button" className="btn btn-icon" title="Sao chép" aria-label="Sao chép mật khẩu" disabled={!value}
          onClick={() => navigator.clipboard?.writeText(value).then(() => toast('Đã sao chép mật khẩu.', 'ok'))}><LuCopy /></button>
      </div>
      <div className="strength" data-score={strength(value)} aria-hidden="true"><i /><i /><i /><i /></div>
    </Field>
  );
}

function RolePicker({ value, onChange, disabled }) {
  return (
    <fieldset className="field" style={{ border: 0, padding: 0, margin: 0 }}>
      <span>Vai trò</span>
      <div className="role-cards">
        {ROLES.map(([v, l, d]) => (
          <label key={v} className="role-card" style={disabled ? { opacity: .6, cursor: 'not-allowed' } : undefined}>
            <input type="radio" name="role" value={v} checked={value === v} disabled={disabled} onChange={() => onChange(v)} />
            <div><b>{l}</b><span>{d}</span></div>
          </label>
        ))}
      </div>
    </fieldset>
  );
}

/** Hộp thoại thêm / sửa người dùng. user = null -> thêm mới. */
function UserForm({ user, meId, onClose, onSaved }) {
  const isNew = !user;
  const [f, setF] = useState(() => ({ email: user?.email || '', displayName: user?.displayName || '', role: user?.role || 'Viewer', disabled: !!user?.disabled, password: isNew ? randomPassword() : '' }));
  const [errs, setErrs] = useState({});
  const [busy, setBusy] = useState(false);
  const [srvErr, setSrvErr] = useState('');
  const toast = useToast();
  const self = user && user.id === meId;
  const set = k => v => setF(x => ({ ...x, [k]: v }));
  const dirty = isNew || f.email !== user.email || f.displayName !== (user.displayName || '') || f.role !== user.role || f.disabled !== !!user.disabled;

  const save = async e => {
    e?.preventDefault();
    const er = {};
    if (!EMAIL_RE.test(f.email.trim())) er.email = 'Email không hợp lệ.';
    if (f.displayName.length > 60) er.displayName = 'Tên hiển thị tối đa 60 ký tự.';
    if (isNew && !passwordOk(f.password)) er.password = 'Mật khẩu tối thiểu 8 ký tự, gồm cả chữ và số.';
    setErrs(er);
    if (Object.keys(er).length) return;
    setBusy(true); setSrvErr('');
    try {
      if (isNew) {
        await post('/api/Admin/users', { email: f.email.trim(), password: f.password, role: f.role, displayName: f.displayName.trim() || null });
        toast(`Đã thêm ${f.email.trim()}.`, 'ok');
      } else {
        await put('/api/Admin/users/' + user.id, { email: f.email.trim(), role: f.role, disabled: f.disabled, displayName: f.displayName.trim() });
        toast('Đã lưu thay đổi.', 'ok');
      }
      onSaved();
      onClose();
    } catch (ex) { setSrvErr(ex.message); } finally { setBusy(false); }
  };

  return (
    <Modal open onClose={onClose} busy={busy} wide title={isNew ? 'Thêm người dùng' : 'Sửa người dùng'}
      description={isNew ? 'Tài khoản dùng được ngay trên app Android và (nếu là Admin) trang quản trị này.' : user.email}
      footer={<>
        <button className="btn" onClick={onClose} disabled={busy}>Hủy</button>
        <button className="btn btn-primary" onClick={save} disabled={busy || !dirty}>{busy ? 'Đang lưu…' : isNew ? 'Thêm người dùng' : 'Lưu thay đổi'}</button>
      </>}>
      <form onSubmit={save} style={{ display: 'grid', gap: 16 }}>
        <div className="grid-2e" style={{ gap: 14 }}>
          <Field label="Email" error={errs.email}><input className="input" type="email" value={f.email} onChange={e => set('email')(e.target.value)} aria-invalid={!!errs.email} autoFocus /></Field>
          <Field label="Tên hiển thị" error={errs.displayName} hint="Không bắt buộc"><input className="input" value={f.displayName} onChange={e => set('displayName')(e.target.value)} maxLength={60} /></Field>
        </div>
        {isNew && <PasswordField value={f.password} onChange={set('password')} error={errs.password} label="Mật khẩu ban đầu" />}
        <RolePicker value={f.role} onChange={set('role')} disabled={self} />
        {self && <small className="faint">Bạn không thể tự đổi vai trò hoặc tự khóa tài khoản của mình.</small>}
        {!isNew && !self && (
          <label className="checks"><label><input type="checkbox" checked={f.disabled} onChange={e => set('disabled')(e.target.checked)} />Khóa tài khoản (đăng xuất khỏi mọi thiết bị)</label></label>
        )}
        {srvErr && <div className="alert-inline" role="alert">{srvErr}</div>}
        <button hidden />
      </form>
    </Modal>
  );
}

function ResetPassword({ user, onClose }) {
  const [pw, setPw] = useState(randomPassword());
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const toast = useToast();
  const go = async () => {
    if (!passwordOk(pw)) { setErr('Mật khẩu tối thiểu 8 ký tự, gồm cả chữ và số.'); return; }
    setBusy(true); setErr('');
    try { const r = await post(`/api/Admin/users/${user.id}/password`, { newPassword: pw }); toast(r.message, 'ok'); onClose(); }
    catch (ex) { setErr(ex.message); } finally { setBusy(false); }
  };
  return (
    <Modal open onClose={onClose} busy={busy} title="Đặt lại mật khẩu" description={`${user.email} sẽ bị đăng xuất khỏi mọi thiết bị và phải dùng mật khẩu mới.`}
      footer={<><button className="btn" onClick={onClose} disabled={busy}>Hủy</button><button className="btn btn-primary" onClick={go} disabled={busy}>{busy ? 'Đang đặt lại…' : 'Đặt lại mật khẩu'}</button></>}>
      <PasswordField value={pw} onChange={setPw} error={err} label="Mật khẩu mới" />
    </Modal>
  );
}

function UserDrawer({ id, onClose, onEdit }) {
  const r = useLoad(() => get('/api/Admin/users/' + id), [id]);
  useEffect(() => {
    const k = e => { if (e.key === 'Escape') onClose(); };
    window.addEventListener('keydown', k);
    return () => window.removeEventListener('keydown', k);
  }, [onClose]);
  const u = r.data?.user;
  return (
    <>
      <div className="drawer-bg" onClick={onClose} />
      <aside className="drawer" role="dialog" aria-modal="true" aria-label="Chi tiết người dùng">
        <header>
          <Avatar name={u?.displayName || u?.email} />
          <h2>{u ? (u.displayName || u.email) : 'Đang tải…'}</h2>
          {u && <button className="btn btn-sm" onClick={() => onEdit(u)}><LuPencil />Sửa</button>}
          <button className="btn btn-ghost btn-sm btn-icon" onClick={onClose} aria-label="Đóng"><LuX /></button>
        </header>
        <div className="body">
          {r.error && <div className="alert-inline">{r.error.message}</div>}
          {!u && !r.error && <Skeleton h={120} />}
          {u && <>
            <dl className="kv">
              <dt>Email</dt><dd>{u.email}</dd>
              <dt>Vai trò</dt><dd><Badge kind={roleKind(u.role)} plain>{u.role}</Badge></dd>
              <dt>Trạng thái</dt><dd>{u.disabled ? <Badge kind="bad">Bị khóa</Badge> : <Badge kind="ok">Hoạt động</Badge>}</dd>
              <dt>Tạo lúc</dt><dd>{fmtDateTime(u.createdAt)}</dd>
              <dt>Lần cuối dùng</dt><dd>{u.lastSeen ? relTime(u.lastSeen) : 'Chưa đăng nhập'}</dd>
            </dl>
            <div>
              <h3 style={{ marginBottom: 8 }}>Thiết bị đang đăng nhập ({r.data.devices.length})</h3>
              {r.data.devices.length === 0 ? <p className="faint">Không có phiên nào đang hoạt động.</p> : (
                <ul className="feed">{r.data.devices.map(dv => (
                  <li key={dv.id}><span className="dot brand" /><div><div className="t">{dv.deviceName || 'Thiết bị không tên'}</div><div className="s">Đăng nhập {fmtDateTime(dv.createdAt)}</div></div><time>{relTime(dv.lastUsedAt)}</time></li>
                ))}</ul>
              )}
            </div>
            <div>
              <h3 style={{ marginBottom: 8 }}>Hoạt động gần đây</h3>
              {r.data.activity.length === 0 ? <p className="faint">Chưa có thao tác nào được ghi.</p> : (
                <ul className="feed">{r.data.activity.map(a => (
                  <li key={a.id}><span className={'dot ' + (a.success ? 'ok' : 'bad')} /><div style={{ minWidth: 0 }}><div className="t">{actionLabel(a.action)}</div><div className="s">{a.target || a.detail}</div></div><time>{relTime(a.createdAt)}</time></li>
                ))}</ul>
              )}
            </div>
          </>}
        </div>
      </aside>
    </>
  );
}

export default function Users({ params }) {
  const list = useLoad(() => get('/api/Admin/users'), []);
  const { me } = useApp();
  const toast = useToast();
  const confirm = useConfirm();
  const [role, setRole] = useState('all');
  const [status, setStatus] = useState('all');
  const [form, setForm] = useState(params.get('new') ? { user: null } : null);
  const [reset, setReset] = useState(null);
  const [detail, setDetail] = useState(null);
  useEffect(() => { if (params.get('new')) clearParams('users'); }, [params]);

  const users = list.data || [];
  const meId = me?.id;
  const admins = users.filter(u => u.role === 'Admin' && !u.disabled).length;
  const rows = useMemo(() => users.filter(u =>
    (role === 'all' || u.role === role) &&
    (status === 'all' || (status === 'locked' ? u.disabled : !u.disabled))), [users, role, status]);

  const toggleLock = async u => {
    const lock = !u.disabled;
    if (lock && !await confirm({ title: `Khóa ${u.email}?`, body: 'Người dùng bị đăng xuất khỏi mọi thiết bị và không đăng nhập được cho tới khi mở khóa.', confirmText: 'Khóa tài khoản', danger: true })) return;
    try { await put('/api/Admin/users/' + u.id, { disabled: lock }); toast(lock ? `Đã khóa ${u.email}.` : `Đã mở khóa ${u.email}.`, 'ok'); list.reload(); }
    catch (ex) { toast(ex.message, 'bad'); }
  };
  const remove = async u => {
    if (!await confirm({ title: `Xóa ${u.email}?`, body: 'Tài khoản, phiên đăng nhập và thiết bị nhận thông báo sẽ bị xóa vĩnh viễn. Nhật ký kiểm toán vẫn giữ lại email này.', confirmText: 'Xóa vĩnh viễn', danger: true, requireText: u.email })) return;
    try { await del('/api/Admin/users/' + u.id); toast(`Đã xóa ${u.email}.`, 'ok'); list.reload(); }
    catch (ex) { toast(ex.message, 'bad'); }
  };
  const bulk = async (sel, clear, action) => {
    const targets = sel.filter(u => u.id !== meId);
    if (!targets.length) { toast('Không thể thao tác hàng loạt trên chính tài khoản của bạn.', 'bad'); return; }
    const verb = action === 'lock' ? 'Khóa' : action === 'unlock' ? 'Mở khóa' : 'Xóa';
    if (action !== 'unlock' && !await confirm({ title: `${verb} ${targets.length} tài khoản?`, body: targets.map(u => u.email).join(', ') + (sel.length > targets.length ? ' (bỏ qua tài khoản của bạn)' : ''), confirmText: `${verb} ${targets.length} tài khoản`, danger: true, requireText: action === 'delete' ? 'XOA' : undefined })) return;
    let ok = 0; const errs = [];
    for (const u of targets) {
      try { action === 'delete' ? await del('/api/Admin/users/' + u.id) : await put('/api/Admin/users/' + u.id, { disabled: action === 'lock' }); ok++; }
      catch (ex) { errs.push(`${u.email}: ${ex.message}`); }
    }
    toast(errs.length ? `${verb} được ${ok}/${targets.length}. ${errs[0]}` : `Đã ${verb.toLowerCase()} ${ok} tài khoản.`, errs.length ? 'bad' : 'ok', 7000);
    clear(); list.reload();
  };

  const count = r => users.filter(u => u.role === r).length;
  const columns = [
    { key: 'email', header: 'Người dùng', sort: u => (u.displayName || u.email).toLowerCase(), render: u => (
      <div className="cell-user"><Avatar name={u.displayName || u.email} />
        <div style={{ minWidth: 0 }}><b>{u.displayName || u.email.split('@')[0]}{u.id === meId && <span className="you">Bạn</span>}</b><span>{u.email}</span></div></div>) },
    { key: 'role', header: 'Vai trò', sort: true, render: u => <Badge kind={roleKind(u.role)} plain>{u.role}</Badge> },
    { key: 'disabled', header: 'Trạng thái', sort: u => (u.disabled ? 1 : 0), render: u => u.disabled ? <Badge kind="bad">Bị khóa</Badge> : <Badge kind="ok">Hoạt động</Badge> },
    { key: 'activeSessions', header: 'Phiên', sort: true, align: 'right', render: u => <span className="num">{u.activeSessions}</span> },
    { key: 'lastSeen', header: 'Hoạt động cuối', sort: u => u.lastSeen || '', render: u => <span className="muted" title={fmtDateTime(u.lastSeen)}>{u.lastSeen ? relTime(u.lastSeen) : 'Chưa đăng nhập'}</span> },
    { key: 'createdAt', header: 'Ngày tạo', sort: true, render: u => <span className="muted">{fmtDateTime(u.createdAt)}</span> },
    { key: 'actions', header: <span className="sr-only">Thao tác</span>, className: 'actions', render: u => {
      const self = u.id === meId;
      const lastAdmin = u.role === 'Admin' && !u.disabled && admins <= 1;
      return <>
        <button className="btn btn-ghost btn-sm btn-icon" title="Sửa" aria-label={`Sửa ${u.email}`} onClick={() => setForm({ user: u })}><LuPencil /></button>
        <button className="btn btn-ghost btn-sm btn-icon" title="Đặt lại mật khẩu" aria-label={`Đặt lại mật khẩu ${u.email}`} onClick={() => setReset(u)}><LuKey /></button>
        <button className="btn btn-ghost btn-sm btn-icon" title={self ? 'Không thể tự khóa' : lastAdmin ? 'Admin cuối cùng' : u.disabled ? 'Mở khóa' : 'Khóa'}
          aria-label={(u.disabled ? 'Mở khóa ' : 'Khóa ') + u.email} disabled={self || (lastAdmin && !u.disabled)} onClick={() => toggleLock(u)}>{u.disabled ? <LuLockOpen /> : <LuLock />}</button>
        <button className="btn btn-ghost btn-sm btn-icon" title={self ? 'Không thể tự xóa' : lastAdmin ? 'Admin cuối cùng' : 'Xóa'} aria-label={`Xóa ${u.email}`}
          disabled={self || lastAdmin} onClick={() => remove(u)} style={{ color: self || lastAdmin ? undefined : 'var(--bad)' }}><LuTrash2 /></button>
      </>;
    } }
  ];

  return (
    <>
      <PageHead title="Người dùng" actions={<>
        <button className="btn" onClick={list.reload} disabled={list.loading}><LuRefreshCw />Làm mới</button>
        <button className="btn btn-primary" onClick={() => setForm({ user: null })}><LuUserPlus />Thêm người dùng</button>
      </>}>Tài khoản dùng app NetOps và vai trò của họ. Bấm vào một dòng để xem thiết bị và hoạt động.</PageHead>

      <DataTable columns={columns} rows={list.data ? rows : null} loading={list.loading} error={list.error} onRetry={list.reload}
        searchText={u => `${u.email} ${u.displayName || ''}`} searchPlaceholder="Tìm theo email hoặc tên"
        initialSort={{ key: 'createdAt', dir: -1 }} selectable caption="Danh sách người dùng"
        onRowClick={u => setDetail(u.id)} rowClass={u => (u.disabled ? 'muted-row' : '')}
        toolbar={<>
          <Seg label="Lọc theo vai trò" value={role} onChange={setRole} options={[['all', 'Tất cả', users.length], ['Admin', 'Admin', count('Admin')], ['Operator', 'Operator', count('Operator')], ['Viewer', 'Viewer', count('Viewer')]]} />
          <select className="input table-select" value={status} onChange={e => setStatus(e.target.value)} aria-label="Lọc theo trạng thái">
            <option value="all">Mọi trạng thái</option><option value="active">Đang hoạt động</option><option value="locked">Bị khóa</option>
          </select>
        </>}
        bulk={(sel, clear) => <>
          <button className="btn btn-sm" onClick={() => bulk(sel, clear, 'lock')}><LuLock />Khóa</button>
          <button className="btn btn-sm" onClick={() => bulk(sel, clear, 'unlock')}><LuLockOpen />Mở khóa</button>
          <button className="btn btn-sm btn-danger" onClick={() => bulk(sel, clear, 'delete')}><LuTrash2 />Xóa</button>
        </>}
        empty={{ title: 'Không có người dùng phù hợp', text: 'Đổi bộ lọc hoặc thêm người dùng mới.' }} />

      {form && <UserForm user={form.user} meId={meId} onClose={() => setForm(null)} onSaved={list.reload} />}
      {reset && <ResetPassword user={reset} onClose={() => setReset(null)} />}
      {detail && <UserDrawer id={detail} onClose={() => setDetail(null)} onEdit={u => { setDetail(null); setForm({ user: u }); }} />}
    </>
  );
}
