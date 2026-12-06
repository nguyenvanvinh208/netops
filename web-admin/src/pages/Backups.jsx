// Sao lưu: 2 bảng dữ liệu
//  - Bản sao lưu: C (sao lưu ngay) · R (lọc) · D (xóa) + tải về, khôi phục (gõ tên DB để xác nhận)
//  - Lịch tự động: C (tạo lịch) · R · U (sửa, bật/tắt) · D (xóa lịch)
// Giờ trong lịch được lưu theo UTC trên server; giao diện nhập/hiển thị theo giờ máy người dùng.
import { useEffect, useMemo, useState } from 'react';
import { LuDatabase, LuDownload, LuArchiveRestore, LuTrash2, LuRefreshCw, LuPencil, LuCalendarPlus } from 'react-icons/lu';
import { del, download, get, post, put } from '../lib/api.js';
import { clearParams, useLoad } from '../lib/hooks.js';
import { fmtBytes, fmtDateTime, fmtDuration, relTime, toDate } from '../lib/format.js';
import DataTable from '../components/DataTable.jsx';
import { Badge, Field, Modal, PageHead, Switch, useConfirm, useToast } from '../components/ui.jsx';

const STORAGE = { AzureBlob: 'Azure Hot', AzureCool: 'Azure Cool', Local: 'Ổ đĩa server' };
const FREQ = { Daily: 'Hàng ngày', Weekly: 'Hàng tuần', Monthly: 'Hàng tháng' };
const STATUS = { Success: ['ok', 'Thành công'], Failed: ['bad', 'Thất bại'], Running: ['brand', 'Đang chạy'], Deleted: ['', 'Đã xóa (quá hạn)'] };

// chuyển giờ UTC <-> giờ địa phương (phút trong ngày)
const OFFSET = -new Date().getTimezoneOffset();          // vd Việt Nam = +420
const tzName = () => 'UTC' + (OFFSET >= 0 ? '+' : '−') + Math.floor(Math.abs(OFFSET) / 60) + (OFFSET % 60 ? ':' + String(Math.abs(OFFSET) % 60).padStart(2, '0') : '');
const toLocal = (h, m) => { const t = ((h * 60 + m + OFFSET) % 1440 + 1440) % 1440; return [Math.floor(t / 60), t % 60]; };
const toUtc = (h, m) => { const t = ((h * 60 + m - OFFSET) % 1440 + 1440) % 1440; return [Math.floor(t / 60), t % 60]; };
const hhmm = (h, m) => String(h).padStart(2, '0') + ':' + String(m).padStart(2, '0');

function describe(s) {
  if (!s.exists) return 'Chưa có lịch';
  const [h, m] = toLocal(s.hour, s.minute);
  const when = s.frequency === 'Weekly' ? ' (Chủ nhật theo UTC)' : s.frequency === 'Monthly' ? ' (ngày 1 theo UTC)' : '';
  return `${FREQ[s.frequency]} lúc ${hhmm(h, m)}${when}`;
}

// ---------------------------------------------------------------- sao lưu ngay
function BackupNow({ databases, onClose, onSaved, initial }) {
  const [key, setKey] = useState(initial || databases[0]?.key || '');
  const [compress, setCompress] = useState(true);
  const [storage, setStorage] = useState('AzureBlob');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const toast = useToast();
  const go = async () => {
    setBusy(true); setErr('');
    try { const r = await post(`/api/Databases/${key}/backups`, { compress, storage }); toast(r.message, 'ok'); onSaved(); onClose(); }
    catch (ex) { setErr(ex.message); } finally { setBusy(false); }
  };
  return (
    <Modal open onClose={onClose} busy={busy} title="Sao lưu ngay" description="Bản sao lưu chạy nền trên server database; danh sách tự cập nhật khi xong."
      footer={<><button className="btn" onClick={onClose} disabled={busy}>Hủy</button><button className="btn btn-primary" onClick={go} disabled={busy || !key}>{busy ? 'Đang gửi…' : 'Bắt đầu sao lưu'}</button></>}>
      <Field label="Database">
        <select className="input" value={key} onChange={e => setKey(e.target.value)}>{databases.map(d => <option key={d.key} value={d.key}>{d.name} ({d.engine} · {d.database})</option>)}</select>
      </Field>
      <Field label="Nơi lưu" hint={storage === 'Local' ? 'Chỉ nên dùng để thử: mất server là mất luôn bản sao lưu.' : 'Cool rẻ hơn khi lưu lâu, phí đọc cao hơn.'}>
        <select className="input" value={storage} onChange={e => setStorage(e.target.value)}>{Object.entries(STORAGE).map(([v, l]) => <option key={v} value={v}>{l}</option>)}</select>
      </Field>
      <label className="checks"><label><input type="checkbox" checked={compress} onChange={e => setCompress(e.target.checked)} />Nén gzip (nhỏ hơn, lâu hơn một chút)</label></label>
      {err && <div className="alert-inline" role="alert">{err}</div>}
    </Modal>
  );
}

// ---------------------------------------------------------------- tạo / sửa lịch
function ScheduleForm({ s, onClose, onSaved }) {
  const isNew = !s.exists;
  const [lh, lm] = isNew ? [2, 0] : toLocal(s.hour, s.minute);
  const [f, setF] = useState({ enabled: isNew ? true : s.enabled, frequency: s.frequency || 'Daily', time: hhmm(lh, lm), compress: s.compress ?? true, storage: s.storage || 'AzureBlob', retentionDays: s.retentionDays ?? 30 });
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const toast = useToast();
  const set = k => v => setF(x => ({ ...x, [k]: v }));
  const save = async () => {
    const [h, m] = f.time.split(':').map(Number);
    if (Number.isNaN(h) || Number.isNaN(m)) { setErr('Chọn giờ chạy.'); return; }
    if (!(f.retentionDays >= 1 && f.retentionDays <= 3650)) { setErr('Số ngày giữ từ 1 đến 3650.'); return; }
    const [uh, um] = toUtc(h, m);
    setBusy(true); setErr('');
    try {
      await put(`/api/Databases/${s.dbKey}/schedule`, { enabled: f.enabled, frequency: f.frequency, hour: uh, minute: um, compress: f.compress, storage: f.storage, retentionDays: +f.retentionDays });
      toast(isNew ? `Đã tạo lịch sao lưu cho ${s.name}.` : 'Đã lưu lịch sao lưu.', 'ok'); onSaved(); onClose();
    } catch (ex) { setErr(ex.message); } finally { setBusy(false); }
  };
  return (
    <Modal open onClose={onClose} busy={busy} title={isNew ? 'Tạo lịch sao lưu' : 'Sửa lịch sao lưu'} description={`${s.name} · ${s.engine} · ${s.serverName}`}
      footer={<><button className="btn" onClick={onClose} disabled={busy}>Hủy</button><button className="btn btn-primary" onClick={save} disabled={busy}>{busy ? 'Đang lưu…' : isNew ? 'Tạo lịch' : 'Lưu lịch'}</button></>}>
      <label style={{ display: 'flex', alignItems: 'center', gap: 12 }}><Switch checked={f.enabled} onChange={set('enabled')} label="Bật lịch" /><span>{f.enabled ? 'Đang bật — sẽ tự chạy theo lịch' : 'Tạm tắt — giữ cấu hình, không tự chạy'}</span></label>
      <div className="grid-2e" style={{ gap: 14 }}>
        <Field label="Tần suất" hint={f.frequency === 'Weekly' ? 'Chạy vào Chủ nhật (theo UTC).' : f.frequency === 'Monthly' ? 'Chạy vào ngày 1 hàng tháng (theo UTC).' : undefined}>
          <select className="input" value={f.frequency} onChange={e => set('frequency')(e.target.value)}>{Object.entries(FREQ).map(([v, l]) => <option key={v} value={v}>{l}</option>)}</select>
        </Field>
        <Field label={`Giờ chạy (${tzName()})`} hint="Nên chọn giờ ít người dùng, ví dụ 02:00.">
          <input className="input" type="time" value={f.time} onChange={e => set('time')(e.target.value)} />
        </Field>
        <Field label="Nơi lưu">
          <select className="input" value={f.storage} onChange={e => set('storage')(e.target.value)}>{Object.entries(STORAGE).map(([v, l]) => <option key={v} value={v}>{l}</option>)}</select>
        </Field>
        <Field label="Giữ bản sao lưu (ngày)" hint="Bản cũ hơn sẽ tự bị xóa.">
          <input className="input" type="number" min={1} max={3650} value={f.retentionDays} onChange={e => set('retentionDays')(e.target.value)} />
        </Field>
      </div>
      <label className="checks"><label><input type="checkbox" checked={f.compress} onChange={e => set('compress')(e.target.checked)} />Nén gzip</label></label>
      {err && <div className="alert-inline" role="alert">{err}</div>}
    </Modal>
  );
}

// ---------------------------------------------------------------- tab Bản sao lưu
function Records({ params, schedules }) {
  const [db, setDb] = useState('');
  const [status, setStatus] = useState('');
  const [kind, setKind] = useState('');
  const [now, setNow] = useState(params.get('new') ? {} : null);
  const toast = useToast();
  const confirm = useConfirm();
  const q = new URLSearchParams({ take: '500', ...(db && { dbKey: db }), ...(status && { status }), ...(kind && { kind }) });
  const r = useLoad(() => get('/api/Admin/backups?' + q), [db, status, kind]);
  useEffect(() => { if (params.get('new')) clearParams('backups'); }, [params]);
  const running = r.data?.items.some(b => b.status === 'Running');
  useEffect(() => {    // còn bản đang chạy thì hỏi lại mỗi 5 giây
    if (!running) return undefined;
    const t = setInterval(r.reload, 5000);
    return () => clearInterval(t);
  }, [running, r.reload]);

  const dbs = useMemo(() => (r.data?.databases || []).map(d => ({ key: d.key, name: d.name, engine: d.engine, database: d.database })), [r.data]);
  const dbName = k => dbs.find(d => d.key === k)?.name || k;

  const restore = async b => {
    const d = dbs.find(x => x.key === b.dbKey);
    if (!await confirm({ title: `Khôi phục ${dbName(b.dbKey)}?`,
      body: `Dữ liệu hiện tại của database “${d?.database}” sẽ bị GHI ĐÈ bằng bản sao lưu lúc ${fmtDateTime(b.startedAt)}. Nên sao lưu bản hiện tại trước. Không thể hoàn tác.`,
      confirmText: 'Khôi phục', danger: true, requireText: d?.database || b.dbKey })) return;
    try { const x = await post(`/api/Backups/${b.id}/restore`); toast(x.message, 'ok', 7000); } catch (ex) { toast(ex.message, 'bad'); }
  };
  const remove = async b => {
    if (!await confirm({ title: 'Xóa bản sao lưu?', body: `${b.fileName} (${b.size}) sẽ bị xóa khỏi ${STORAGE[b.storage] || b.storage}. Không thể khôi phục từ bản này nữa.`, confirmText: 'Xóa bản sao lưu', danger: true })) return;
    try { const x = await del('/api/Backups/' + b.id); toast(x.message || 'Đã xóa bản sao lưu.', 'ok'); r.reload(); } catch (ex) { toast(ex.message, 'bad'); }
  };
  const dl = async b => {
    toast(`Đang tải ${b.fileName}…`, 'info');
    try { await download(`/api/Backups/${b.id}/download`, b.fileName); } catch (ex) { toast(ex.message, 'bad'); }
  };
  const bulkDelete = async (sel, clear) => {
    const t = sel.filter(b => b.status !== 'Running');
    if (!await confirm({ title: `Xóa ${t.length} bản sao lưu?`, body: `Tổng ${fmtBytes(t.reduce((a, b) => a + b.sizeBytes, 0))}. Không thể hoàn tác.`, confirmText: 'Xóa', danger: true, requireText: 'XOA' })) return;
    let ok = 0;
    for (const b of t) { try { await del('/api/Backups/' + b.id); ok++; } catch { /* đếm ở dưới */ } }
    toast(`Đã xóa ${ok}/${t.length} bản sao lưu.`, ok === t.length ? 'ok' : 'bad'); clear(); r.reload();
  };

  const items = r.data?.items || [];
  const ok = items.filter(b => b.status === 'Success');
  const columns = [
    { key: 'dbKey', header: 'Database', sort: b => dbName(b.dbKey), render: b => <div><b>{dbName(b.dbKey)}</b><div className="mono faint truncate" style={{ fontSize: 12, maxWidth: 260 }} title={b.fileName}>{b.fileName}</div></div> },
    { key: 'kind', header: 'Loại', sort: true, render: b => <Badge plain kind={b.kind === 'Scheduled' ? 'brand' : ''}>{b.kind === 'Scheduled' ? 'Theo lịch' : 'Thủ công'}</Badge> },
    { key: 'storage', header: 'Nơi lưu', sort: true, render: b => <span className="muted">{STORAGE[b.storage] || b.storage}</span> },
    { key: 'sizeBytes', header: 'Dung lượng', sort: true, align: 'right', render: b => <span className="num">{b.status === 'Success' ? fmtBytes(b.sizeBytes) : '—'}</span> },
    { key: 'status', header: 'Trạng thái', sort: true, render: b => { const [k, l] = STATUS[b.status] || ['', b.status]; return <Badge kind={k} title={b.message}>{l}</Badge>; } },
    { key: 'startedAt', header: 'Bắt đầu', sort: true, render: b => <div title={fmtDateTime(b.startedAt)}><span>{relTime(b.startedAt)}</span>
      <div className="faint" style={{ fontSize: 12.5 }}>{b.finishedAt ? 'chạy ' + fmtDuration((toDate(b.finishedAt) - toDate(b.startedAt)) / 1000) : 'đang chạy…'}{b.createdBy && b.createdBy !== 'system' ? ' · ' + b.createdBy.split('@')[0] : ''}</div></div> },
    { key: 'actions', header: <span className="sr-only">Thao tác</span>, className: 'actions', render: b => <>
      {b.status === 'Success' && <>
        <button className="btn btn-ghost btn-sm btn-icon" title="Tải về" aria-label={`Tải ${b.fileName}`} onClick={() => dl(b)}><LuDownload /></button>
        <button className="btn btn-sm" onClick={() => restore(b)}><LuArchiveRestore />Khôi phục</button>
      </>}
      {b.status !== 'Running' && <button className="btn btn-ghost btn-sm btn-icon" title="Xóa" aria-label={`Xóa ${b.fileName}`} style={{ color: 'var(--bad)' }} onClick={() => remove(b)}><LuTrash2 /></button>}
    </> }
  ];

  return (
    <>
      {r.data && <div className="stat-line" style={{ marginBottom: 14 }}>
        <span><b>{r.data.total}</b>bản sao lưu</span>
        <span><b>{fmtBytes(ok.reduce((a, b) => a + b.sizeBytes, 0))}</b>tổng dung lượng</span>
        <span><b style={{ color: items.some(b => b.status === 'Failed') ? 'var(--bad)' : undefined }}>{items.filter(b => b.status === 'Failed').length}</b>thất bại</span>
        <span><b>{schedules?.filter(s => s.enabled).length ?? '—'}</b>lịch đang bật</span>
      </div>}
      <DataTable columns={columns} rows={r.data ? items : null} loading={r.loading} error={r.error} onRetry={r.reload}
        searchText={b => `${b.fileName} ${dbName(b.dbKey)} ${b.createdBy || ''} ${b.message || ''}`} searchPlaceholder="Tìm theo tên file"
        initialSort={{ key: 'startedAt', dir: -1 }} selectable caption="Danh sách bản sao lưu"
        toolbar={<div className="filters">
          <select className="input table-select" value={db} onChange={e => setDb(e.target.value)} aria-label="Lọc theo database">
            <option value="">Mọi database</option>{dbs.map(d => <option key={d.key} value={d.key}>{d.name}</option>)}
          </select>
          <select className="input table-select" value={status} onChange={e => setStatus(e.target.value)} aria-label="Lọc theo trạng thái">
            <option value="">Mọi trạng thái</option><option value="Success">Thành công</option><option value="Failed">Thất bại</option><option value="Running">Đang chạy</option>
          </select>
          <select className="input table-select" value={kind} onChange={e => setKind(e.target.value)} aria-label="Lọc theo loại">
            <option value="">Mọi loại</option><option value="Manual">Thủ công</option><option value="Scheduled">Theo lịch</option>
          </select>
        </div>}
        actions={<>
          <button className="btn" onClick={r.reload} disabled={r.loading} aria-label="Làm mới"><LuRefreshCw /></button>
          <button className="btn btn-primary" onClick={() => setNow({})} disabled={!dbs.length}><LuDatabase />Sao lưu ngay</button>
        </>}
        bulk={(sel, clear) => <button className="btn btn-sm btn-danger" onClick={() => bulkDelete(sel, clear)}><LuTrash2 />Xóa</button>}
        empty={{ title: 'Chưa có bản sao lưu', text: 'Tạo bản sao lưu đầu tiên hoặc bật lịch tự động.', action: <button className="btn btn-primary" onClick={() => setNow({})}><LuDatabase />Sao lưu ngay</button> }} />
      {now && dbs.length > 0 && <BackupNow databases={dbs} onClose={() => setNow(null)} onSaved={r.reload} />}
    </>
  );
}

// ---------------------------------------------------------------- tab Lịch
function Schedules({ s }) {
  const toast = useToast();
  const confirm = useConfirm();
  const [form, setForm] = useState(null);

  const toggle = async x => {
    try {
      await put(`/api/Databases/${x.dbKey}/schedule`, { enabled: !x.enabled, frequency: x.frequency, hour: x.hour, minute: x.minute, compress: x.compress, storage: x.storage, retentionDays: x.retentionDays });
      toast(x.enabled ? `Đã tắt lịch của ${x.name}.` : `Đã bật lịch của ${x.name}.`, 'ok'); s.reload();
    } catch (ex) { toast(ex.message, 'bad'); }
  };
  const remove = async x => {
    if (!await confirm({ title: `Xóa lịch sao lưu của ${x.name}?`, body: 'Database này sẽ không còn được sao lưu tự động. Các bản sao lưu đã có vẫn được giữ.', confirmText: 'Xóa lịch', danger: true })) return;
    try { const r = await del(`/api/Databases/${x.dbKey}/schedule`); toast(r.message, 'ok'); s.reload(); } catch (ex) { toast(ex.message, 'bad'); }
  };

  const columns = [
    { key: 'name', header: 'Database', sort: true, render: x => <div><b>{x.name}</b><div className="faint" style={{ fontSize: 12.5 }}>{x.engine} · {x.database} · {x.serverName}</div></div> },
    { key: 'enabled', header: 'Bật', sort: x => (x.exists ? (x.enabled ? 0 : 1) : 2), render: x => x.exists ? <Switch checked={x.enabled} onChange={() => toggle(x)} label={`Bật lịch ${x.name}`} /> : <span className="faint">—</span> },
    { key: 'frequency', header: 'Lịch chạy', render: x => x.exists ? describe(x) : <Badge kind="warn">Chưa có lịch</Badge> },
    { key: 'storage', header: 'Nơi lưu', render: x => <span className="muted">{x.exists ? `${STORAGE[x.storage] || x.storage}${x.compress ? ' · nén' : ''}` : '—'}</span> },
    { key: 'retentionDays', header: 'Giữ', align: 'right', sort: true, render: x => <span className="num">{x.exists ? x.retentionDays + ' ngày' : '—'}</span> },
    { key: 'lastRunAt', header: 'Lần chạy trước', sort: true, render: x => <span className="muted">{x.lastRunAt ? relTime(x.lastRunAt) : '—'}</span> },
    { key: 'nextRunAt', header: 'Lần chạy tới', sort: true, render: x => <span className="muted" title={fmtDateTime(x.nextRunAt)}>{x.nextRunAt ? fmtDateTime(x.nextRunAt) : x.exists ? 'Đang tắt' : '—'}</span> },
    { key: 'actions', header: <span className="sr-only">Thao tác</span>, className: 'actions', render: x => x.exists ? <>
      <button className="btn btn-ghost btn-sm btn-icon" title="Sửa lịch" aria-label={`Sửa lịch ${x.name}`} onClick={() => setForm(x)}><LuPencil /></button>
      <button className="btn btn-ghost btn-sm btn-icon" title="Xóa lịch" aria-label={`Xóa lịch ${x.name}`} style={{ color: 'var(--bad)' }} onClick={() => remove(x)}><LuTrash2 /></button>
    </> : <button className="btn btn-sm btn-primary" onClick={() => setForm(x)}><LuCalendarPlus />Tạo lịch</button> }
  ];
  return (
    <>
      <DataTable columns={columns} rows={s.data} rowKey="dbKey" loading={s.loading} error={s.error} onRetry={s.reload} caption="Lịch sao lưu"
        empty={{ title: 'Chưa cấu hình database nào', text: 'Khai báo Backup:Databases trong cấu hình API.' }} />
      <p className="footnote">Giờ hiển thị theo {tzName()} của máy bạn; server lưu theo UTC. Mỗi database có tối đa một lịch.</p>
      {form && <ScheduleForm s={form} onClose={() => setForm(null)} onSaved={s.reload} />}
    </>
  );
}

export default function Backups({ params }) {
  const [tab, setTab] = useState('records');
  const s = useLoad(() => get('/api/Admin/schedules'), []);
  const missing = s.data?.filter(x => !x.exists || !x.enabled).length || 0;
  return (
    <>
      <PageHead title="Sao lưu database">Sao lưu PostgreSQL và SQL Server lên Azure Blob; khôi phục khi có sự cố.</PageHead>
      <div className="tabs" role="tablist">
        <button role="tab" aria-selected={tab === 'records'} onClick={() => setTab('records')}>Bản sao lưu</button>
        <button role="tab" aria-selected={tab === 'schedules'} onClick={() => setTab('schedules')}>Lịch tự động<span className="count">{s.data?.length ?? ''}</span>
          {missing > 0 && <span className="badge warn" style={{ marginLeft: 8, height: 20 }}>{missing} chưa chạy</span>}</button>
      </div>
      {tab === 'records' ? <Records params={params} schedules={s.data} /> : <Schedules s={s} />}
    </>
  );
}
