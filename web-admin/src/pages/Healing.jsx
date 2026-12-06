// Tự phục hồi (auto-healing):
//  - Luật đang áp dụng (chỉ đọc, cấu hình trong appsettings / biến môi trường của API)
//  - Chính sách theo container: R · U (bật/tắt tự phục hồi, trạng thái mong muốn) · D (dọn chính sách của container đã bị xóa)
//  - Lịch sử các lần tự phục hồi (chỉ đọc)
import { Fragment, useMemo, useState } from 'react';
import { LuRefreshCw, LuTrash2 } from 'react-icons/lu';
import { del, get, put } from '../lib/api.js';
import { useLoad } from '../lib/hooks.js';
import { fmtDateTime, relTime } from '../lib/format.js';
import DataTable from '../components/DataTable.jsx';
import { Badge, PageHead, Seg, Switch, useConfirm, useToast } from '../components/ui.jsx';

const REASON = { crashed: 'Container dừng bất thường', unhealthy: 'Không đạt health check', high_cpu: 'CPU cao kéo dài', high_ram: 'RAM cao kéo dài' };
const ACTION = { start: 'Khởi động', restart: 'Khởi động lại', give_up: 'Bỏ cuộc' };
const RESULT = { Success: ['ok', 'Thành công'], Failed: ['bad', 'Thất bại'], GaveUp: ['warn', 'Bỏ cuộc'] };

function Rules({ r }) {
  if (!r) return null;
  const items = [
    ['Trạng thái', r.enabled ? 'Đang bật' : 'Đang tắt toàn hệ thống'],
    ['Chu kỳ kiểm tra', `${r.intervalSeconds} giây`],
    ['Ngưỡng server', `CPU ${r.cpuThreshold}% · RAM ${r.ramThreshold}% · Disk ${r.diskThreshold}%`],
    ['Cảnh báo server', `khi vượt ngưỡng ${r.sustainedCycles} chu kỳ liên tiếp (~${r.sustainedCycles * r.intervalSeconds} giây)`],
    ['Ngưỡng container', `CPU ${r.containerCpuThreshold}% · RAM ${r.containerRamThreshold}%${r.healOnHighUsage ? ` · tự khởi động lại khi vượt ${r.sustainedCycles + 1} chu kỳ liên tiếp (~${(r.sustainedCycles + 1) * r.intervalSeconds} giây)` : ' · chỉ cảnh báo'}`],
    ['Giới hạn thử', `${r.maxAttempts} lần trong ${r.windowMinutes} phút, chờ ${[...new Set(r.backoffSeconds)].slice(0, r.maxAttempts).join(' / ')} giây trước mỗi lần`]
  ];
  return (
    <section className="panel" style={{ marginBottom: 18 }}>
      <div className="panel-head"><div><h2>Luật đang áp dụng</h2><p>Đổi trong cấu hình Healing của API rồi khởi động lại container API.</p></div>
        <Badge kind={r.enabled ? 'ok' : 'bad'}>{r.enabled ? 'Đang bật' : 'Đang tắt'}</Badge></div>
      <div className="panel-body"><dl className="kv" style={{ gridTemplateColumns: '190px minmax(0,1fr)' }}>
        {items.map(([k, v]) => <Fragment key={k}><dt>{k}</dt><dd>{v}</dd></Fragment>)}
      </dl></div>
    </section>
  );
}

export default function Healing() {
  const [tab, setTab] = useState('policies');
  const rules = useLoad(() => get('/api/Healing/rules'), []);
  const pol = useLoad(() => get('/api/Healing/policies'), []);
  const ov = useLoad(() => get('/api/Home/overview'), []);
  const hist = useLoad(() => get('/api/Healing?take=200'), [], { interval: 30000 });
  const [result, setResult] = useState('all');
  const toast = useToast();
  const confirm = useConfirm();

  // container còn tồn tại trên server không (để biết chính sách nào là "mồ côi")
  const live = useMemo(() => new Set((ov.data?.containers || []).map(c => c.serverId + ':' + c.name)), [ov.data]);
  const status = useMemo(() => new Map((ov.data?.containers || []).map(c => [c.serverId + ':' + c.name, c])), [ov.data]);
  const orphan = p => ov.data && !live.has(p.serverId + ':' + p.name);

  const update = async (p, patch) => {
    if (patch.desired === 'Stopped' && !await confirm({ title: `Giữ ${p.name} ở trạng thái dừng?`, body: 'Hệ thống sẽ không tự khởi động lại container này. Thay đổi này không dừng container ngay; dùng app để dừng.', confirmText: 'Đồng ý' })) return;
    pol.setData(list => list.map(x => (x.id === p.id ? { ...x, ...patch } : x)));   // cập nhật lạc quan
    try { await put('/api/Healing/policies/' + p.id, patch); toast(`Đã cập nhật chính sách của ${p.name}.`, 'ok'); }
    catch (ex) { toast(ex.message, 'bad'); }
    pol.reload();
  };
  const remove = async p => {
    const gone = orphan(p);
    if (!await confirm({ title: `Xóa chính sách của ${p.name}?`, body: gone
      ? 'Container này không còn trên server. Xóa để dọn danh sách.'
      : 'Container vẫn đang tồn tại nên hệ thống sẽ tạo lại chính sách mặc định ở chu kỳ giám sát kế tiếp.', confirmText: 'Xóa chính sách', danger: true })) return;
    try { const r = await del('/api/Healing/policies/' + p.id); toast(r.message, 'ok'); pol.reload(); } catch (ex) { toast(ex.message, 'bad'); }
  };
  const bulk = async (sel, clear, autoHeal) => {
    let ok = 0;
    for (const p of sel) { try { await put('/api/Healing/policies/' + p.id, { autoHeal }); ok++; } catch { /* đếm ở dưới */ } }
    toast(`${autoHeal ? 'Bật' : 'Tắt'} tự phục hồi cho ${ok}/${sel.length} container.`, ok === sel.length ? 'ok' : 'bad'); clear(); pol.reload();
  };

  const pcols = [
    { key: 'name', header: 'Container', sort: true, render: p => <div><b className="mono" style={{ fontSize: 13.5 }}>{p.name}</b><div className="faint" style={{ fontSize: 12.5 }}>{p.serverName}</div></div> },
    { key: 'now', header: 'Hiện tại', sort: p => status.get(p.serverId + ':' + p.name)?.status || 'zz', render: p => {
      if (orphan(p)) return <Badge>Không còn tồn tại</Badge>;
      const c = status.get(p.serverId + ':' + p.name);
      if (!c) return <span className="faint">—</span>;
      return c.status !== 'Running' ? <Badge kind="bad">Đã dừng</Badge> : c.health === 'unhealthy' ? <Badge kind="warn">Lỗi health check</Badge> : <Badge kind="ok">Đang chạy</Badge>;
    } },
    { key: 'autoHeal', header: 'Tự phục hồi', sort: p => (p.autoHeal ? 0 : 1), render: p => <Switch checked={p.autoHeal} onChange={v => update(p, { autoHeal: v })} label={`Tự phục hồi ${p.name}`} /> },
    { key: 'desired', header: 'Trạng thái mong muốn', sort: true, render: p => (
      <select className="input table-select" value={p.desired} onChange={e => update(p, { desired: e.target.value })} aria-label={`Trạng thái mong muốn của ${p.name}`}>
        <option value="Running">Luôn chạy</option><option value="Stopped">Giữ dừng</option>
      </select>) },
    { key: 'updatedAt', header: 'Cập nhật', sort: true, render: p => <span className="muted" title={fmtDateTime(p.updatedAt)}>{relTime(p.updatedAt)} · {p.updatedBy || 'system'}</span> },
    { key: 'actions', header: <span className="sr-only">Thao tác</span>, className: 'actions', render: p =>
      <button className="btn btn-ghost btn-sm btn-icon" title="Xóa chính sách" aria-label={`Xóa chính sách ${p.name}`} style={{ color: 'var(--bad)' }} onClick={() => remove(p)}><LuTrash2 /></button> }
  ];

  const hcols = [
    { key: 'createdAt', header: 'Thời điểm', sort: true, render: h => <span title={fmtDateTime(h.createdAt)}>{relTime(h.createdAt)}</span> },
    { key: 'container', header: 'Container', sort: true, render: h => <div><span className="mono">{h.container}</span><div className="faint" style={{ fontSize: 12.5 }}>{h.serverName}</div></div> },
    { key: 'reason', header: 'Lý do', sort: true, render: h => REASON[h.reason] || h.reason },
    { key: 'action', header: 'Hành động', render: h => `${ACTION[h.action] || h.action}${h.attempt ? ` (lần ${h.attempt})` : ''}` },
    { key: 'result', header: 'Kết quả', sort: true, render: h => { const [k, l] = RESULT[h.result] || ['', h.result]; return <Badge kind={k} title={h.message}>{l}</Badge>; } },
    { key: 'durationSeconds', header: 'Mất', align: 'right', sort: true, render: h => <span className="num">{h.durationSeconds ? h.durationSeconds.toFixed(1) + ' giây' : '—'}</span> },
    { key: 'message', header: 'Chi tiết', render: h => <span className="faint truncate" style={{ display: 'block', maxWidth: 280 }} title={h.message}>{h.message}</span> }
  ];
  const histRows = (hist.data?.items || []).filter(h => result === 'all' || h.result === result);

  return (
    <>
      <PageHead title="Tự phục hồi" actions={<button className="btn" onClick={() => { pol.reload(); hist.reload(); ov.reload(); }}><LuRefreshCw />Làm mới</button>}>
        Container dừng hoặc lỗi health check sẽ được tự khởi động lại theo luật bên dưới; quá số lần thử thì dừng lại và tạo cảnh báo.
      </PageHead>
      {hist.data && <div className="stat-line" style={{ marginBottom: 14 }}>
        <span><b>{hist.data.today}</b>lần thử hôm nay</span>
        <span><b style={{ color: hist.data.successRate < 80 ? 'var(--bad)' : 'var(--ok)' }}>{hist.data.successRate}%</b>thành công hôm nay</span>
        <span><b>{hist.data.total}</b>lần thử từ trước tới nay</span>
      </div>}
      <Rules r={rules.data} />
      <div className="tabs" role="tablist">
        <button role="tab" aria-selected={tab === 'policies'} onClick={() => setTab('policies')}>Chính sách container<span className="count">{pol.data?.length ?? ''}</span></button>
        <button role="tab" aria-selected={tab === 'history'} onClick={() => setTab('history')}>Lịch sử<span className="count">{hist.data?.items.length ?? ''}</span></button>
      </div>
      {tab === 'policies' ? (
        <DataTable columns={pcols} rows={pol.data} loading={pol.loading} error={pol.error} onRetry={pol.reload} selectable caption="Chính sách tự phục hồi"
          searchText={p => `${p.name} ${p.serverName}`} searchPlaceholder="Tìm container" initialSort={{ key: 'name', dir: 1 }}
          rowClass={p => (orphan(p) ? 'muted-row' : '')}
          bulk={(sel, clear) => <>
            <button className="btn btn-sm" onClick={() => bulk(sel, clear, true)}>Bật tự phục hồi</button>
            <button className="btn btn-sm" onClick={() => bulk(sel, clear, false)}>Tắt tự phục hồi</button>
          </>}
          empty={{ title: 'Chưa có chính sách', text: 'Chính sách được tạo tự động khi hệ thống giám sát thấy container.' }} />
      ) : (
        <DataTable columns={hcols} rows={hist.data ? histRows : null} loading={hist.loading} error={hist.error} onRetry={hist.reload} caption="Lịch sử tự phục hồi"
          searchText={h => `${h.container} ${h.serverName} ${h.message}`} searchPlaceholder="Tìm container" initialSort={{ key: 'createdAt', dir: -1 }}
          toolbar={<Seg label="Lọc kết quả" value={result} onChange={setResult} options={[['all', 'Tất cả'], ['Success', 'Thành công'], ['Failed', 'Thất bại'], ['GaveUp', 'Bỏ cuộc']]} />}
          empty={{ title: 'Chưa có lần tự phục hồi nào', text: 'Khi container gặp sự cố, các lần khởi động lại sẽ hiện ở đây.' }} />
      )}
    </>
  );
}
