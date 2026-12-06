// Nhật ký kiểm toán (chỉ đọc — nhật ký không được sửa/xóa để giữ giá trị kiểm toán).
// Lọc & phân trang phía server, xuất CSV theo đúng bộ lọc đang chọn.
import { Fragment, useEffect, useState } from 'react';
import { LuDownload, LuRefreshCw, LuChevronRight } from 'react-icons/lu';
import { get } from '../lib/api.js';
import { useDebounced, useLoad } from '../lib/hooks.js';
import { fmtDateTime, relTime } from '../lib/format.js';
import { Pager } from '../components/DataTable.jsx';
import { Badge, Empty, ErrorBox, PageHead, Skeleton, useToast } from '../components/ui.jsx';

export const GROUP_LABEL = {
  user: 'Người dùng', sshkey: 'SSH key', backup: 'Sao lưu', alert: 'Cảnh báo', container: 'Container',
  terminal: 'Terminal', image: 'Image', auth: 'Đăng nhập', healing: 'Tự phục hồi', profile: 'Hồ sơ', infra: 'Hạ tầng'
};
const ACTION_LABEL = {
  'user.create': 'Thêm người dùng', 'user.update': 'Sửa người dùng', 'user.delete': 'Xóa người dùng',
  'user.reset_password': 'Đặt lại mật khẩu', 'user.change_password': 'Đổi mật khẩu',
  'sshkey.upload': 'Cấp SSH key', 'sshkey.update': 'Sửa SSH key', 'sshkey.revoke': 'Thu hồi SSH key', 'sshkey.purge': 'Xóa bản ghi SSH key',
  'backup.delete': 'Xóa bản sao lưu', 'backup.download': 'Tải bản sao lưu', 'backup.restore.request': 'Yêu cầu khôi phục',
  'backup.schedule': 'Lưu lịch sao lưu', 'backup.schedule.delete': 'Xóa lịch sao lưu',
  'alert.ack': 'Ghi nhận cảnh báo', 'alert.resolve': 'Đóng cảnh báo', 'alert.delete': 'Xóa cảnh báo',
  'container.start': 'Khởi động container', 'container.stop': 'Dừng container', 'container.restart': 'Khởi động lại container',
  'container.deploy': 'Triển khai container', 'container.remove': 'Xóa container',
  'container.policy': 'Sửa chính sách tự phục hồi', 'container.policy.delete': 'Xóa chính sách tự phục hồi',
  'terminal.run': 'Chạy lệnh terminal',
  'backup.create': 'Sao lưu', 'backup.restore': 'Khôi phục database',
  'healing.start': 'Tự phục hồi: khởi động container', 'healing.restart': 'Tự phục hồi: khởi động lại container', 'healing.give_up': 'Tự phục hồi: bỏ cuộc',
  'infra.start': 'Bật máy ảo', 'infra.restart': 'Khởi động lại máy ảo', 'infra.redeploy': 'Redeploy máy ảo', 'infra.resize': 'Đổi cỡ máy ảo',
  'infra.rebuild': 'Dựng lại server', 'infra.reinstall': 'Cài lại container', 'infra.create': 'Tạo server', 'infra.delete': 'Xóa server', 'infra.gpu': 'Chuyển sang máy GPU'
};
export const actionLabel = a => ACTION_LABEL[a] || a;
const TAKE = 50;

function toIso(date, endOfDay) {
  if (!date) return null;
  const d = new Date(date + 'T00:00:00');      // giờ địa phương
  if (endOfDay) d.setDate(d.getDate() + 1);
  return d.toISOString();
}

export default function Audit() {
  const [group, setGroup] = useState('');
  const [email, setEmail] = useState('');
  const [success, setSuccess] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [page, setPage] = useState(0);
  const [open, setOpen] = useState(null);
  const [exporting, setExporting] = useState(false);
  const toast = useToast();
  const em = useDebounced(email.trim(), 350);

  const filters = () => {
    const q = new URLSearchParams();
    if (group) q.set('action', group);
    if (em) q.set('email', em);
    if (success) q.set('success', success);
    if (from) q.set('from', toIso(from));
    if (to) q.set('to', toIso(to, true));
    return q;
  };
  useEffect(() => { setPage(0); }, [group, em, success, from, to]);
  const r = useLoad(() => { const q = filters(); q.set('skip', page * TAKE); q.set('take', TAKE); return get('/api/Admin/audit?' + q); }, [group, em, success, from, to, page]);
  const rangeBad = from && to && from > to;

  const exportCsv = async () => {
    setExporting(true);
    try {
      const q = filters(); q.set('take', '2000');
      const d = await get('/api/Admin/audit?' + q);
      const esc = v => `"${String(v ?? '').replace(/"/g, '""')}"`;
      const rows = [['Thời điểm', 'Người thực hiện', 'Thao tác', 'Mã thao tác', 'Đối tượng', 'Kết quả', 'Chi tiết', 'IP'],
        ...d.items.map(a => [fmtDateTime(a.createdAt), a.email, actionLabel(a.action), a.action, a.target, a.success ? 'Thành công' : 'Thất bại', a.detail, a.ip])];
      const url = URL.createObjectURL(new Blob(['﻿' + rows.map(x => x.map(esc).join(',')).join('\r\n')], { type: 'text/csv;charset=utf-8' }));
      const el = document.createElement('a'); el.href = url; el.download = `netops-nhat-ky-${new Date().toISOString().slice(0, 10)}.csv`; el.click();
      setTimeout(() => URL.revokeObjectURL(url), 2000);
      toast(d.total > d.items.length ? `Đã xuất ${d.items.length}/${d.total} dòng mới nhất. Thu hẹp bộ lọc để xuất phần còn lại.` : `Đã xuất ${d.items.length} dòng.`, d.total > d.items.length ? 'info' : 'ok', 7000);
    } catch (ex) { toast(ex.message, 'bad'); } finally { setExporting(false); }
  };

  const d = r.data;
  const pages = d ? Math.max(1, Math.ceil(d.total / TAKE)) : 1;
  const any = group || email || success || from || to;

  return (
    <>
      <PageHead title="Nhật ký kiểm toán" actions={<>
        <button className="btn" onClick={r.reload} disabled={r.loading}><LuRefreshCw />Làm mới</button>
        <button className="btn" onClick={exportCsv} disabled={exporting || !d?.total}><LuDownload />{exporting ? 'Đang xuất…' : 'Xuất CSV'}</button>
      </>}>Mọi thao tác thay đổi hệ thống từ app và trang quản trị. Nhật ký chỉ được xem, không sửa hoặc xóa được.</PageHead>

      <section className="panel">
        <div className="panel-body" style={{ paddingBottom: 0 }}>
          <ErrorBox error={r.error} onRetry={r.reload} />
          <div className="toolbar filters">
            <select className="input table-select" value={group} onChange={e => setGroup(e.target.value)} aria-label="Nhóm thao tác">
              <option value="">Mọi nhóm thao tác</option>
              {Object.entries(GROUP_LABEL).map(([k, l]) => <option key={k} value={k + '.'}>{l}</option>)}
            </select>
            <input className="input" type="search" placeholder="Email người thực hiện" value={email} onChange={e => setEmail(e.target.value)} aria-label="Lọc theo email" style={{ minWidth: 220 }} />
            <select className="input table-select" value={success} onChange={e => setSuccess(e.target.value)} aria-label="Kết quả">
              <option value="">Mọi kết quả</option><option value="true">Thành công</option><option value="false">Thất bại</option>
            </select>
            <label className="filters" style={{ gap: 6, fontSize: 13.5, color: 'var(--ink-3)' }}>Từ
              <input className="input table-select" type="date" value={from} max={to || undefined} onChange={e => setFrom(e.target.value)} aria-label="Từ ngày" /></label>
            <label className="filters" style={{ gap: 6, fontSize: 13.5, color: 'var(--ink-3)' }}>đến
              <input className="input table-select" type="date" value={to} min={from || undefined} onChange={e => setTo(e.target.value)} aria-label="Đến ngày" /></label>
            {any && <button className="btn btn-ghost btn-sm" onClick={() => { setGroup(''); setEmail(''); setSuccess(''); setFrom(''); setTo(''); }}>Xóa bộ lọc</button>}
          </div>
          {rangeBad && <div className="alert-inline" style={{ marginBottom: 14 }}>Ngày bắt đầu đang sau ngày kết thúc.</div>}
        </div>
        <div className="table-wrap">
          <table>
            <caption className="sr-only">Nhật ký kiểm toán</caption>
            <thead><tr><th style={{ width: 32 }} /><th>Thời điểm</th><th>Người thực hiện</th><th>Thao tác</th><th>Đối tượng</th><th>Kết quả</th></tr></thead>
            <tbody>
              {!d && r.loading && [0, 1, 2, 3, 4].map(i => <tr key={i}><td colSpan={6}><Skeleton /></td></tr>)}
              {d?.items.map(a => (
                <Fragment key={a.id}>
                  <tr className="clickable" onClick={() => setOpen(o => (o === a.id ? null : a.id))} aria-expanded={open === a.id}>
                    <td><LuChevronRight aria-hidden="true" style={{ transform: open === a.id ? 'rotate(90deg)' : 'none', transition: 'transform .15s', color: 'var(--ink-3)' }} /></td>
                    <td title={fmtDateTime(a.createdAt)}><span>{fmtDateTime(a.createdAt)}</span><div className="faint" style={{ fontSize: 12 }}>{relTime(a.createdAt)}</div></td>
                    <td>{a.email}</td>
                    <td><b>{actionLabel(a.action)}</b><div className="mono faint" style={{ fontSize: 12 }}>{a.action}</div></td>
                    <td className="truncate" title={a.target}>{a.target || <span className="faint">—</span>}</td>
                    <td>{a.success ? <Badge kind="ok">Thành công</Badge> : <Badge kind="bad">Thất bại</Badge>}</td>
                  </tr>
                  {open === a.id && (
                    <tr className="row-detail"><td /><td colSpan={5}>
                      <dl className="kv"><dt>Chi tiết</dt><dd>{a.detail || '—'}</dd><dt>Địa chỉ IP</dt><dd className="mono">{a.ip || '—'}</dd><dt>Mã bản ghi</dt><dd className="mono">#{a.id}</dd></dl>
                    </td></tr>
                  )}
                </Fragment>
              ))}
              {d && d.items.length === 0 && <tr><td colSpan={6}><Empty title={any ? 'Không có bản ghi khớp bộ lọc' : 'Chưa có hoạt động nào'}>{any ? 'Thử nới rộng khoảng ngày hoặc xóa bộ lọc.' : 'Thao tác của quản trị viên sẽ được ghi tại đây.'}</Empty></td></tr>}
            </tbody>
          </table>
        </div>
        {d && d.total > 0 && <Pager from={page * TAKE + 1} to={page * TAKE + d.items.length} total={d.total} page={page} pages={pages} onPage={p => { setPage(p); setOpen(null); }} />}
      </section>
    </>
  );
}
