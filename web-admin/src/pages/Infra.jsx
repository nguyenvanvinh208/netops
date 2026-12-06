// Hạ tầng: máy ảo Azure của từng server, chính sách tự động (tự bật lại, dựng lại, cài lại container, nâng cấp),
// thao tác (bật / khởi động lại / redeploy / đổi cỡ / GPU / dựng lại), hàng chờ duyệt, tạo & xóa server, lịch sử có nhật ký.
import { useEffect, useMemo, useState } from 'react';
import { LuRefreshCw, LuServer, LuPlus, LuPower, LuRotateCcw, LuMoveRight, LuArrowUpDown, LuCpu, LuHammer,
  LuPackage, LuTrash2, LuCheck, LuX, LuCloud, LuCloudOff, LuLink } from 'react-icons/lu';
import { del, get, post, put } from '../lib/api.js';
import { clearParams, useLoad } from '../lib/hooks.js';
import { fmtDateTime, fmtDuration, relTime } from '../lib/format.js';
import DataTable from '../components/DataTable.jsx';
import { Badge, Field, Modal, PageHead, Seg, Skeleton, Switch, useConfirm, useToast } from '../components/ui.jsx';
import { useApp } from '../App.jsx';

/** Nút / tùy chọn máy GPU. Tắt vì subscription Azure for Students không có hạn mức GPU (đổi thành true nếu có). */
const SHOW_GPU = false;

const KIND = {
  start: 'Bật máy ảo', restart: 'Khởi động lại', redeploy: 'Chuyển host (redeploy)', deallocate: 'Tắt hẳn',
  resize: 'Đổi cỡ máy', rebuild: 'Dựng lại server', gpu: 'Chuyển sang máy GPU', reinstall: 'Cài lại container',
  create: 'Tạo server', delete: 'Xóa server'
};
const STATUS = { AwaitingApproval: ['warn', 'Chờ duyệt'], Running: ['brand', 'Đang chạy'], Success: ['ok', 'Thành công'], Failed: ['bad', 'Thất bại'], Rejected: ['', 'Đã từ chối'] };
const POWER = { running: ['ok', 'Đang chạy'], deallocated: ['', 'Đã tắt hẳn'], stopped: ['warn', 'Đã dừng'], starting: ['brand', 'Đang bật'], stopping: ['warn', 'Đang tắt'], deallocating: ['warn', 'Đang tắt'] };
const ROLES = [['App', 'Ứng dụng'], ['Database', 'Cơ sở dữ liệu'], ['Web', 'Web server'], ['Docker', 'Docker trống']];
const ROLE_LABEL = Object.fromEntries(ROLES);

function StatusBadge({ s }) { const [k, l] = STATUS[s] || ['', s]; return <Badge kind={k}>{l}</Badge>; }

// ---------------------------------------------------------------- nhật ký 1 thao tác
function ActionLog({ id, onClose }) {
  const r = useLoad(() => get('/api/Infra/actions/' + id), [id]);
  const running = r.data?.action.status === 'Running';
  useEffect(() => {
    if (!running) return undefined;
    const t = setInterval(r.reload, 3000);
    return () => clearInterval(t);
  }, [running, r.reload]);
  const a = r.data?.action;
  return (
    <Modal open onClose={onClose} wide title={a ? `#${a.id} · ${a.title}` : 'Nhật ký thao tác'}
      description={a ? `${a.serverName} · ${a.trigger === 'auto' ? 'tự động' : 'thủ công bởi ' + a.requestedBy} · ${fmtDateTime(a.createdAt)}` : ''}
      footer={<button className="btn" onClick={onClose}>Đóng</button>}>
      {!a ? <Skeleton h={160} /> : <>
        <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
          <StatusBadge s={a.status} />
          {a.durationSeconds != null && <span className="faint">{fmtDuration(a.durationSeconds)}</span>}
          {a.approvedBy && <span className="faint">· duyệt bởi {a.approvedBy}</span>}
        </div>
        <p className="muted">{a.reason}</p>
        <pre className="mono" style={{ margin: 0, padding: 12, borderRadius: 10, background: 'var(--sunken)', maxHeight: 360, overflow: 'auto', fontSize: 12, whiteSpace: 'pre-wrap' }}>
          {r.data.log.length ? r.data.log.join('\n') : 'Chưa có bước nào.'}{running ? '\n…' : ''}
        </pre>
      </>}
    </Modal>
  );
}

// ---------------------------------------------------------------- đổi cỡ máy
function ResizeDialog({ server, onClose, onDone }) {
  const r = useLoad(() => get(`/api/Infra/servers/${server.id}/sizes`), [server.id]);
  const [size, setSize] = useState('');
  const [busy, setBusy] = useState(false);
  const toast = useToast();
  const sizes = (r.data?.sizes || []).filter(s => !s.gpu);
  const pick = sizes.find(s => s.name === size);
  const go = async () => {
    setBusy(true);
    try { const x = await post(`/api/Infra/servers/${server.id}/actions`, { kind: 'resize', size }); toast(x.message, 'ok'); onDone(); onClose(); }
    catch (ex) { toast(ex.message, 'bad'); } finally { setBusy(false); }
  };
  return (
    <Modal open onClose={onClose} busy={busy} title={`Đổi cỡ ${server.name}`}
      description="Máy sẽ khởi động lại (gián đoạn vài phút). Cỡ có nhãn “cần tắt máy” phải tắt hẳn rồi bật lại."
      footer={<><button className="btn" onClick={onClose} disabled={busy}>Hủy</button>
        <button className="btn btn-primary" onClick={go} disabled={busy || !size || pick?.current}>{busy ? 'Đang gửi…' : 'Đổi cỡ'}</button></>}>
      {r.error && <div className="alert-inline">{r.error.message}</div>}
      {!r.data && !r.error && <Skeleton h={120} />}
      <div className="role-cards">
        {sizes.map(s => (
          <label key={s.name} className="role-card" style={s.current ? { opacity: .6 } : undefined}>
            <input type="radio" name="size" value={s.name} checked={size === s.name} disabled={s.current} onChange={() => setSize(s.name)} />
            <div><b className="mono">{s.name}</b>
              <span>{s.current ? 'Cỡ hiện tại' : s.inPlace ? 'Đổi tại chỗ, tự khởi động lại' : 'Cần tắt hẳn máy rồi bật lại (lâu hơn)'}</span></div>
          </label>
        ))}
      </div>
    </Modal>
  );
}

// ---------------------------------------------------------------- công thức container
function SpecsDialog({ server, onClose }) {
  const r = useLoad(() => get(`/api/Infra/servers/${server.id}/specs`), [server.id]);
  const toast = useToast();
  const confirm = useConfirm();
  const capture = async () => { try { const x = await post(`/api/Infra/servers/${server.id}/specs/capture`); toast(x.message, 'ok'); r.reload(); } catch (ex) { toast(ex.message, 'bad'); } };
  const forget = async s => {
    if (!await confirm({ title: `Bỏ công thức ${s.name}?`, body: 'Hệ thống sẽ không tự cài lại container này nữa nếu nó biến mất.', confirmText: 'Bỏ công thức', danger: true })) return;
    try { const x = await del(`/api/Infra/servers/${server.id}/specs/${encodeURIComponent(s.name)}`); toast(x.message, 'ok'); r.reload(); } catch (ex) { toast(ex.message, 'bad'); }
  };
  const reinstall = async s => {
    try { const x = await post(`/api/Infra/servers/${server.id}/actions`, { kind: 'reinstall', container: s.name }); toast(x.message, 'ok'); onClose(); } catch (ex) { toast(ex.message, 'bad'); }
  };
  return (
    <Modal open onClose={onClose} wide title={`Container được bảo vệ · ${server.name}`}
      description="Công thức chụp từ docker inspect khi container chạy tốt: image, biến môi trường, cổng, volume. Container biến mất sẽ được dựng lại theo công thức này; dữ liệu trong volume được giữ."
      footer={<><button className="btn" onClick={capture}><LuRefreshCw />Chụp lại ngay</button><button className="btn" onClick={onClose}>Đóng</button></>}>
      {!r.data ? <Skeleton h={120} /> : r.data.length === 0 ? <p className="muted">Chưa có công thức nào. Bấm “Chụp lại ngay” khi server đang online.</p> : (
        <div className="table-wrap"><table>
          <thead><tr><th>Container</th><th>Cổng / volume</th><th>Cách dựng</th><th>Hiện tại</th><th /></tr></thead>
          <tbody>{r.data.map(s => (
            <tr key={s.name}>
              <td className="wrap"><b className="mono">{s.name}</b><div className="faint mono" style={{ fontSize: 12 }}>{s.image}</div></td>
              <td className="wrap" style={{ fontSize: 12.5 }}>{s.ports || '—'}<div className="faint">{s.volumes || 'không có volume'}</div></td>
              <td><Badge plain>{s.method === 'compose' ? 'docker compose' : 'docker run'}</Badge>{s.needsGpu && <> <Badge kind="warn" plain>GPU</Badge></>}</td>
              <td>{s.present ? <Badge kind="ok">Có</Badge> : <Badge kind="bad">Mất</Badge>}</td>
              <td className="actions">
                {!s.present && <button className="btn btn-sm" onClick={() => reinstall(s)}><LuPackage />Cài lại</button>}
                <button className="btn btn-ghost btn-sm btn-icon" title="Bỏ công thức" aria-label={`Bỏ công thức ${s.name}`} style={{ color: 'var(--bad)' }} onClick={() => forget(s)}><LuTrash2 /></button>
              </td>
            </tr>))}</tbody>
        </table></div>
      )}
    </Modal>
  );
}

// ---------------------------------------------------------------- tạo server
function CreateDialog({ status, onClose, onDone }) {
  const [f, setF] = useState({ name: '', role: 'Docker', size: status?.sizeLadder?.[0] || 'Standard_B1s' });
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const toast = useToast();
  const nameOk = /^[a-z][a-z0-9-]{2,40}$/.test(f.name);
  const go = async () => {
    setBusy(true); setErr('');
    try { const x = await post('/api/Infra/servers', f); toast(x.message, 'ok'); onDone(); onClose(); }
    catch (ex) { setErr(ex.message); } finally { setBusy(false); }
  };
  // máy GPU chỉ hiện khi bật SHOW_GPU (tài khoản Azure for Students không có hạn mức GPU nên tạo sẽ luôn lỗi)
  const sizes = [...(status?.sizeLadder || []), ...(SHOW_GPU && status?.gpuSize ? [status.gpuSize] : [])];
  return (
    <Modal open onClose={onClose} busy={busy} wide title="Tạo server mới"
      description="NetOps tạo máy ảo Ubuntu trong cùng VNet với Server 1 (chỉ IP riêng), cài Docker bằng cloud-init, gắn SSH key của NetOps rồi tự đưa vào giám sát. Mất khoảng 3–8 phút và bắt đầu tính tiền trên Azure."
      footer={<><button className="btn" onClick={onClose} disabled={busy}>Hủy</button>
        <button className="btn btn-primary" onClick={go} disabled={busy || !nameOk || !status?.azure?.ready}>{busy ? 'Đang gửi…' : 'Tạo server'}</button></>}>
      {!status?.azure?.ready && <div className="alert-inline">Chưa kết nối Azure: {status?.azure?.error}</div>}
      <div className="grid-2e" style={{ gap: 14 }}>
        <Field label="Tên máy ảo" hint="Chữ thường, số, dấu gạch ngang. Ví dụ: netops-worker1"
          error={f.name && !nameOk ? 'Tên 3–41 ký tự, bắt đầu bằng chữ thường.' : ''}>
          <input className="input mono" value={f.name} onChange={e => setF({ ...f, name: e.target.value.toLowerCase() })} autoFocus spellCheck={false} />
        </Field>
        <Field label="Cỡ máy" hint={f.size === status?.gpuSize ? 'Máy GPU: cần quota GPU trên subscription, chi phí cao.' : 'Có thể đổi cỡ sau.'}>
          <select className="input" value={f.size} onChange={e => setF({ ...f, size: e.target.value })}>{sizes.map(s => <option key={s} value={s}>{s}{s === status?.gpuSize ? ' (GPU)' : ''}</option>)}</select>
        </Field>
      </div>
      <fieldset className="field" style={{ border: 0, padding: 0, margin: 0 }}>
        <span>Vai trò (ứng dụng cài sẵn)</span>
        <div className="role-cards">
          {[['Docker', 'Docker trống', 'Chỉ cài Docker, sẵn sàng triển khai image từ app.'],
            ['Web', 'Web server', 'Cài Nginx (cổng 80).'],
            ['Database', 'Cơ sở dữ liệu', 'Cài PostgreSQL (cổng 5432, volume pgdata, mật khẩu ngẫu nhiên trong biến môi trường).']].map(([v, l, d]) => (
            <label key={v} className="role-card"><input type="radio" name="role" checked={f.role === v} onChange={() => setF({ ...f, role: v })} /><div><b>{l}</b><span>{d}</span></div></label>
          ))}
        </div>
      </fieldset>
      {err && <div className="alert-inline" role="alert">{err}</div>}
    </Modal>
  );
}

// ---------------------------------------------------------------- 1 server
function ServerCard({ s, status, onChanged, onLog }) {
  const toast = useToast();
  const confirm = useConfirm();
  const [dlg, setDlg] = useState(null);
  const [vmName, setVmName] = useState(s.azureVm || '');
  const p = s.policy;
  const hasVm = !!s.azureVm;
  const power = s.vm ? (POWER[s.vm.power] || ['', s.vm.power]) : null;
  const busy = !!s.pending;

  const save = async patch => {
    try { await put(`/api/Infra/servers/${s.id}/policy`, patch); onChanged(); } catch (ex) { toast(ex.message, 'bad'); }
  };
  const act = async (kind, opts = {}) => {
    const texts = {
      start: [`Bật ${s.name}?`, 'Máy ảo sẽ được bật trên Azure.', 'Bật máy'],
      restart: [`Khởi động lại ${s.name}?`, 'Mọi container trên máy dừng khoảng 1–3 phút.', 'Khởi động lại'],
      redeploy: [`Chuyển ${s.name} sang host khác?`, 'Azure tắt máy, chuyển sang máy chủ vật lý khác rồi bật lại (5–15 phút). Dùng khi khởi động lại không giúp được. Ổ đĩa tạm (/mnt) bị xóa.', 'Redeploy'],
      deallocate: [`Tắt hẳn ${s.name}?`, 'Máy ảo dừng và không còn tính tiền CPU. Chính sách “Tự bật lại” của server này sẽ tắt theo; bấm “Bật” để chạy lại.', 'Tắt hẳn'],
      gpu: [`Chuyển ${s.name} sang máy GPU?`, `Đổi sang ${status?.gpuSize}, cài driver NVIDIA và NVIDIA Container Toolkit (20–40 phút). Cần quota GPU, chi phí cao hơn nhiều.`, 'Chuyển sang GPU'],
      rebuild: [`Dựng lại ${s.name}?`, 'Xóa máy ảo hỏng, tạo máy mới cùng tên, cùng IP riêng, cùng cỡ; cài Docker, dựng lại container theo công thức đã lưu và khôi phục database từ bản sao lưu mới nhất trên Azure Blob. Dữ liệu sau lần sao lưu cuối sẽ mất. Ổ OS cũ được giữ để điều tra.', 'Dựng lại'],
      reinstall: [`Cài lại container còn thiếu trên ${s.name}?`, `Dựng lại: ${s.missing.join(', ') || 'các container đang thiếu'}.`, 'Cài lại'],
      delete: [`Xóa server ${s.name}?`, 'Xóa máy ảo, ổ đĩa và card mạng trên Azure; bỏ khỏi danh sách giám sát. Không thể hoàn tác.', 'Xóa server']
    }[kind];
    const danger = ['rebuild', 'delete', 'deallocate', 'gpu'].includes(kind);
    if (!await confirm({ title: texts[0], body: texts[1], confirmText: texts[2], danger, requireText: kind === 'rebuild' || kind === 'delete' ? s.name : undefined })) return;
    try {
      const x = kind === 'delete' ? await del(`/api/Infra/servers/${s.id}`) : await post(`/api/Infra/servers/${s.id}/actions`, { kind, ...opts });
      toast(x.message, 'ok'); onChanged();
    } catch (ex) { toast(ex.message, 'bad'); }
  };

  return (
    <section className="panel infra-card">
      <div className="panel-head">
        <div style={{ display: 'flex', gap: 12, alignItems: 'center', minWidth: 0 }}>
          <span className={'power-dot ' + (s.online ? 'on' : 'down')} aria-label={s.online ? 'Online' : 'Offline'} />
          <div style={{ minWidth: 0 }}>
            <h2 style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>{s.name}
              <Badge plain>{ROLE_LABEL[s.role] || s.role}</Badge>{s.managed && <Badge kind="brand" plain>NetOps tạo</Badge>}{s.self && <Badge plain>chạy API</Badge>}</h2>
            <p className="mono">{s.host}{s.azureVm ? ' · VM ' + s.azureVm : ''}</p>
          </div>
        </div>
        <div style={{ display: 'flex', gap: 6, alignItems: 'center', flexWrap: 'wrap' }}>
          {power && <Badge kind={power[0]}>{power[1]}</Badge>}
          {s.vm && <Badge plain className="mono">{s.vm.size}</Badge>}
        </div>
      </div>
      <div className="panel-body" style={{ display: 'grid', gap: 14 }}>
        <div className="stat-line">
          <span><b>{s.online ? s.cpu + '%' : '—'}</b>CPU</span><span><b>{s.online ? s.ram + '%' : '—'}</b>RAM</span>
          <span><b>{s.online ? s.disk + '%' : '—'}</b>Disk</span>
          {s.gpu && <span><b style={{ fontSize: 14 }}>{s.gpu}</b>GPU</span>}
          <span><b>{s.specs}</b>container được bảo vệ</span>
        </div>

        {s.vmError && hasVm && <div className="alert-inline">{s.vmError}</div>}
        {s.missing.length > 0 && <div className="alert-inline" style={{ background: 'var(--warn-soft)', color: 'var(--warn)' }}>
          Thiếu container: <b>{s.missing.join(', ')}</b>{p.autoReinstall ? ' – hệ thống sẽ tự cài lại.' : ''}</div>}
        {s.needsGpu && !s.gpu && <div className="alert-inline" style={{ background: 'var(--warn-soft)', color: 'var(--warn)' }}>Có container cần GPU nhưng máy không có GPU.</div>}
        {s.pending && (
          <button className="pending" onClick={() => onLog(s.pending.id)}>
            <StatusBadge s={s.pending.status} /><b>{s.pending.title}</b><span className="faint truncate">{s.pending.lastLog || s.pending.reason}</span>
          </button>
        )}

        {!hasVm ? (
          <div className="attach">
            <Field label="Tên máy ảo trên Azure" hint="Gắn để NetOps tự bật lại, redeploy, đổi cỡ, dựng lại server này.">
              <div style={{ display: 'flex', gap: 8 }}>
                <input className="input mono" value={vmName} onChange={e => setVmName(e.target.value)} placeholder="vd netops-server2" spellCheck={false} />
                <button className="btn btn-primary" disabled={!vmName.trim()} onClick={() => save({ azureVm: vmName.trim() })}><LuLink />Gắn</button>
              </div>
            </Field>
          </div>
        ) : (
          <div className="policy">
            <label><Switch checked={p.autoRestart} onChange={v => save({ autoRestart: v })} label="Tự bật lại" disabled={s.self} />
              <span><b>Tự bật lại khi máy chết</b><small>Mất SSH {status?.rules?.offlineMinutesBeforeRestart ?? 3} phút → Start/Restart; thêm {status?.rules?.minutesBeforeRedeploy ?? 8} phút → Redeploy{s.self ? ' · máy chạy API do watchdog Server 3 lo' : ''}</small></span></label>
            <label><Switch checked={p.autoRebuild} onChange={v => save({ autoRebuild: v })} label="Tự dựng lại" disabled={s.self} />
              <span><b>Tự dựng lại nếu vẫn chết</b><small>Sau thêm {status?.rules?.minutesBeforeRebuild ?? 20} phút{p.autoRebuild ? '' : ' · đang tắt'}</small></span></label>
            {p.autoRebuild && <label style={{ paddingLeft: 52 }}><Switch checked={p.rebuildApproval} onChange={v => save({ rebuildApproval: v })} label="Cần duyệt" />
              <span><b>Cần Admin duyệt trước khi dựng lại</b><small>Khuyến nghị bật: dựng lại có thể mất dữ liệu sau lần sao lưu cuối</small></span></label>}
            <label><Switch checked={p.autoReinstall} onChange={v => save({ autoReinstall: v })} label="Tự cài lại container" />
              <span><b>Tự cài lại container bị mất</b><small>Theo công thức đã lưu, giữ volume dữ liệu</small></span></label>
            <div className="scale">
              <span><b>Nâng cấp khi quá tải</b><small>CPU ≥ {status?.rules?.scaleCpuP95 ?? 85}% trong ≥ 80% của {status?.rules?.scaleWindowMinutes ?? 15} phút, hoặc RAM TB ≥ {status?.rules?.scaleRamAvg ?? 90}%</small></span>
              <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                <Seg label="Chế độ nâng cấp" value={p.scaleMode} onChange={v => save({ scaleMode: v })} options={[['Off', 'Tắt'], ['Suggest', 'Đề xuất'], ['Auto', 'Tự động']]} />
                <select className="input table-select" value={p.maxSize} onChange={e => save({ maxSize: e.target.value })} aria-label="Cỡ tối đa" disabled={p.scaleMode === 'Off'}>
                  {(status?.sizeLadder || []).map(z => <option key={z} value={z}>tối đa {z.replace('Standard_', '')}</option>)}
                </select>
              </div>
            </div>
          </div>
        )}

        <div className="infra-actions">
          {hasVm && <>
            {s.vm && s.vm.power !== 'running'
              ? <button className="btn btn-sm" disabled={busy} onClick={() => act('start')}><LuPower />Bật</button>
              : <button className="btn btn-sm" disabled={busy || !s.vm} onClick={() => act('restart')}><LuRotateCcw />Khởi động lại</button>}
            <button className="btn btn-sm" disabled={busy || !s.vm} onClick={() => act('redeploy')}><LuMoveRight />Redeploy</button>
            <button className="btn btn-sm" disabled={busy || !s.vm} onClick={() => setDlg('resize')}><LuArrowUpDown />Đổi cỡ</button>
            {SHOW_GPU && !s.gpu && !s.self && <button className="btn btn-sm" disabled={busy || !s.vm} onClick={() => act('gpu')}><LuCpu />GPU</button>}
            {!s.self && s.vm?.power === 'running' && <button className="btn btn-sm" disabled={busy} onClick={() => act('deallocate')}><LuPower />Tắt hẳn</button>}
            {!s.self && <button className="btn btn-sm btn-danger" disabled={busy} onClick={() => act('rebuild')}><LuHammer />Dựng lại</button>}
          </>}
          <button className="btn btn-sm" onClick={() => setDlg('specs')}><LuPackage />Container ({s.specs})</button>
          {s.missing.length > 0 && <button className="btn btn-sm btn-primary" disabled={busy} onClick={() => act('reinstall')}>Cài lại {s.missing.length} container</button>}
          {s.managed && <button className="btn btn-sm btn-ghost" style={{ color: 'var(--bad)' }} disabled={busy} onClick={() => act('delete')}><LuTrash2 />Xóa server</button>}
          {hasVm && !s.managed && <button className="btn btn-sm btn-ghost" onClick={() => save({ azureVm: '' })} title="Bỏ gắn máy ảo">Bỏ gắn VM</button>}
        </div>
      </div>
      {dlg === 'resize' && <ResizeDialog server={s} onClose={() => setDlg(null)} onDone={onChanged} />}
      {dlg === 'specs' && <SpecsDialog server={s} onClose={() => { setDlg(null); onChanged(); }} />}
    </section>
  );
}

// ---------------------------------------------------------------- trang
export default function Infra({ params }) {
  const status = useLoad(() => get('/api/Infra/status'), []);
  const servers = useLoad(() => get('/api/Infra/servers'), []);
  const actions = useLoad(() => get('/api/Infra/actions?take=200'), []);
  const { refreshCounts } = useApp();
  const toast = useToast();
  const confirm = useConfirm();
  const [log, setLog] = useState(null);
  const [create, setCreate] = useState(!!params.get('new'));
  const [filter, setFilter] = useState('all');
  useEffect(() => { if (params.get('new')) clearParams('infra'); }, [params]);

  const list = actions.data || [];
  const waiting = list.filter(a => a.status === 'AwaitingApproval');
  const running = list.some(a => a.status === 'Running') || (servers.data || []).some(s => s.pending);
  const reloadAll = () => { servers.reload(); actions.reload(); refreshCounts?.(); };
  useEffect(() => {          // có thao tác đang chạy -> cập nhật mỗi 5 giây, không thì 30 giây
    const t = setInterval(() => { if (!document.hidden) reloadAll(); }, running ? 5000 : 30000);
    return () => clearInterval(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [running]);

  const decide = async (a, ok) => {
    if (ok && !await confirm({ title: `Duyệt: ${a.title}?`, body: `${a.serverName}. ${a.reason}`, confirmText: 'Duyệt và thực hiện', danger: a.kind === 'rebuild' || a.kind === 'gpu' })) return;
    try { const x = await post(`/api/Infra/actions/${a.id}/${ok ? 'approve' : 'reject'}`); toast(x.message, 'ok'); reloadAll(); }
    catch (ex) { toast(ex.message, 'bad'); }
  };

  const rows = useMemo(() => list.filter(a => filter === 'all' || (filter === 'auto' ? a.trigger === 'auto' : a.status === filter)), [list, filter]);
  const az = status.data?.azure;
  const columns = [
    { key: 'id', header: '#', sort: true, render: a => <span className="mono faint">#{a.id}</span> },
    { key: 'title', header: 'Thao tác', sort: true, className: 'wrap', render: a => <div><b>{a.title}</b><div className="faint truncate" style={{ fontSize: 12.5, maxWidth: 380 }}>{a.reason}</div></div> },
    { key: 'serverName', header: 'Server', sort: true },
    { key: 'trigger', header: 'Nguồn', sort: true, render: a => a.trigger === 'auto' ? <Badge kind="brand" plain>Tự động</Badge> : <span className="muted">{a.requestedBy}</span> },
    { key: 'status', header: 'Kết quả', sort: true, render: a => <StatusBadge s={a.status} /> },
    { key: 'createdAt', header: 'Thời điểm', sort: true, render: a => <div title={fmtDateTime(a.createdAt)}><span>{relTime(a.createdAt)}</span>
      {a.durationSeconds != null && <div className="faint" style={{ fontSize: 12.5 }}>chạy {fmtDuration(a.durationSeconds)}</div>}</div> }
  ];

  return (
    <>
      <PageHead title="Hạ tầng" actions={<>
        <button className="btn" onClick={() => { status.reload(); servers.reload(); actions.reload(); get('/api/Infra/servers?refresh=true').then(servers.setData).catch(() => {}); }}><LuRefreshCw />Làm mới</button>
        <button className="btn btn-primary" onClick={() => setCreate(true)} disabled={!az?.ready}><LuPlus />Tạo server</button>
      </>}>Máy ảo Azure của từng server: tự bật lại khi chết, tự dựng lại, tự cài lại container bị mất, nâng cấp khi quá tải.</PageHead>

      <div className={'azure-bar' + (az && !az.ready ? ' off' : '')}>
        {az?.ready ? <LuCloud aria-hidden="true" /> : <LuCloudOff aria-hidden="true" />}
        {!status.data ? <span className="faint">Đang kiểm tra kết nối Azure…</span> : az.ready
          ? <span>Đã kết nối Azure bằng <b>{az.auth === 'ManagedIdentity' ? 'Managed Identity' : 'Service Principal'}</b> · resource group <b>{az.resourceGroup}</b> · {az.location}{az.selfVm && <> · API chạy trên <b className="mono">{az.selfVm}</b></>}</span>
          : <span><b>Chưa kết nối Azure.</b> {az.error} Vẫn tự cài lại container được; các thao tác máy ảo cần cấp quyền (xem hướng dẫn mục 11).</span>}
        <span className="grow" />
        {status.data && <Badge kind={status.data.telegram ? 'ok' : ''} plain>Telegram {status.data.telegram ? 'bật' : 'tắt'}</Badge>}
      </div>

      {waiting.length > 0 && (
        <section className="panel approvals">
          <div className="panel-head"><div><h2>Chờ duyệt ({waiting.length})</h2><p>Thao tác tốn tiền hoặc có thể mất dữ liệu cần Admin đồng ý</p></div></div>
          <div className="panel-body">
            <ul className="feed">
              {waiting.map(a => (
                <li key={a.id} style={{ gridTemplateColumns: '10px minmax(0,1fr) auto' }}>
                  <span className="dot warn" />
                  <div style={{ minWidth: 0 }}><div className="t"><b>{a.title}</b> · {a.serverName}</div><div className="s" style={{ whiteSpace: 'normal' }}>{a.reason} · {relTime(a.createdAt)}</div></div>
                  <div style={{ display: 'flex', gap: 6 }}>
                    <button className="btn btn-sm" onClick={() => decide(a, false)}><LuX />Từ chối</button>
                    <button className="btn btn-sm btn-primary" onClick={() => decide(a, true)}><LuCheck />Duyệt</button>
                  </div>
                </li>))}
            </ul>
          </div>
        </section>
      )}

      {servers.error && <div className="alert-inline" style={{ marginBottom: 14 }}>{servers.error.message}</div>}
      <div className="infra-grid">
        {!servers.data && [0, 1].map(i => <Skeleton key={i} h={320} />)}
        {(servers.data || []).map(s => <ServerCard key={s.id} s={s} status={status.data} onChanged={reloadAll} onLog={setLog} />)}
      </div>

      <div className="section-title"><h2>Lịch sử thao tác</h2><p>Bấm một dòng để xem nhật ký từng bước</p></div>
      <DataTable columns={columns} rows={actions.data ? rows : null} loading={actions.loading} error={actions.error} onRetry={actions.reload}
        searchText={a => `${a.title} ${a.serverName} ${a.reason} ${a.requestedBy || ''}`} searchPlaceholder="Tìm thao tác"
        initialSort={{ key: 'id', dir: -1 }} onRowClick={a => setLog(a.id)} caption="Lịch sử thao tác hạ tầng"
        toolbar={<Seg label="Lọc" value={filter} onChange={setFilter} options={[['all', 'Tất cả'], ['auto', 'Tự động'], ['Failed', 'Thất bại'], ['AwaitingApproval', 'Chờ duyệt']]} />}
        empty={{ title: 'Chưa có thao tác nào', text: 'Khi máy chết, container mất hoặc quá tải, hệ thống ghi lại từng bước xử lý ở đây.' }} />

      {log && <ActionLog id={log} onClose={() => { setLog(null); reloadAll(); }} />}
      {create && <CreateDialog status={status.data} onClose={() => setCreate(false)} onDone={reloadAll} />}
    </>
  );
}
