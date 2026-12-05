// SSH key: C (cấp quyền cho public key lên server) · R · U (đổi tên, hạn dùng) · D (thu hồi khỏi server, rồi xóa bản ghi).
import { useEffect, useMemo, useState } from 'react';
import { LuKeyRound, LuPencil, LuBan, LuTrash2, LuCopy, LuRefreshCw } from 'react-icons/lu';
import { del, get, post, put } from '../lib/api.js';
import { clearParams, useLoad } from '../lib/hooks.js';
import { fmtDate, fmtDateTime, relTime, toDate } from '../lib/format.js';
import DataTable from '../components/DataTable.jsx';
import { Badge, Field, Modal, PageHead, Seg, Skeleton, useConfirm, useToast } from '../components/ui.jsx';

const KEY_RE = /^(ssh-(?:ed25519|rsa|dss)|ecdsa-sha2-nistp(?:256|384|521)|sk-ssh-ed25519@openssh\.com)\s+([A-Za-z0-9+/=]+)(?:\s+(.*))?$/;
const EXPIRY = [[0, 'Không hết hạn'], [30, '30 ngày'], [90, '90 ngày'], [180, '180 ngày'], [365, '1 năm']];

/** Dấu vân tay SHA256 giống `ssh-keygen -lf` (base64 không có dấu =). */
async function fingerprint(b64) {
  const bin = Uint8Array.from(atob(b64), c => c.charCodeAt(0));
  const h = new Uint8Array(await crypto.subtle.digest('SHA-256', bin));
  return 'SHA256:' + btoa(String.fromCharCode(...h)).replace(/=+$/, '');
}

function keyState(k) {
  if (k.status === 'Revoked') return { kind: '', label: 'Đã thu hồi' };
  const exp = toDate(k.expiresAt);
  if (exp && exp < new Date()) return { kind: 'bad', label: 'Hết hạn' };
  if (exp && exp - Date.now() < 7 * 86400000) return { kind: 'warn', label: 'Sắp hết hạn' };
  return { kind: 'ok', label: 'Đang dùng' };
}

function Copy({ text, label = 'Sao chép' }) {
  const toast = useToast();
  return <button className="btn btn-ghost btn-sm btn-icon" title={label} aria-label={label}
    onClick={e => { e.stopPropagation(); navigator.clipboard?.writeText(text).then(() => toast('Đã sao chép.', 'ok')); }}><LuCopy /></button>;
}

function CreateKey({ servers, existing, onClose, onSaved }) {
  const [name, setName] = useState('');
  const [pub, setPub] = useState('');
  const [ids, setIds] = useState(() => servers.map(s => s.id));
  const [exp, setExp] = useState(90);
  const [fp, setFp] = useState(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const toast = useToast();
  const m = pub.trim().match(KEY_RE);

  useEffect(() => {
    let live = true;
    setFp(null);
    if (m) fingerprint(m[2]).then(f => live && setFp(f)).catch(() => live && setFp('invalid'));
    return () => { live = false; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [m?.[2]]);
  // điền sẵn tên từ phần chú thích của key (vd vinh@laptop)
  useEffect(() => { if (m?.[3] && !name) setName(m[3].trim().slice(0, 60)); }, [m?.[3]]); // eslint-disable-line react-hooks/exhaustive-deps

  const dup = fp && existing.find(k => k.fingerprint === fp && k.status === 'Active');
  const pubErr = pub.trim() && !m ? 'Không đúng định dạng. Dán nguyên dòng trong file .pub, ví dụ: ssh-ed25519 AAAAC3Nz… ten@may' : fp === 'invalid' ? 'Phần base64 của key bị hỏng.' : dup ? `Key này đã được cấp với tên “${dup.name}”.` : '';
  const valid = m && fp && fp !== 'invalid' && !dup && name.trim() && ids.length;

  const save = async () => {
    setBusy(true); setErr('');
    try {
      const r = await post('/api/SshKeys', { name: name.trim(), publicKey: pub.trim(), serverIds: ids, expiresInDays: exp || null });
      toast(r.message, 'ok'); onSaved(); onClose();
    } catch (ex) {
      setErr(ex.message);
      if (ex.status === 502) onSaved();   // đã lưu nhưng có server lỗi
    } finally { setBusy(false); }
  };

  return (
    <Modal open onClose={onClose} busy={busy} wide title="Cấp SSH key mới"
      description="Public key được thêm vào ~/.ssh/authorized_keys trên các server đã chọn. Chỉ dán public key (.pub), không bao giờ dán private key."
      footer={<><button className="btn" onClick={onClose} disabled={busy}>Hủy</button>
        <button className="btn btn-primary" onClick={save} disabled={busy || !valid}>{busy ? 'Đang cấp quyền…' : 'Cấp quyền'}</button></>}>
      <Field label="Public key" error={pubErr}>
        <textarea className="input mono" value={pub} onChange={e => setPub(e.target.value)} placeholder="ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAA… vinh@laptop" spellCheck={false} aria-invalid={!!pubErr} autoFocus />
      </Field>
      {m && fp && fp !== 'invalid' && (
        <div className="preview">
          <dl className="kv"><dt>Loại</dt><dd className="mono">{m[1]}</dd><dt>Dấu vân tay</dt><dd className="mono">{fp}</dd>{m[3] && <><dt>Chú thích</dt><dd>{m[3]}</dd></>}</dl>
        </div>
      )}
      {/-----BEGIN/.test(pub) && <div className="alert-inline" role="alert">Đây là private key. Xóa ngay khỏi ô này và chỉ dùng file .pub.</div>}
      <div className="grid-2e" style={{ gap: 14 }}>
        <Field label="Tên gợi nhớ" hint="Ví dụ: laptop-vinh"><input className="input" value={name} onChange={e => setName(e.target.value)} maxLength={60} /></Field>
        <Field label="Hạn dùng">
          <select className="input" value={exp} onChange={e => setExp(+e.target.value)}>{EXPIRY.map(([v, l]) => <option key={v} value={v}>{l}</option>)}</select>
        </Field>
      </div>
      <fieldset className="field" style={{ border: 0, padding: 0, margin: 0 }}>
        <span>Cấp quyền trên server</span>
        <div className="checks">
          {servers.map(s => (
            <label key={s.id}><input type="checkbox" checked={ids.includes(s.id)} onChange={e => setIds(x => e.target.checked ? [...x, s.id] : x.filter(i => i !== s.id))} />
              {s.name} <span className="faint mono">{s.user}@{s.host}</span></label>
          ))}
        </div>
        {!ids.length && <span className="error">Chọn ít nhất 1 server.</span>}
      </fieldset>
      {err && <div className="alert-inline" role="alert">{err}</div>}
    </Modal>
  );
}

function EditKey({ k, onClose, onSaved }) {
  const [name, setName] = useState(k.name);
  const [exp, setExp] = useState('keep');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const toast = useToast();
  const dirty = name.trim() !== k.name || exp !== 'keep';
  const save = async () => {
    if (!name.trim()) { setErr('Nhập tên.'); return; }
    setBusy(true); setErr('');
    try {
      const r = await put('/api/SshKeys/' + k.id, { name: name.trim(), expiresInDays: exp === 'keep' ? null : +exp });
      toast(r.message, 'ok'); onSaved(); onClose();
    } catch (ex) { setErr(ex.message); } finally { setBusy(false); }
  };
  return (
    <Modal open onClose={onClose} busy={busy} title="Sửa SSH key" description={k.fingerprint}
      footer={<><button className="btn" onClick={onClose} disabled={busy}>Hủy</button><button className="btn btn-primary" onClick={save} disabled={busy || !dirty}>{busy ? 'Đang lưu…' : 'Lưu thay đổi'}</button></>}>
      <Field label="Tên gợi nhớ"><input className="input" value={name} onChange={e => setName(e.target.value)} maxLength={60} autoFocus /></Field>
      <Field label="Hạn dùng" hint={k.expiresAt ? `Hiện tại: hết hạn ${fmtDate(k.expiresAt)}` : 'Hiện tại: không hết hạn'}>
        <select className="input" value={exp} onChange={e => setExp(e.target.value)}>
          <option value="keep">Giữ nguyên</option>
          {EXPIRY.map(([v, l]) => <option key={v} value={v}>{v ? 'Gia hạn ' + l + ' kể từ hôm nay' : l}</option>)}
        </select>
      </Field>
      {err && <div className="alert-inline" role="alert">{err}</div>}
    </Modal>
  );
}

export default function Keys({ params }) {
  const r = useLoad(() => get('/api/SshKeys'), []);
  const toast = useToast();
  const confirm = useConfirm();
  const [filter, setFilter] = useState('active');
  const [create, setCreate] = useState(!!params.get('new'));
  const [edit, setEdit] = useState(null);
  useEffect(() => { if (params.get('new')) clearParams('keys'); }, [params]);

  const sys = r.data?.systemKey;
  const keys = r.data?.keys || [];
  const rows = useMemo(() => keys.filter(k => filter === 'all' || (filter === 'active' ? k.status === 'Active' : k.status === 'Revoked')), [keys, filter]);

  const revoke = async k => {
    if (!await confirm({ title: `Thu hồi “${k.name}”?`, body: `Key bị xóa khỏi authorized_keys trên ${k.servers.map(s => s.name).join(', ')}. Ai đang dùng key này sẽ không SSH vào được nữa.`, confirmText: 'Thu hồi key', danger: true })) return;
    try { const x = await del('/api/SshKeys/' + k.id); toast(x.message, 'ok'); r.reload(); } catch (ex) { toast(ex.message, 'bad'); }
  };
  const purge = async k => {
    if (!await confirm({ title: `Xóa bản ghi “${k.name}”?`, body: 'Key đã bị thu hồi khỏi server; thao tác này chỉ xóa nó khỏi danh sách. Nhật ký vẫn giữ lịch sử.', confirmText: 'Xóa bản ghi', danger: true })) return;
    try { const x = await del(`/api/SshKeys/${k.id}/record`); toast(x.message, 'ok'); r.reload(); } catch (ex) { toast(ex.message, 'bad'); }
  };
  const bulkRevoke = async (sel, clear) => {
    const act = sel.filter(k => k.status === 'Active');
    const rev = sel.filter(k => k.status === 'Revoked');
    if (!await confirm({ title: `Xử lý ${sel.length} key?`, body: `${act.length} key đang dùng sẽ bị thu hồi khỏi server; ${rev.length} key đã thu hồi sẽ bị xóa bản ghi.`, confirmText: 'Tiếp tục', danger: true, requireText: 'THU HOI' })) return;
    let ok = 0;
    for (const k of act) { try { await del('/api/SshKeys/' + k.id); ok++; } catch { /* báo ở dưới */ } }
    for (const k of rev) { try { await del(`/api/SshKeys/${k.id}/record`); ok++; } catch { /* báo ở dưới */ } }
    toast(`Đã xử lý ${ok}/${sel.length} key.`, ok === sel.length ? 'ok' : 'bad'); clear(); r.reload();
  };

  const columns = [
    { key: 'name', header: 'Tên', sort: true, render: k => <div><b>{k.name}</b><div className="faint" style={{ fontSize: 12.5 }}>{k.keyType}</div></div> },
    { key: 'fingerprint', header: 'Dấu vân tay', render: k => <span className="copy-row"><span className="mono truncate" style={{ maxWidth: 220 }} title={k.fingerprint}>{k.fingerprint}</span><Copy text={k.fingerprint} label="Sao chép dấu vân tay" /></span> },
    { key: 'servers', header: 'Server', render: k => <div className="chips">{k.servers.map(s => <Badge key={s.id} plain>{s.name}</Badge>)}</div> },
    { key: 'status', header: 'Trạng thái', sort: k => keyState(k).label, render: k => { const s = keyState(k); return <Badge kind={s.kind}>{s.label}</Badge>; } },
    { key: 'expiresAt', header: 'Hết hạn', sort: k => k.expiresAt || '9999', render: k => <span className="muted">{k.status === 'Revoked' ? 'Thu hồi ' + relTime(k.revokedAt) : k.expiresAt ? fmtDate(k.expiresAt) : 'Không hết hạn'}</span> },
    { key: 'createdAt', header: 'Cấp lúc', sort: true, render: k => <span className="muted" title={k.createdBy || ''}>{fmtDateTime(k.createdAt)}</span> },
    { key: 'actions', header: <span className="sr-only">Thao tác</span>, className: 'actions', render: k => k.status === 'Active' ? <>
      <button className="btn btn-ghost btn-sm btn-icon" title="Sửa" aria-label={`Sửa ${k.name}`} onClick={() => setEdit(k)}><LuPencil /></button>
      <button className="btn btn-danger btn-sm" onClick={() => revoke(k)}><LuBan />Thu hồi</button>
    </> : <button className="btn btn-ghost btn-sm" style={{ color: 'var(--bad)' }} onClick={() => purge(k)}><LuTrash2 />Xóa bản ghi</button> }
  ];

  return (
    <>
      <PageHead title="SSH key" actions={<>
        <button className="btn" onClick={r.reload} disabled={r.loading}><LuRefreshCw />Làm mới</button>
        <button className="btn btn-primary" onClick={() => setCreate(true)} disabled={!sys}><LuKeyRound />Cấp key mới</button>
      </>}>Quyền SSH vào các server được giám sát. Thu hồi key khi thành viên rời nhóm hoặc mất máy.</PageHead>

      <section className="panel" style={{ marginBottom: 18 }}>
        <div className="panel-head"><div><h2>Key hệ thống</h2><p>NetOps dùng key này để giám sát và điều khiển server. Không thể thu hồi từ đây.</p></div>
          {sys && <Badge kind="ok">Đang dùng</Badge>}</div>
        <div className="panel-body">
          {!sys ? <Skeleton h={60} /> : (
            <div className="keycard">
              <dl className="kv">
                <dt>Tên</dt><dd><b>{sys.name}</b> <span className="faint">{sys.keyType}</span></dd>
                <dt>Dấu vân tay</dt><dd><span className="copy-row"><span className="mono">{sys.fingerprint}</span><Copy text={sys.fingerprint} /></span></dd>
              </dl>
              <div className="chips" style={{ justifyContent: 'flex-end' }}>
                {sys.servers.map(s => (
                  <Badge key={s.id} kind={s.access === 'GRANTED' ? 'ok' : s.access === 'UNKNOWN' ? '' : 'bad'} title={`${s.user}@${s.host}`}>
                    {s.name} · {s.access === 'GRANTED' ? 'có quyền' : s.access === 'UNKNOWN' ? 'chưa kiểm tra' : 'không vào được'}
                  </Badge>
                ))}
              </div>
            </div>
          )}
        </div>
      </section>

      <DataTable columns={columns} rows={r.data ? rows : null} loading={r.loading} error={r.error} onRetry={r.reload}
        searchText={k => `${k.name} ${k.fingerprint} ${k.keyType} ${k.createdBy || ''}`} searchPlaceholder="Tìm theo tên hoặc dấu vân tay"
        initialSort={{ key: 'createdAt', dir: -1 }} selectable caption="Danh sách SSH key"
        rowClass={k => (k.status === 'Revoked' ? 'muted-row' : '')}
        toolbar={<Seg label="Lọc theo trạng thái" value={filter} onChange={setFilter} options={[
          ['active', 'Đang dùng', keys.filter(k => k.status === 'Active').length], ['revoked', 'Đã thu hồi', keys.filter(k => k.status === 'Revoked').length], ['all', 'Tất cả', keys.length]]} />}
        bulk={(sel, clear) => <button className="btn btn-sm btn-danger" onClick={() => bulkRevoke(sel, clear)}><LuBan />Thu hồi / xóa</button>}
        empty={{ title: filter === 'revoked' ? 'Chưa thu hồi key nào' : 'Chưa cấp key nào', text: 'Cấp key để thành viên nhóm SSH vào server bằng máy của mình.',
          action: filter !== 'revoked' && <button className="btn btn-primary" onClick={() => setCreate(true)}><LuKeyRound />Cấp key mới</button> }} />

      {create && sys && <CreateKey servers={sys.servers} existing={keys} onClose={() => setCreate(false)} onSaved={r.reload} />}
      {edit && <EditKey k={edit} onClose={() => setEdit(null)} onSaved={r.reload} />}
    </>
  );
}
