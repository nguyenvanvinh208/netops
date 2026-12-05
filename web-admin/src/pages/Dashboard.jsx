// Tổng quan: chỉ số nhanh, sơ đồ hệ thống, tủ rack (CPU/RAM/Disk trực tiếp), việc cần chú ý, hoạt động gần đây.
import { LuServer, LuBoxes, LuBell, LuRefreshCw } from 'react-icons/lu';
import { get } from '../lib/api.js';
import { navigate, useLoad } from '../lib/hooks.js';
import { fmtDuration, fmtNum, relTime } from '../lib/format.js';
import { ErrorBox, PageHead, Skeleton } from '../components/ui.jsx';
import Topology from '../components/Topology.jsx';
import { actionLabel } from './Audit.jsx';

export function Segs({ value, warn = 75, crit = 90 }) {
  const lit = Math.round(Math.min(100, Math.max(0, value || 0)) / 5);
  const cls = value >= crit ? ' crit' : value >= warn ? ' hi' : '';
  return <div className="segs" aria-hidden="true">{Array.from({ length: 20 }, (_, i) => <i key={i} className={i < lit ? 'lit' + cls : ''} />)}</div>;
}

function Meter({ label, value }) {
  return (
    <div className="meter" role="meter" aria-label={label} aria-valuenow={value} aria-valuemin={0} aria-valuemax={100}>
      <span>{label}</span><Segs value={value} /><span className="val">{fmtNum(value)}%</span>
    </div>
  );
}

export function Kpi({ label, icon: Icon, value, unit, note, tone, bar }) {
  return (
    <div className={'kpi ' + (tone || '')}>
      <span className="k-label">{Icon && <Icon aria-hidden="true" />}{label}</span>
      <span className="k-value">{value}{unit && <small>{unit}</small>}</span>
      {bar != null && <div className="k-bar"><i style={{ width: Math.min(100, bar) + '%' }} /></div>}
      {note && <span className="k-note">{note}</span>}
    </div>
  );
}

export default function Dashboard() {
  const ov = useLoad(() => get('/api/Home/overview'), [], { interval: 15000 });
  const act = useLoad(() => get('/api/Admin/audit?take=8'), [], { interval: 30000 });
  const al = useLoad(() => get('/api/Alerts?filter=active&take=6'), [], { interval: 30000 });

  const d = ov.data;
  const servers = d?.servers || [];
  const containers = d?.containers || [];
  const online = servers.filter(s => s.status === 'Running').length;
  const running = containers.filter(c => c.status === 'Running').length;
  const unhealthy = containers.filter(c => c.health === 'unhealthy').length;
  const active = al.data?.active ?? 0;
  const critical = al.data?.critical ?? 0;

  return (
    <>
      <PageHead title="Tổng quan hệ thống" actions={
        <button className="btn" onClick={() => { ov.reload(); act.reload(); al.reload(); }} disabled={ov.loading}><LuRefreshCw />Làm mới</button>
      }>Trạng thái trực tiếp của các server và container, tự làm mới mỗi 15 giây.</PageHead>
      <ErrorBox error={ov.error} onRetry={ov.reload} />

      <div className="kpis">
        <Kpi label="Server trực tuyến" icon={LuServer} value={d ? online : '—'} unit={d ? `/ ${servers.length}` : ''}
          tone={d && online < servers.length ? 'bad' : 'ok'} bar={servers.length ? online / servers.length * 100 : 0}
          note={d && online < servers.length ? `${servers.length - online} server mất kết nối SSH` : 'Tất cả server phản hồi SSH'} />
        <Kpi label="Container đang chạy" icon={LuBoxes} value={d ? running : '—'} unit={d ? `/ ${containers.length}` : ''}
          tone={d && running < containers.length ? 'warn' : ''} bar={containers.length ? running / containers.length * 100 : 0}
          note={unhealthy ? `${unhealthy} container không đạt health check` : 'Không có container lỗi health check'} />
        <Kpi label="Cảnh báo đang mở" icon={LuBell} value={al.data ? active : '—'} tone={critical ? 'bad' : active ? 'warn' : 'ok'}
          note={al.data ? `${critical} nghiêm trọng · ${al.data.resolved24h ?? 0} đã đóng trong 24 giờ` : ''} />
      </div>

      <section className="panel" style={{ marginBottom: 18 }}>
        <div className="panel-head">
          <div><h2>Sơ đồ hệ thống</h2><p>Luồng truy cập từ người dùng tới từng server; bấm vào server để xem số liệu chi tiết.</p></div>
          <div className="legend">
            <span><i style={{ background: 'var(--ok)' }} />Container chạy</span>
            <span><i style={{ background: 'var(--warn)' }} />Không đạt health check</span>
            <span><i style={{ background: 'var(--bad)' }} />Đã dừng</span>
          </div>
        </div>
        <div className="panel-body">
          {d ? <Topology servers={servers} containers={containers}
            adminHost={location.host} apiHost={(window.NETOPS_API || '').replace(/^https?:\/\//, '')}
            onServer={() => navigate('#/analytics')} /> : <Skeleton h={300} />}
        </div>
      </section>

      <div className="rack" aria-label="Tủ rack server">
        <div className="rack-units">
          {!d && [0, 1, 2].map(i => <div key={i} className="unit"><Skeleton h={40} style={{ gridColumn: '1/-1' }} /></div>)}
          {servers.map(s => {
            const cs = containers.filter(c => c.serverId === s.id);
            const off = s.status !== 'Running';
            return (
              <div key={s.id} className={'unit' + (off ? ' offline' : '')}>
                <div className="id">
                  <span className={'power ' + (off ? 'down' : 'on')} aria-label={off ? 'Offline' : 'Online'} />
                  <div style={{ minWidth: 0 }}><b>{s.name}</b><span>{s.ipAddress} · {off ? 'mất kết nối' : 'chạy ' + fmtDuration(s.uptime)}</span></div>
                </div>
                <div className="leds">
                  {cs.length === 0 && <span className="faint" style={{ fontSize: 13 }}>Không có container</span>}
                  {cs.map(c => (
                    <span key={c.name} className={'led ' + (c.status !== 'Running' ? 'off' : c.health === 'unhealthy' ? 'warn' : 'on')}
                      title={`${c.name} · ${c.image} · CPU ${c.cpu}% · RAM ${c.mem}%`}><i /><span>{c.name}</span></span>
                  ))}
                </div>
                <div className="meters">
                  <Meter label="CPU" value={off ? 0 : s.cpu} /><Meter label="RAM" value={off ? 0 : s.ram} /><Meter label="Disk" value={s.disk} />
                </div>
              </div>
            );
          })}
        </div>
      </div>

      <div className="grid-2" style={{ marginTop: 18 }}>
        <section className="panel">
          <div className="panel-head">
            <div><h2>Cảnh báo đang mở</h2><p>Mới nhất trước</p></div>
            <a className="btn btn-sm" href="#/alerts">Xem tất cả</a>
          </div>
          <div className="panel-body">
            {al.data && al.data.items.length === 0 && <p className="muted">Không có cảnh báo nào đang mở. Hệ thống ổn định.</p>}
            <ul className="feed">
              {(al.data?.items || []).map(a => (
                <li key={a.id}>
                  <span className={'dot ' + (a.severity === 'critical' ? 'bad' : 'warn')} />
                  <div style={{ minWidth: 0 }}><div className="t">{a.title}</div><div className="s">{a.serverName}{a.container ? ' · ' + a.container : ''} · {a.message}</div></div>
                  <time>{relTime(a.createdAt)}</time>
                </li>
              ))}
            </ul>
          </div>
        </section>
        <section className="panel">
          <div className="panel-head">
            <div><h2>Hoạt động gần đây</h2><p>Từ nhật ký kiểm toán</p></div>
            <a className="btn btn-sm" href="#/audit">Mở nhật ký</a>
          </div>
          <div className="panel-body">
            <ul className="feed">
              {(act.data?.items || []).map(a => (
                <li key={a.id}>
                  <span className={'dot ' + (a.success ? 'brand' : 'bad')} />
                  <div style={{ minWidth: 0 }}><div className="t">{actionLabel(a.action)}{a.target ? ' · ' + a.target : ''}</div><div className="s">{a.email}</div></div>
                  <time>{relTime(a.createdAt)}</time>
                </li>
              ))}
            </ul>
            {act.data && act.data.items.length === 0 && <p className="muted">Chưa có hoạt động nào.</p>}
          </div>
        </section>
      </div>
    </>
  );
}
