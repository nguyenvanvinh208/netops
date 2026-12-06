// Cảnh báo: R (lọc, xem chi tiết + log) · U (ghi nhận, đóng) · D (xóa cảnh báo đã đóng). Có thao tác hàng loạt.
// Cảnh báo do AlertEngine tự tạo, nên không có nút "Thêm".
import { useEffect, useState } from 'react';
import { LuCheck, LuCircleCheck, LuTrash2, LuRefreshCw, LuX } from 'react-icons/lu';
import { del, get, post } from '../lib/api.js';
import { useLoad } from '../lib/hooks.js';
import { fmtDateTime, fmtDuration, relTime, toDate } from '../lib/format.js';
import DataTable from '../components/DataTable.jsx';
import { Badge, PageHead, Seg, Skeleton, useConfirm, useToast } from '../components/ui.jsx';
import { useApp } from '../App.jsx';
import { ALERT_KIND } from './Analytics.jsx';

const unitOf = k => (['cpu', 'ram', 'disk'].includes(k) ? '%' : '');

/** Log từ server ghi giờ UTC: "[HH:mm:ss] ..." (số đo) hoặc "2026-12-06T14:21:56.123Z ..." (docker). Đổi sang giờ máy người xem. */
const pad = n => String(n).padStart(2, '0');
const hms = d => `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
function localLine(line, refIso) {
  const iso = /^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(\.\d+)?Z\s?/.exec(line);
  if (iso) { const d = new Date(iso[1] + 'Z'); return isNaN(d) ? line : `[${hms(d)}] ` + line.slice(iso[0].length); }
  const t = /^\[(\d\d):(\d\d):(\d\d)\]/.exec(line);
  const ref = toDate(refIso);
  if (t && ref) {
    const d = new Date(Date.UTC(ref.getUTCFullYear(), ref.getUTCMonth(), ref.getUTCDate(), +t[1], +t[2], +t[3]));
    if (d - ref > 12 * 3600000) d.setUTCDate(d.getUTCDate() - 1);          // qua nửa đêm UTC
    else if (ref - d > 12 * 3600000) d.setUTCDate(d.getUTCDate() + 1);
    return `[${hms(d)}]` + line.slice(t[0].length);
  }
  return line;
}

function statusOf(a) {
  if (a.status === 'Resolved') return <Badge>Đã đóng</Badge>;
  if (a.acknowledgedAt) return <Badge kind="brand" title={`${a.acknowledgedBy} · ${fmtDateTime(a.acknowledgedAt)}`}>Đã ghi nhận</Badge>;
  return <Badge kind={a.severity === 'critical' ? 'bad' : 'warn'}>Đang mở</Badge>;
}

function AlertDrawer({ id, onClose, onAction }) {
  const r = useLoad(() => get('/api/Alerts/' + id), [id]);
  useEffect(() => {
    const k = e => { if (e.key === 'Escape') onClose(); };
    window.addEventListener('keydown', k);
    return () => window.removeEventListener('keydown', k);
  }, [onClose]);
  const a = r.data?.alert;
  return (
    <>
      <div className="drawer-bg" onClick={onClose} />
      <aside className="drawer" role="dialog" aria-modal="true" aria-label="Chi tiết cảnh báo">
        <header>
          <h2>{a?.title || 'Đang tải…'}</h2>
          <button className="btn btn-ghost btn-sm btn-icon" onClick={onClose} aria-label="Đóng"><LuX /></button>
        </header>
        <div className="body">
          {r.error && <div className="alert-inline">{r.error.message}</div>}
          {!a && !r.error && <Skeleton h={160} />}
          {a && <>
            <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
              <Badge kind={a.severity === 'critical' ? 'bad' : 'warn'} plain>{a.severity === 'critical' ? 'Nghiêm trọng' : 'Cảnh báo'}</Badge>
              {statusOf(a)}
            </div>
            <p>{a.message}</p>
            <dl className="kv">
              <dt>Loại</dt><dd>{ALERT_KIND[a.kind] || a.kind}</dd>
              <dt>Server</dt><dd>{a.serverName}{a.container && <> · <span className="mono">{a.container}</span></>}</dd>
              {a.value != null && <><dt>Giá trị</dt><dd className="num">{a.value}{unitOf(a.kind)}{a.peakValue != null && ` · đỉnh ${a.peakValue}${unitOf(a.kind)}`}</dd></>}
              <dt>Phát hiện</dt><dd>{fmtDateTime(a.createdAt)}</dd>
              {a.acknowledgedAt && <><dt>Ghi nhận</dt><dd>{a.acknowledgedBy} · {fmtDateTime(a.acknowledgedAt)}</dd></>}
              {a.resolvedAt && <><dt>Đóng lúc</dt><dd>{fmtDateTime(a.resolvedAt)}</dd></>}
              <dt>Kéo dài</dt><dd>{fmtDuration(a.durationSeconds)}</dd>
              {a.container && <><dt>Tự khởi động lại</dt><dd>{r.data.restarts} lần</dd></>}
            </dl>
            <div>
              <h3 style={{ marginBottom: 8 }}>{a.container ? 'Log container gần nhất' : 'Số đo quanh thời điểm cảnh báo'}</h3>
              <pre className="mono" style={{ margin: 0, padding: 12, borderRadius: 10, background: 'var(--sunken)', overflow: 'auto', maxHeight: 280, fontSize: 12, whiteSpace: 'pre-wrap' }}>
                {r.data.logs.length ? r.data.logs.map(l => localLine(l, a.createdAt)).join('\n') : 'Không có dữ liệu.'}
              </pre>
            </div>
            {a.status === 'Active' && (
              <div style={{ display: 'flex', gap: 8 }}>
                {!a.acknowledgedAt && <button className="btn" onClick={() => onAction('ack', a).then(r.reload)}><LuCheck />Ghi nhận</button>}
                <button className="btn btn-primary" onClick={() => onAction('resolve', a).then(onClose)}><LuCircleCheck />Đóng cảnh báo</button>
              </div>
            )}
          </>}
        </div>
      </aside>
    </>
  );
}

export default function Alerts() {
  const [filter, setFilter] = useState('active');
  const r = useLoad(() => get(`/api/Alerts?filter=${filter}&take=200`), [filter], { interval: 30000 });
  const { refreshCounts } = useApp();
  const toast = useToast();
  const confirm = useConfirm();
  const [detail, setDetail] = useState(null);
  const d = r.data;

  const after = () => { r.reload(); refreshCounts(); };
  const act = async (kind, a) => {
    try {
      if (kind === 'delete') {
        if (!await confirm({ title: 'Xóa cảnh báo này?', body: `“${a.title}” sẽ bị xóa khỏi lịch sử và không còn tính vào thống kê.`, confirmText: 'Xóa cảnh báo', danger: true })) return;
        await del('/api/Alerts/' + a.id);
      } else await post(`/api/Alerts/${a.id}/${kind}`);
      toast(kind === 'ack' ? 'Đã ghi nhận cảnh báo.' : kind === 'resolve' ? 'Đã đóng cảnh báo.' : 'Đã xóa cảnh báo.', 'ok');
      after();
    } catch (ex) { toast(ex.message, 'bad'); }
  };
  const bulk = async (sel, clear, kind) => {
    const targets = kind === 'delete' ? sel.filter(a => a.status !== 'Active') : kind === 'ack' ? sel.filter(a => a.status === 'Active' && !a.acknowledgedAt) : sel.filter(a => a.status === 'Active');
    if (!targets.length) { toast(kind === 'delete' ? 'Chỉ xóa được cảnh báo đã đóng.' : 'Không có cảnh báo phù hợp trong các dòng đã chọn.', 'bad'); return; }
    if (kind !== 'ack' && !await confirm({ title: `${kind === 'delete' ? 'Xóa' : 'Đóng'} ${targets.length} cảnh báo?`,
      body: kind === 'delete' ? 'Các cảnh báo đã đóng sẽ bị xóa khỏi lịch sử.' : 'Nếu sự cố vẫn còn, hệ thống sẽ tự tạo cảnh báo mới ở chu kỳ giám sát kế tiếp.',
      confirmText: kind === 'delete' ? 'Xóa' : 'Đóng cảnh báo', danger: kind === 'delete' })) return;
    let ok = 0;
    for (const a of targets) {
      try { kind === 'delete' ? await del('/api/Alerts/' + a.id) : await post(`/api/Alerts/${a.id}/${kind}`); ok++; } catch { /* đếm ở dưới */ }
    }
    toast(`Đã xử lý ${ok}/${targets.length} cảnh báo${sel.length > targets.length ? ` (bỏ qua ${sel.length - targets.length} dòng không phù hợp)` : ''}.`, ok === targets.length ? 'ok' : 'bad');
    clear(); after();
  };

  const columns = [
    { key: 'severity', header: 'Mức độ', sort: a => (a.severity === 'critical' ? 0 : 1), render: a => <Badge kind={a.severity === 'critical' ? 'bad' : 'warn'} plain>{a.severity === 'critical' ? 'Nghiêm trọng' : 'Cảnh báo'}</Badge> },
    { key: 'title', header: 'Cảnh báo', sort: true, className: 'wrap', render: a => <div style={{ minWidth: 220 }}><b>{a.title}</b><div className="faint truncate" style={{ fontSize: 12.5 }}>{a.message}</div></div> },
    { key: 'serverName', header: 'Nguồn', sort: true, render: a => <span>{a.serverName}{a.container && <div className="mono faint">{a.container}</div>}</span> },
    { key: 'value', header: 'Giá trị', align: 'right', sort: a => a.peakValue ?? a.value, render: a => a.value == null ? <span className="faint">—</span> : <span className="num">{a.value}{unitOf(a.kind)}{a.peakValue != null && a.peakValue !== a.value && <span className="faint"> / {a.peakValue}</span>}</span> },
    { key: 'status', header: 'Trạng thái', sort: a => (a.status === 'Active' ? (a.acknowledgedAt ? 1 : 0) : 2), render: statusOf },
    { key: 'createdAt', header: 'Phát hiện', sort: true, render: a => <div title={fmtDateTime(a.createdAt)}><span>{relTime(a.createdAt)}</span>
      <div className="faint" style={{ fontSize: 12.5 }}>{a.status === 'Active' ? 'đã kéo dài ' : 'kéo dài '}{fmtDuration(a.durationSeconds)}</div></div> },
    { key: 'actions', header: <span className="sr-only">Thao tác</span>, className: 'actions', render: a => a.status === 'Active' ? <>
      {!a.acknowledgedAt && <button className="btn btn-ghost btn-sm btn-icon" title="Ghi nhận" aria-label={`Ghi nhận ${a.title}`} onClick={() => act('ack', a)}><LuCheck /></button>}
      <button className="btn btn-sm" onClick={() => act('resolve', a)}><LuCircleCheck />Đóng</button>
    </> : <button className="btn btn-ghost btn-sm btn-icon" title="Xóa" aria-label={`Xóa cảnh báo ${a.title}`} style={{ color: 'var(--bad)' }} onClick={() => act('delete', a)}><LuTrash2 /></button> }
  ];

  return (
    <>
      <PageHead title="Cảnh báo" actions={<button className="btn" onClick={r.reload} disabled={r.loading}><LuRefreshCw />Làm mới</button>}>
        Cảnh báo do hệ thống giám sát tự tạo khi vượt ngưỡng hoặc container dừng. Ghi nhận để báo cho nhóm biết bạn đang xử lý.
      </PageHead>
      {d && <div className="stat-line" style={{ marginBottom: 14 }}>
        <span><b style={{ color: d.critical ? 'var(--bad)' : undefined }}>{d.critical}</b>nghiêm trọng đang mở</span>
        <span><b>{d.active}</b>đang mở</span>
        <span><b>{d.resolved24h}</b>đã đóng trong 24 giờ</span>
      </div>}
      <DataTable columns={columns} rows={d ? d.items : null} loading={r.loading} error={r.error} onRetry={r.reload}
        searchText={a => `${a.title} ${a.message} ${a.serverName} ${a.container || ''} ${ALERT_KIND[a.kind] || ''}`} searchPlaceholder="Tìm theo nội dung, server, container"
        selectable onRowClick={a => setDetail(a.id)} caption="Danh sách cảnh báo"
        toolbar={<Seg label="Lọc cảnh báo" value={filter} onChange={setFilter} options={[['active', 'Đang mở', d?.active], ['critical', 'Nghiêm trọng', d?.critical], ['resolved', 'Đã đóng'], ['all', 'Tất cả']]} />}
        bulk={(sel, clear) => <>
          <button className="btn btn-sm" onClick={() => bulk(sel, clear, 'ack')}><LuCheck />Ghi nhận</button>
          <button className="btn btn-sm" onClick={() => bulk(sel, clear, 'resolve')}><LuCircleCheck />Đóng</button>
          <button className="btn btn-sm btn-danger" onClick={() => bulk(sel, clear, 'delete')}><LuTrash2 />Xóa</button>
        </>}
        empty={filter === 'active' || filter === 'critical'
          ? { title: 'Không có cảnh báo nào đang mở', text: 'Mọi server và container đều trong ngưỡng an toàn.' }
          : { title: 'Chưa có cảnh báo', text: 'Lịch sử cảnh báo sẽ hiện ở đây.' }} />
      {detail && <AlertDrawer id={detail} onClose={() => setDetail(null)} onAction={act} />}
    </>
  );
}
