// Băng thông báo lấy từ /status.json do watchdog trên Server 3 ghi mỗi phút.
// File này nằm cùng web server với trang quản trị, nên vẫn đọc được khi API/Server 1 đã sập.
import { useEffect, useState } from 'react';
import { LuTriangleAlert } from 'react-icons/lu';
import { fmtDateTime, fmtDuration } from '../lib/format.js';

export function useWatchdog(interval = 30000) {
  const [s, setS] = useState(null);
  useEffect(() => {
    let live = true;
    const load = () => fetch('/status.json', { cache: 'no-store' })
      .then(r => (r.ok ? r.json() : null)).then(j => live && setS(j)).catch(() => live && setS(null));
    load();
    const t = setInterval(load, interval);
    return () => { live = false; clearInterval(t); };
  }, [interval]);
  return s;
}

export default function WatchdogBanner({ showStale = false }) {
  const s = useWatchdog();
  if (!s) return null;                                     // chưa cài watchdog
  const now = Date.now() / 1000;
  const stale = now - s.checkedAt > 300;                   // > 5 phút không cập nhật -> watchdog không chạy
  if (stale && showStale) {
    return (
      <div className="alert-inline info watchdog" role="status">
        <LuTriangleAlert aria-hidden="true" />
        <div>Watchdog trên Server 3 không cập nhật từ {fmtDateTime(new Date(s.checkedAt * 1000))}. Kiểm tra: <span className="mono">systemctl status netops-watchdog.timer</span></div>
      </div>
    );
  }
  if (stale || s.state === 'ok' || s.fails < 2) return null;
  return (
    <div className="alert-inline watchdog" role="alert">
      <LuTriangleAlert aria-hidden="true" />
      <div>
        <b>{s.target} {s.state === 'degraded' ? 'hoạt động không bình thường' : 'không phản hồi'}</b> từ {fmtDateTime(new Date(s.since * 1000))}
        {' '}({fmtDuration(now - s.since)}). {s.detail}
        <div className="faint" style={{ fontSize: 12.5, marginTop: 2 }}>
          Theo watchdog trên Server 3 · kiểm tra lúc {fmtDateTime(new Date(s.checkedAt * 1000))}{s.alerted ? ' · đã gửi cảnh báo' : ''}
        </div>
      </div>
    </div>
  );
}
