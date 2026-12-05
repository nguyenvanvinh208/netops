// Bảng dữ liệu dùng chung cho các trang CRUD: tìm kiếm (không phân biệt dấu), sắp xếp, phân trang,
// chọn nhiều dòng để thao tác hàng loạt, trạng thái đang tải / lỗi / trống.
import { useEffect, useMemo, useState } from 'react';
import { LuSearch, LuArrowUp, LuArrowDown, LuChevronsUpDown } from 'react-icons/lu';
import { fold } from '../lib/format.js';
import { Empty, ErrorBox, Skeleton } from './ui.jsx';

export default function DataTable({
  columns, rows, rowKey = 'id', loading, error, onRetry,
  searchText, searchPlaceholder = 'Tìm kiếm',
  toolbar, actions, selectable, bulk,
  initialSort, pageSizes = [10, 25, 50], empty, onRowClick, rowClass, caption
}) {
  const [q, setQ] = useState('');
  const [sort, setSort] = useState(initialSort || null);   // { key, dir: 1 | -1 }
  const [page, setPage] = useState(0);
  const [size, setSize] = useState(pageSizes[0]);
  const [sel, setSel] = useState(() => new Set());
  const keyOf = typeof rowKey === 'function' ? rowKey : r => r[rowKey];
  const list = rows || [];

  // bỏ chọn những dòng không còn tồn tại sau khi tải lại
  useEffect(() => {
    setSel(s => { const keys = new Set(list.map(keyOf)); const n = new Set([...s].filter(k => keys.has(k))); return n.size === s.size ? s : n; });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [rows]);
  useEffect(() => { setPage(0); }, [q, size, rows?.length]);

  const shown = useMemo(() => {
    let r = list;
    if (q && searchText) { const f = fold(q.trim()); r = r.filter(x => fold(searchText(x)).includes(f)); }
    const col = sort && columns.find(c => c.key === sort.key);
    if (col?.sort) {
      const val = typeof col.sort === 'function' ? col.sort : x => x[col.key];
      r = [...r].sort((a, b) => {
        const va = val(a), vb = val(b);
        if (va == null && vb == null) return 0;
        if (va == null) return 1;
        if (vb == null) return -1;
        return (typeof va === 'string' ? va.localeCompare(vb, 'vi') : va > vb ? 1 : va < vb ? -1 : 0) * sort.dir;
      });
    }
    return r;
  }, [list, q, sort, columns, searchText]);

  const pages = Math.max(1, Math.ceil(shown.length / size));
  const cur = Math.min(page, pages - 1);
  const slice = shown.slice(cur * size, cur * size + size);
  const allOnPage = slice.length > 0 && slice.every(r => sel.has(keyOf(r)));
  const selectedRows = list.filter(r => sel.has(keyOf(r)));
  const colCount = columns.length + (selectable ? 1 : 0);

  const toggle = k => setSel(s => { const n = new Set(s); n.has(k) ? n.delete(k) : n.add(k); return n; });
  const togglePage = () => setSel(s => {
    const n = new Set(s);
    slice.forEach(r => (allOnPage ? n.delete(keyOf(r)) : n.add(keyOf(r))));
    return n;
  });
  const clickSort = c => {
    if (!c.sort) return;
    setSort(s => (s?.key === c.key ? { key: c.key, dir: -s.dir } : { key: c.key, dir: 1 }));
  };

  return (
    <section className="panel">
      <div className="panel-body" style={{ paddingBottom: 0 }}>
        <ErrorBox error={error} onRetry={onRetry} />
        <div className="toolbar">
          {toolbar}
          <div className="grow" />
          {searchText && (
            <label className="input-icon" style={{ minWidth: 240 }}>
              <LuSearch aria-hidden="true" />
              <input className="input" type="search" value={q} onChange={e => setQ(e.target.value)} placeholder={searchPlaceholder} aria-label={searchPlaceholder} />
            </label>
          )}
          {actions}
        </div>
        {selectable && selectedRows.length > 0 && (
          <div className="bulkbar" role="region" aria-label="Thao tác hàng loạt">
            <b>Đã chọn {selectedRows.length}</b>
            {bulk?.(selectedRows, () => setSel(new Set()))}
            <button className="btn btn-ghost btn-sm" onClick={() => setSel(new Set())}>Bỏ chọn</button>
          </div>
        )}
      </div>
      <div className="table-wrap">
        <table>
          {caption && <caption className="sr-only">{caption}</caption>}
          <thead>
            <tr>
              {selectable && (
                <th style={{ width: 40 }}>
                  <input type="checkbox" className="check" checked={allOnPage} onChange={togglePage} aria-label="Chọn tất cả dòng trên trang" />
                </th>
              )}
              {columns.map(c => {
                const on = sort?.key === c.key;
                return (
                  <th key={c.key} style={{ width: c.width, textAlign: c.align }} className={c.sort ? 'sortable' : ''}
                    aria-sort={on ? (sort.dir > 0 ? 'ascending' : 'descending') : undefined}
                    onClick={() => clickSort(c)}
                    onKeyDown={e => { if (c.sort && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); clickSort(c); } }}
                    tabIndex={c.sort ? 0 : undefined}>
                    {c.header}
                    {c.sort && <span className="arrow" aria-hidden="true">{on ? (sort.dir > 0 ? <LuArrowUp /> : <LuArrowDown />) : <LuChevronsUpDown />}</span>}
                  </th>
                );
              })}
            </tr>
          </thead>
          <tbody>
            {loading && !rows && [0, 1, 2, 3].map(i => (
              <tr key={i}><td colSpan={colCount}><Skeleton /></td></tr>
            ))}
            {rows && slice.map(r => {
              const k = keyOf(r);
              return (
                <tr key={k} className={(onRowClick ? 'clickable ' : '') + (sel.has(k) ? 'selected ' : '') + (rowClass?.(r) || '')}
                  onClick={onRowClick ? e => { if (!e.target.closest('button, a, input, select, label')) onRowClick(r); } : undefined}>
                  {selectable && (
                    <td><input type="checkbox" className="check" checked={sel.has(k)} onChange={() => toggle(k)} aria-label="Chọn dòng" /></td>
                  )}
                  {columns.map(c => (
                    <td key={c.key} style={{ textAlign: c.align }} className={c.className}>{c.render ? c.render(r) : r[c.key]}</td>
                  ))}
                </tr>
              );
            })}
            {rows && shown.length === 0 && (
              <tr><td colSpan={colCount}>
                {q
                  ? <Empty title="Không có kết quả khớp">Thử từ khóa khác hoặc xóa ô tìm kiếm.</Empty>
                  : <Empty title={empty?.title || 'Chưa có dữ liệu'} action={empty?.action}>{empty?.text}</Empty>}
              </td></tr>
            )}
          </tbody>
        </table>
      </div>
      {rows && shown.length > 0 && (
        <Pager from={cur * size + 1} to={cur * size + slice.length} total={shown.length} page={cur} pages={pages}
          onPage={setPage} size={size} sizes={pageSizes} onSize={setSize} />
      )}
    </section>
  );
}

export function Pager({ from, to, total, page, pages, onPage, size, sizes, onSize }) {
  return (
    <div className="pager">
      <span>{from}–{to} trên {total.toLocaleString('vi-VN')}</span>
      <div className="pages">
        {sizes && (
          <select className="input table-select" value={size} onChange={e => onSize(+e.target.value)} aria-label="Số dòng mỗi trang">
            {sizes.map(n => <option key={n} value={n}>{n} dòng/trang</option>)}
          </select>
        )}
        <button className="btn btn-sm" disabled={page === 0} onClick={() => onPage(page - 1)}>Trước</button>
        <span>Trang {page + 1}/{pages}</span>
        <button className="btn btn-sm" disabled={page >= pages - 1} onClick={() => onPage(page + 1)}>Sau</button>
      </div>
    </div>
  );
}
