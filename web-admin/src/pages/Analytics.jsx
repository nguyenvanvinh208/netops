// Thống kê: KPI có định nghĩa rõ, biểu đồ theo ngày, so sánh server, phân bố, top N,
// và mục "Kiểm tra tính hợp lý" để người xem biết số liệu có đáng tin không.
import { useMemo, useState } from 'react';
import { LuDownload, LuRefreshCw, LuActivity, LuTimer, LuHeartPulse, LuDatabase, LuInfo } from 'react-icons/lu';
import { get } from '../lib/api.js';
import { useLoad } from '../lib/hooks.js';
import { fmtBytes, fmtDate, fmtDuration, fmtNum } from '../lib/format.js';
import { ErrorBox, PageHead, Seg, Skeleton } from '../components/ui.jsx';
import { Donut, HBars, LineChart, SERIES, StackedBars } from '../components/charts.jsx';
import { Kpi } from './Dashboard.jsx';
import { GROUP_LABEL } from './Audit.jsx';

export const ALERT_KIND = {
  server_offline: 'Server mất kết nối', cpu: 'CPU cao', ram: 'RAM cao', disk: 'Ổ đĩa gần đầy',
  container_down: 'Container dừng', container_unhealthy: 'Container lỗi health check', heal_failed: 'Tự phục hồi thất bại'
};
const ROLE_LABEL = { Admin: 'Admin', Operator: 'Operator', Viewer: 'Viewer' };
const dayLabel = s => s.slice(8, 10) + '/' + s.slice(5, 7);
const pct = v => (v == null ? '—' : fmtNum(Math.round(v * 10) / 10));

function Panel({ title, sub, children, actions }) {
  return (
    <section className="panel">
      <div className="panel-head"><div><h2>{title}</h2>{sub && <p>{sub}</p>}</div>{actions}</div>
      <div className="panel-body">{children}</div>
    </section>
  );
}

function downloadCsv(a) {
  const s = a.series;
  const head = ['Ngày', 'Cảnh báo nghiêm trọng', 'Cảnh báo thường', 'Phục hồi thành công', 'Phục hồi thất bại', 'Sao lưu thành công', 'Sao lưu thất bại', 'Dung lượng sao lưu (byte)', 'Thao tác quản trị'];
  const rows = s.days.map((d, i) => [d, s.alertsCritical[i], s.alertsWarning[i], s.healOk[i], s.healFail[i], s.backupOk[i], s.backupFail[i], s.backupBytes[i], s.actions[i]]);
  const csv = '﻿' + [head, ...rows].map(r => r.join(',')).join('\r\n');
  const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
  const el = document.createElement('a');
  el.href = url; el.download = `netops-thong-ke-${a.days}-ngay.csv`; el.click();
  setTimeout(() => URL.revokeObjectURL(url), 2000);
}

export default function Analytics() {
  const [days, setDays] = useState(30);
  const a = useLoad(() => get(`/api/Admin/analytics?days=${days}&tz=${-new Date().getTimezoneOffset()}`), [days]);
  const rules = useLoad(() => get('/api/Healing/rules').catch(() => null), []);
  const range = days <= 7 ? '7d' : '30d';
  const metrics = useLoad(async () => {
    const list = a.data?.servers || [];
    const res = await Promise.all(list.map(s => get(`/api/Servers/${s.id}/metrics?range=${range}`).catch(() => null)));
    return list.map((s, i) => ({ ...s, m: res[i] }));
  }, [a.data, range]);

  const d = a.data;
  const r = rules.data;

  const derived = useMemo(() => {
    if (!d) return null;
    const measured = d.servers.filter(s => s.availability != null);
    const availability = measured.length ? measured.reduce((x, s) => x + s.availability, 0) / measured.length : null;
    const sum = arr => arr.reduce((x, y) => x + y, 0);
    const checks = [];
    // kiểm tra tính hợp lý của số liệu
    d.servers.forEach(s => {
      if (s.measuredSince && new Date(s.measuredSince + (/Z$/.test(s.measuredSince) ? '' : 'Z')) > new Date(d.from + (/Z$/.test(d.from) ? '' : 'Z')))
        checks.push({ tone: 'info', text: `${s.name} mới được đo từ ${fmtDate(s.measuredSince)}, nên độ sẵn sàng chỉ tính trên khoảng đã đo (${fmtNum(s.samples)} mẫu).` });
      if (s.measuredSince == null) checks.push({ tone: 'warn', text: `${s.name} chưa có mẫu đo nào. Kiểm tra MonitorWorker và kết nối SSH.` });
      if (s.cpuPeak > 0 && s.cpuAvg > s.cpuPeak) checks.push({ tone: 'bad', text: `${s.name}: CPU trung bình lớn hơn đỉnh, dữ liệu bất thường.` });
    });
    if (d.alerts.total === 0 && d.healing.attempts > 0)
      checks.push({ tone: 'warn', text: 'Có lần tự phục hồi nhưng không có cảnh báo nào trong cùng khoảng — kiểm tra AlertEngine.' });
    if (sum(d.series.backupOk) !== d.backups.success)
      checks.push({ tone: 'warn', text: `Tổng sao lưu theo ngày (${sum(d.series.backupOk)}) khác tổng sao lưu thành công (${d.backups.success}).` });
    if (d.backups.success + d.backups.failed === 0)
      checks.push({ tone: 'warn', text: 'Không có bản sao lưu nào trong khoảng này. Kiểm tra lịch sao lưu.' });
    if (!checks.length) checks.push({ tone: 'ok', text: 'Các tổng theo ngày khớp với tổng của từng nhóm; mọi server đều có mẫu đo trong khoảng đã chọn.' });
    return { availability, checks, alertsTotal: sum(d.series.alertsCritical) + sum(d.series.alertsWarning) };
  }, [d]);

  const labels = d ? d.series.days.map(dayLabel) : [];
  const ms = metrics.data?.filter(s => s.m) || [];
  // nhãn trục X lấy từ mốc thời gian server trả về (fromMs + i*stepMs), đổi sang giờ máy người xem
  const mLabels = ms[0]?.m ? ms[0].m.cpu.map((_, i, arr) => {
    const m0 = ms[0].m;
    const t = m0.fromMs != null ? new Date(m0.fromMs + i * m0.stepMs) : new Date(Date.now() - (range === '7d' ? 7 : 30) * 86400000 * (1 - (i + 1) / arr.length));
    return `${String(t.getDate()).padStart(2, '0')}/${String(t.getMonth() + 1).padStart(2, '0')}${range === '7d' ? ' ' + String(t.getHours()).padStart(2, '0') + 'h' : ''}`;
  }) : [];
  const chartNote = range === '7d' ? '7 ngày gần nhất, trung bình mỗi 6 giờ' : `30 ngày gần nhất, trung bình theo ngày${days > 30 ? ' (số đo CPU/RAM chỉ lưu 31 ngày)' : days < 30 ? ' (biểu đồ không có mốc 14 ngày)' : ''}`;

  return (
    <>
      <PageHead title="Thống kê vận hành" actions={<>
        <Seg label="Khoảng thời gian" value={days} onChange={setDays} options={[[7, '7 ngày'], [14, '14 ngày'], [30, '30 ngày'], [90, '90 ngày']]} />
        <button className="btn" onClick={a.reload} disabled={a.loading}><LuRefreshCw />Làm mới</button>
        <button className="btn" onClick={() => downloadCsv(d)} disabled={!d}><LuDownload />Xuất CSV</button>
      </>}>
        {d ? <>Từ {fmtDate(d.from)} đến nay. Số liệu lấy trực tiếp từ cơ sở dữ liệu NetOps, tính lại mỗi lần mở trang.</> : 'Đang tính số liệu…'}
      </PageHead>
      <ErrorBox error={a.error} onRetry={a.reload} />

      {!d && !a.error && <div className="kpis">{[0, 1, 2, 3].map(i => <Skeleton key={i} h={110} />)}</div>}
      {d && derived && <>
        <div className="kpis">
          <Kpi label="Độ sẵn sàng server" icon={LuActivity} value={pct(derived.availability)} unit="%"
            tone={derived.availability == null ? '' : derived.availability >= 99 ? 'ok' : derived.availability >= 95 ? 'warn' : 'bad'}
            bar={derived.availability} note={`TB ${d.servers.length} server, lúc hệ thống đang chạy · mục tiêu ≥ 99%`} />
          <Kpi label="Thời gian xử lý cảnh báo" icon={LuTimer} value={d.alerts.mttrSeconds == null ? '—' : fmtDuration(d.alerts.mttrSeconds)}
            note={`${fmtNum(d.alerts.total)} cảnh báo · ${fmtNum(d.alerts.open)} đang mở · ${fmtNum(d.alerts.critical)} nghiêm trọng`} />
          <Kpi label="Tự phục hồi thành công" icon={LuHeartPulse} value={d.healing.attempts ? pct(d.healing.successRate) : '—'} unit={d.healing.attempts ? '%' : ''}
            tone={!d.healing.attempts ? '' : d.healing.successRate >= 90 ? 'ok' : d.healing.successRate >= 70 ? 'warn' : 'bad'} bar={d.healing.attempts ? d.healing.successRate : null}
            note={`${fmtNum(d.healing.success)}/${fmtNum(d.healing.attempts)} lần · khôi phục TB ${d.healing.mttrSeconds == null ? '—' : fmtDuration(d.healing.mttrSeconds)}`} />
          <Kpi label="Sao lưu thành công" icon={LuDatabase} value={d.backups.success + d.backups.failed ? pct(d.backups.successRate) : '—'} unit={d.backups.success + d.backups.failed ? '%' : ''}
            tone={!(d.backups.success + d.backups.failed) ? 'warn' : d.backups.successRate >= 95 ? 'ok' : 'bad'} bar={d.backups.successRate}
            note={`${fmtNum(d.backups.success)} bản · ${fmtBytes(d.backups.totalBytes)} · ${fmtNum(d.backups.failed)} lỗi`} />
        </div>

        <div className="grid-2e">
          <Panel title="CPU theo server" sub={`${chartNote}, % · ô trống = máy tắt${r ? ` · ngưỡng cảnh báo ${r.cpuThreshold}%` : ''}`}>
            {ms.length ? <LineChart labels={mLabels} yMax={100} threshold={r?.cpuThreshold} fmt={v => v + '%'} ariaLabel="CPU theo server"
              series={ms.map((s, i) => ({ name: s.name, color: SERIES[i], values: s.m.cpuPts || s.m.cpu }))} /> : <Skeleton h={240} />}
          </Panel>
          <Panel title="RAM theo server" sub={`${chartNote}, % · ô trống = máy tắt${r ? ` · ngưỡng cảnh báo ${r.ramThreshold}%` : ''}`}>
            {ms.length ? <LineChart labels={mLabels} yMax={100} threshold={r?.ramThreshold} fmt={v => v + '%'} ariaLabel="RAM theo server"
              series={ms.map((s, i) => ({ name: s.name, color: SERIES[i], values: s.m.ramPts || s.m.ram }))} /> : <Skeleton h={240} />}
          </Panel>
        </div>

        <div className="section-title"><h2>So sánh server</h2><p>Độ sẵn sàng = số lần server trả lời ÷ số lần NetOps đo (1 lần/phút). Lúc tắt cả hệ thống để tiết kiệm phí không bị tính là sự cố.</p></div>
        <section className="panel">
          <div className="table-wrap">
            <table>
              <thead><tr>
                <th>Server</th><th style={{ textAlign: 'right' }}>Độ sẵn sàng</th><th style={{ textAlign: 'right' }}>CPU TB</th>
                <th style={{ textAlign: 'right' }}>CPU P95</th><th style={{ textAlign: 'right' }}>CPU đỉnh</th>
                <th style={{ textAlign: 'right' }}>RAM TB</th><th style={{ textAlign: 'right' }}>RAM đỉnh</th>
                <th style={{ textAlign: 'right' }}>Disk hiện tại</th><th style={{ textAlign: 'right' }}>Số mẫu</th>
              </tr></thead>
              <tbody>
                {d.servers.map((s, i) => (
                  <tr key={s.id}>
                    <td><span className="legend-dot" style={{ background: SERIES[i], marginRight: 8 }} /><b>{s.name}</b>{' '}
                      <span className={'badge ' + (s.online ? 'ok' : 'bad')} style={{ marginLeft: 6 }}>{s.online ? 'Online' : 'Offline'}</span></td>
                    <td className="num" style={{ textAlign: 'right', color: s.availability == null ? undefined : s.availability >= 99 ? 'var(--ok)' : s.availability >= 95 ? 'var(--warn)' : 'var(--bad)' }}>{pct(s.availability)}%</td>
                    <td className="num" style={{ textAlign: 'right' }}>{pct(s.cpuAvg)}%</td>
                    <td className="num" style={{ textAlign: 'right' }}>{pct(s.cpuP95)}%</td>
                    <td className="num" style={{ textAlign: 'right' }}>{pct(s.cpuPeak)}%</td>
                    <td className="num" style={{ textAlign: 'right' }}>{pct(s.ramAvg)}%</td>
                    <td className="num" style={{ textAlign: 'right' }}>{pct(s.ramPeak)}%</td>
                    <td className="num" style={{ textAlign: 'right', color: s.diskNow >= (r?.diskThreshold ?? 90) ? 'var(--bad)' : undefined }}>{pct(s.diskNow)}%</td>
                    <td className="num" style={{ textAlign: 'right' }}>{fmtNum(s.samples)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>

        <div className="section-title"><h2>Sự kiện theo ngày</h2><p>Rê chuột lên cột để xem số liệu từng ngày</p></div>
        <div className="grid-3">
          <Panel title="Cảnh báo" sub={`${fmtNum(derived.alertsTotal)} cảnh báo được tạo`}>
            <StackedBars labels={labels} fmt={String} ariaLabel="Cảnh báo theo ngày" series={[
              { name: 'Nghiêm trọng', color: 'var(--bad)', values: d.series.alertsCritical },
              { name: 'Cảnh báo', color: 'var(--warn)', values: d.series.alertsWarning }]} />
          </Panel>
          <Panel title="Tự phục hồi" sub={`${fmtNum(d.healing.attempts)} lần thử · ${fmtNum(d.healing.gaveUp)} lần bỏ cuộc`}>
            <StackedBars labels={labels} fmt={String} ariaLabel="Tự phục hồi theo ngày" series={[
              { name: 'Thành công', color: 'var(--ok)', values: d.series.healOk },
              { name: 'Thất bại', color: 'var(--bad)', values: d.series.healFail }]} />
          </Panel>
          <Panel title="Sao lưu" sub={`${fmtBytes(d.backups.totalBytes)} đã lưu`}>
            <StackedBars labels={labels} fmt={String} ariaLabel="Sao lưu theo ngày" series={[
              { name: 'Thành công', color: 'var(--ok)', values: d.series.backupOk },
              { name: 'Thất bại', color: 'var(--bad)', values: d.series.backupFail }]} />
          </Panel>
        </div>

        <div className="section-title"><h2>Phân bố</h2><p>Tỉ lệ theo nhóm trong khoảng đã chọn (container và người dùng là số hiện tại)</p></div>
        <div className="grid-2e">
          <Panel title="Trạng thái container" sub="Ngay lúc này">
            <Donut sub="container" ariaLabel="Trạng thái container" items={[
              { label: 'Đang chạy, ổn định', value: d.containers.running - d.containers.unhealthy, color: 'var(--ok)' },
              { label: 'Không đạt health check', value: d.containers.unhealthy, color: 'var(--warn)' },
              { label: 'Đã dừng', value: d.containers.stopped, color: 'var(--bad)' }]} />
          </Panel>
          <Panel title="Cảnh báo theo loại" sub={`${fmtNum(d.alerts.total)} cảnh báo`}>
            <Donut sub="cảnh báo" ariaLabel="Cảnh báo theo loại"
              items={d.alerts.byKind.slice(0, 6).map((k, i) => ({ label: ALERT_KIND[k.kind] || k.kind, value: k.count, color: SERIES[i] }))} />
          </Panel>
          <Panel title="Người dùng theo vai trò" sub={`${fmtNum(d.users.active)} người dùng hoạt động trong khoảng · ${fmtNum(d.users.locked)} bị khóa`}>
            <Donut sub="tài khoản" ariaLabel="Người dùng theo vai trò"
              items={d.users.byRole.map((x, i) => ({ label: ROLE_LABEL[x.role] || x.role, value: x.count, color: SERIES[i] }))} />
          </Panel>
          <Panel title="Thao tác quản trị theo nhóm" sub={`${fmtNum(d.activity.total)} thao tác · ${fmtNum(d.activity.failed)} thất bại`}>
            <Donut sub="thao tác" ariaLabel="Thao tác theo nhóm"
              items={d.activity.byGroup.slice(0, 6).map((g, i) => ({ label: GROUP_LABEL[g.group] || g.group, value: g.count, color: SERIES[i] }))} />
          </Panel>
        </div>

        <div className="section-title"><h2>Xếp hạng</h2></div>
        <div className="grid-3">
          <Panel title="Container phải khởi động lại nhiều nhất">
            <HBars color="var(--c2)" empty="Chưa có container nào phải tự phục hồi."
              items={d.healing.topContainers.map(c => ({ label: c.container, sub: c.serverName, value: c.count }))} fmt={v => v + ' lần'} />
          </Panel>
          <Panel title="Người thao tác nhiều nhất">
            <HBars items={d.activity.topActors.map(x => ({ label: x.email, value: x.count }))} />
          </Panel>
          <Panel title="Dung lượng sao lưu theo database">
            <HBars color="var(--c3)" items={d.backups.byDb.map(b => ({ label: b.name, sub: `${b.count} bản`, value: b.bytes }))} fmt={fmtBytes} />
          </Panel>
        </div>

        <div className="grid-2" style={{ marginTop: 30 }}>
          <Panel title="Kiểm tra tính hợp lý" sub="Đối chiếu chéo các con số trước khi dùng để báo cáo">
            <ul className="feed">
              {derived.checks.map((c, i) => (
                <li key={i}><span className={'dot ' + (c.tone === 'ok' ? 'ok' : c.tone === 'bad' ? 'bad' : c.tone === 'warn' ? 'warn' : 'brand')} />
                  <div className="t" style={{ fontSize: 13.5 }}>{c.text}</div><span /></li>
              ))}
            </ul>
          </Panel>
          <Panel title="Cách tính chỉ số" actions={<LuInfo aria-hidden="true" style={{ color: 'var(--ink-3)' }} />}>
            <dl className="defs">
              <div><dt>Độ sẵn sàng</dt><dd>Số lần server trả lời ÷ số lần NetOps đo (mỗi phút 1 lần, chỉ tính lúc NetOps đang chạy). Server mất SSH trong lúc các máy khác vẫn chạy thì bị trừ.</dd></div>
              <div><dt>Thời gian xử lý cảnh báo</dt><dd>Trung bình (lúc đóng − lúc tạo) của các cảnh báo đã đóng trong khoảng.</dd></div>
              <div><dt>Tự phục hồi thành công</dt><dd>Lần khởi động lại thành công ÷ tổng lần thử (không tính lần bỏ cuộc sau {r?.maxAttempts ?? 3} lần thử).</dd></div>
              <div><dt>Sao lưu thành công</dt><dd>Bản thành công ÷ (thành công + thất bại). Bản đã tự xóa do quá hạn vẫn tính là thành công; bản đang chạy không tính.</dd></div>
              <div><dt>CPU P95</dt><dd>95% thời gian CPU thấp hơn mức này — ít bị ảnh hưởng bởi đỉnh nhất thời hơn CPU đỉnh.</dd></div>
            </dl>
          </Panel>
        </div>
      </>}
    </>
  );
}
