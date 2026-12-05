// Sơ đồ hệ thống (topology) vẽ bằng SVG từ dữ liệu giám sát thật:
// Người dùng (app Android, trình duyệt quản trị) -> Web Admin (Nginx, Server 3) / API (Caddy + ASP.NET)
// -> các server được giám sát qua SSH (mỗi container là 1 đèn) -> Azure Blob (nơi lưu bản sao lưu).
import { fmtNum } from '../lib/format.js';

const W = 1120;
const COL = { client: 10, edge: 320, srv: 640, cloud: 975 };
const NODE_W = { client: 165, edge: 215, srv: 270, cloud: 135 };

// Cắt chữ cho vừa khung (SVG không tự xuống dòng). Ước lượng bề rộng ký tự ≈ 0.58 × cỡ chữ.
export function fit(text, maxPx, size = 11.5) {
  const s = String(text ?? '');
  const max = Math.floor(maxPx / (size * 0.58));
  return s.length > max ? s.slice(0, Math.max(1, max - 1)) + '…' : s;
}
// "netops-api.koreacentral.cloudapp.azure.com" -> "netops-api · koreacentral"
const shortHost = h => { const p = String(h || '').split('.'); return p.length > 2 ? p[0] + ' · ' + p[1] : h; };

function ctrState(c) {
  if (c.status !== 'Running') return 'off';
  if (c.health === 'unhealthy') return 'warn';
  return 'on';
}

function Node({ x, y, w, h, title, sub, tip, cls = '', children, onClick, label }) {
  return (
    <g className={'node ' + cls} transform={`translate(${x},${y})`} onClick={onClick}
      style={onClick ? { cursor: 'pointer' } : undefined} role={onClick ? 'link' : undefined} aria-label={label}>
      {tip && <title>{tip}</title>}
      <rect width={w} height={h} rx={10} />
      <text className="t" x={14} y={24}>{fit(title, w - (onClick ? 44 : 28), 14.5)}</text>
      {sub && <text className="s" x={14} y={42}>{fit(sub, w - 28)}</text>}
      {children}
    </g>
  );
}

function Link({ from, to, cls, label, atEnd }) {
  const mx = (from[0] + to[0]) / 2;
  const d = `M${from[0]},${from[1]} C${mx},${from[1]} ${mx},${to[1]} ${to[0]},${to[1]}`;
  // nhãn ở giữa đường, hoặc sát điểm đến (tránh chồng khi nhiều đường xuất phát từ 1 điểm)
  const lx = atEnd ? to[0] - label.length * 3.1 - 14 : mx;
  const ly = atEnd ? to[1] : (from[1] + to[1]) / 2;
  return (
    <g>
      <path className={'link ' + (cls || '')} d={d} />
      {label && <>
        <rect className="lbl-bg" x={lx - label.length * 3.1 - 5} y={ly - 9} width={label.length * 6.2 + 10} height={17} rx={4} />
        <text className="lbl" x={lx} y={ly + 4} textAnchor="middle">{label}</text>
      </>}
    </g>
  );
}

export default function Topology({ servers = [], containers = [], adminHost, apiHost, blobConfigured = true, onServer }) {
  // chiều cao mỗi node server phụ thuộc số container (mỗi hàng 2 container)
  const layout = [];
  let y = 20;
  for (const s of servers) {
    const cs = containers.filter(c => c.serverId === s.id);
    const rows = Math.ceil(cs.length / 2);
    const h = 58 + Math.max(1, rows) * 20 + 8;
    layout.push({ s, cs, y, h });
    y += h + 18;
  }
  const H = Math.max(y + 2, 300);
  const apiServer = layout.find(l => l.cs.some(c => /netops/i.test(c.name) && /api/i.test(c.name)));
  const mid = H / 2;

  const mobile = { x: COL.client, y: mid - 120, h: 58 };
  const browser = { x: COL.client, y: mid + 62, h: 58 };
  const web = { x: COL.edge, y: mid + 40, h: 70 };
  const api = { x: COL.edge, y: mid - 130, h: 92 };
  const blob = { x: COL.cloud, y: mid - 35, h: 70 };

  const right = (n, k) => [n.x + NODE_W[k], n.y + n.h / 2];
  const left = n => [n.x, n.y + n.h / 2];

  return (
    <svg className="topo" viewBox={`0 0 ${W} ${H}`} role="img"
      aria-label={`Sơ đồ hệ thống: ${servers.length} server, ${containers.length} container`}>
      {/* vùng Azure */}
      <rect className="zone" x={COL.edge - 14} y={6} width={W - COL.edge + 4} height={H - 12} rx={14} />
      <text className="zone-label" x={COL.edge} y={H - 14}>Azure · Korea Central</text>

      {/* kết nối */}
      <Link from={right(mobile, 'client')} to={left(api)} cls="live" label="REST + SignalR" />
      <Link from={right(browser, 'client')} to={left(web)} cls="live" label="HTTPS" />
      <Link from={[browser.x + NODE_W.client, browser.y + 14]} to={[api.x, api.y + api.h - 14]} label="REST (CORS)" atEnd />
      {layout.map(l => (
        <Link key={l.s.id} from={right(api, 'edge')} to={[COL.srv, l.y + 29]}
          atEnd cls={l.s.status === 'Running' ? 'live' : 'dead'} label={l.s.status === 'Running' ? 'SSH' : 'mất kết nối'} />
      ))}
      {layout.filter(l => l.cs.some(c => /postgres|sql/i.test(c.name))).map(l => (
        <Link key={'b' + l.s.id} from={[COL.srv + NODE_W.srv, l.y + l.h / 2]} to={left(blob)} cls={blobConfigured ? '' : 'dead'} label="sao lưu" />
      ))}

      {/* người dùng */}
      <Node {...mobile} w={NODE_W.client} cls="client" title="App Android" sub="Admin · Operator · Viewer" />
      <Node {...browser} w={NODE_W.client} cls="client" title="Trình duyệt" sub="Quản trị viên (Admin)" />

      {/* tầng biên */}
      <Node {...api} w={NODE_W.edge} title="NetOps API" sub={apiHost ? shortHost(apiHost) : 'Caddy + ASP.NET Core'} tip={apiHost}>
        <text className="s" x={14} y={62}>JWT · RBAC · SignalR</text>
        <text className="s" x={14} y={80}>{fit(apiServer ? 'chạy trên ' + apiServer.s.name : 'Docker Compose', NODE_W.edge - 28)}</text>
      </Node>
      <Node {...web} w={NODE_W.edge} title="Web Admin" sub={adminHost ? shortHost(adminHost) : 'Server 3'} tip={adminHost}>
        <text className="s" x={14} y={60}>React · Docker · Caddy TLS</text>
      </Node>

      {/* server được giám sát */}
      {layout.map(({ s, cs, y: sy, h }) => {
        const down = s.status !== 'Running';
        return (
          <Node key={s.id} x={COL.srv} y={sy} w={NODE_W.srv} h={h} cls={'srv' + (down ? ' down' : '')}
            title={s.name} tip={s.name} label={`Mở ${s.name}`} onClick={onServer ? () => onServer(s) : undefined}
            sub={down ? `${s.ipAddress} · offline` : `${s.ipAddress} · CPU ${fmtNum(s.cpu)}% · RAM ${fmtNum(s.ram)}%`}>
            <circle cx={NODE_W.srv - 16} cy={18} r={5} fill={down ? 'var(--bad)' : 'var(--ok)'} />
            {cs.length === 0 && <text className="s" x={14} y={66}>Không có container</text>}
            {cs.map((c, i) => (
              <g key={c.name} className={'ctr ' + ctrState(c)} transform={`translate(${14 + (i % 2) * 130},${56 + Math.floor(i / 2) * 20})`}>
                <title>{`${c.name} · ${c.status}${c.health !== 'none' ? ' · ' + c.health : ''}`}</title>
                <rect width={12} height={7} rx={2} y={2} />
                <text x={18} y={9}>{fit(c.name, 108, 11)}</text>
              </g>
            ))}
          </Node>
        );
      })}

      {/* lưu trữ */}
      <Node {...blob} w={NODE_W.cloud} cls={blobConfigured ? '' : 'down'} title="Azure Blob" sub={blobConfigured ? 'bản sao lưu DB' : 'chưa cấu hình SAS'} />
    </svg>
  );
}
