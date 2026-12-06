// Biểu đồ SVG dựng bằng d3 (scale/shape) + React: tự co giãn theo khung, tooltip khi rê chuột,
// chú giải luôn có khi >= 2 chuỗi, màu chữ dùng token văn bản (không dùng màu chuỗi).
import { useEffect, useMemo, useRef, useState } from 'react';
import { scaleLinear, scaleBand } from 'd3-scale';
import { line as d3line, area as d3area, arc as d3arc, pie as d3pie, curveMonotoneX } from 'd3-shape';
import { max as d3max } from 'd3-array';

/** Màu chuỗi theo thứ tự cố định (CSS var đổi theo sáng/tối). */
export const SERIES = ['var(--c1)', 'var(--c2)', 'var(--c3)', 'var(--c4)', 'var(--c5)', 'var(--c6)'];

function useWidth() {
  const ref = useRef(null);
  const [w, setW] = useState(0);
  useEffect(() => {
    const el = ref.current;
    if (!el) return undefined;
    const ro = new ResizeObserver(([e]) => setW(Math.floor(e.contentRect.width)));
    ro.observe(el);
    return () => ro.disconnect();
  }, []);
  return [ref, w];
}

export function Legend({ items }) {
  return (
    <div className="legend" style={{ marginBottom: 10 }}>
      {items.map(it => <span key={it.name}><i style={{ background: it.color }} />{it.name}</span>)}
    </div>
  );
}

function Tip({ x, y, title, rows }) {
  return (
    <div className="chart-tip" style={{ left: x, top: y }}>
      <b>{title}</b>
      {rows.map(r => <div key={r.name}><i style={{ background: r.color }} />{r.name}<span>{r.value}</span></div>)}
    </div>
  );
}

const M = { top: 12, right: 16, bottom: 26, left: 40 };

/**
 * Biểu đồ đường nhiều chuỗi.
 * labels: nhãn trục x; series: [{ name, color, values: (number|null)[] }]
 */
export function LineChart({ labels, series, height = 240, yMax, fmt = v => v, threshold, area, ariaLabel }) {
  const [ref, w] = useWidth();
  const [hover, setHover] = useState(null);
  const direct = series.length > 1 && series.length <= 4;
  const right = direct ? 86 : M.right;
  const iw = Math.max(0, w - M.left - right), ih = height - M.top - M.bottom;
  const n = labels.length;

  const { x, y, ticks, paths } = useMemo(() => {
    const top = yMax ?? Math.max(1, d3max(series.flatMap(s => s.values.filter(v => v != null))) || 1) * 1.1;
    const x = scaleLinear().domain([0, Math.max(1, n - 1)]).range([0, iw]);
    const y = scaleLinear().domain([0, top]).nice().range([ih, 0]);
    const ln = d3line().defined(v => v != null).x((_, i) => x(i)).y(v => y(v)).curve(curveMonotoneX);
    const ar = d3area().defined(v => v != null).x((_, i) => x(i)).y0(ih).y1(v => y(v)).curve(curveMonotoneX);
    return { x, y, ticks: y.ticks(4), paths: series.map(s => ({ line: ln(s.values), area: ar(s.values) })) };
  }, [series, n, iw, ih, yMax]);

  const step = Math.max(1, Math.ceil(n / Math.max(2, Math.floor(iw / 70))));
  const onMove = e => {
    const r = e.currentTarget.getBoundingClientRect();
    const i = Math.round(x.invert(e.clientX - r.left - M.left));
    setHover(i >= 0 && i < n ? i : null);
  };

  // nhãn trực tiếp cuối đường, tránh chồng nhau
  const ends = direct ? series.map((s, k) => {
    let i = s.values.length - 1;
    while (i >= 0 && s.values[i] == null) i--;
    return { k, name: s.name, y: i >= 0 ? y(s.values[i]) : null };
  }).filter(e => e.y != null).sort((a, b) => a.y - b.y) : [];
  for (let i = 1; i < ends.length; i++) if (ends[i].y - ends[i - 1].y < 14) ends[i].y = ends[i - 1].y + 14;

  return (
    <div className="chart-box">
      {series.length > 1 && <Legend items={series} />}
      <div ref={ref} className="chart" style={{ height }}>
        {w > 0 && (
          <svg role="img" aria-label={ariaLabel} onMouseMove={onMove} onMouseLeave={() => setHover(null)}>
            <g transform={`translate(${M.left},${M.top})`}>
              {ticks.map(t => (
                <g key={t}>
                  <line className="grid-line" x1={0} x2={iw} y1={y(t)} y2={y(t)} />
                  <text className="axis" x={-8} y={y(t)} dy="0.32em" textAnchor="end">{fmt(t)}</text>
                </g>
              ))}
              {labels.map((l, i) => (i % step === 0 || i === n - 1) && (i === n - 1 || n - 1 - i >= step / 2) && (
                <text key={i} className="axis" x={x(i)} y={ih + 18} textAnchor={i === 0 ? 'start' : i === n - 1 ? 'end' : 'middle'}>{l}</text>
              ))}
              {threshold != null && threshold <= y.domain()[1] && <>
                <line className="thr" x1={0} x2={iw} y1={y(threshold)} y2={y(threshold)} />
                <text className="thr-label" x={iw} y={y(threshold) - 5} textAnchor="end">ngưỡng {fmt(threshold)}</text>
              </>}
              {paths.map((p, k) => (
                <g key={series[k].name}>
                  {area && <path d={p.area} fill={series[k].color} opacity={0.12} />}
                  <path d={p.line} fill="none" stroke={series[k].color} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
                  {/* điểm đứng một mình (2 bên không có số liệu) không vẽ được thành đường -> vẽ chấm */}
                  {series[k].values.map((v, i, a) => v != null && a[i - 1] == null && a[i + 1] == null && (
                    <circle key={i} cx={x(i)} cy={y(v)} r={2.5} fill={series[k].color} />
                  ))}
                </g>
              ))}
              {ends.map(e => (
                <text key={e.name} className="axis" x={iw + 8} y={e.y} dy="0.32em" style={{ fill: 'var(--ink-2)' }}>
                  <tspan fill={series[e.k].color}>■ </tspan>{e.name.length > 11 ? e.name.slice(0, 10) + '…' : e.name}
                </text>
              ))}
              {hover != null && <>
                <line className="hover-line" x1={x(hover)} x2={x(hover)} y1={0} y2={ih} />
                {series.map(s => s.values[hover] != null && (
                  <circle key={s.name} cx={x(hover)} cy={y(s.values[hover])} r={4} fill={s.color} stroke="var(--panel)" strokeWidth={2} />
                ))}
              </>}
              <rect width={iw} height={ih} fill="transparent" />
            </g>
          </svg>
        )}
      </div>
      {hover != null && w > 0 && (
        <Tip x={Math.min(Math.max(M.left + x(hover), 80), w - 80)} y={M.top + 8 + (series.length > 1 ? 30 : 0)}
          title={labels[hover]}
          rows={series.map(s => ({ name: s.name, color: s.color, value: s.values[hover] == null ? '—' : fmt(s.values[hover]) }))} />
      )}
    </div>
  );
}

/**
 * Cột chồng theo ngày. series: [{ name, color, values }]
 */
export function StackedBars({ labels, series, height = 220, fmt = v => v, ariaLabel }) {
  const [ref, w] = useWidth();
  const [hover, setHover] = useState(null);
  const iw = Math.max(0, w - M.left - M.right), ih = height - M.top - M.bottom;
  const totals = labels.map((_, i) => series.reduce((a, s) => a + (s.values[i] || 0), 0));
  const x = scaleBand().domain(labels.map((_, i) => i)).range([0, iw]).paddingInner(labels.length > 40 ? 0.15 : 0.3).paddingOuter(0.1);
  const y = scaleLinear().domain([0, Math.max(1, d3max(totals) || 1)]).nice().range([ih, 0]);
  const ticks = y.ticks(4).filter(t => Number.isInteger(t) || fmt !== String);
  const step = Math.max(1, Math.ceil(labels.length / Math.max(2, Math.floor(iw / 60))));
  const bw = x.bandwidth();

  return (
    <div className="chart-box">
      {series.length > 1 && <Legend items={series} />}
      <div ref={ref} className="chart" style={{ height }}>
        {w > 0 && (
          <svg role="img" aria-label={ariaLabel} onMouseLeave={() => setHover(null)}>
            <g transform={`translate(${M.left},${M.top})`}>
              {ticks.map(t => (
                <g key={t}>
                  <line className="grid-line" x1={0} x2={iw} y1={y(t)} y2={y(t)} />
                  <text className="axis" x={-8} y={y(t)} dy="0.32em" textAnchor="end">{fmt(t)}</text>
                </g>
              ))}
              {labels.map((l, i) => i % step === 0 && (
                <text key={i} className="axis" x={x(i) + bw / 2} y={ih + 18} textAnchor="middle">{l}</text>
              ))}
              {labels.map((_, i) => {
                let acc = 0;
                const segs = series.map(s => {
                  const v = s.values[i] || 0;
                  const y0 = y(acc), y1 = y(acc + v);
                  acc += v;
                  return { s, v, y0, y1 };
                }).filter(g => g.v > 0);
                return (
                  <g key={i} onMouseEnter={() => setHover(i)}>
                    <rect x={x(i) - 2} y={0} width={bw + 4} height={ih} fill="transparent" />
                    {segs.map((g, k) => {
                      const h = Math.max(0, g.y0 - g.y1 - (k > 0 ? 2 : 0));   // khe 2px giữa các đoạn
                      const top = k === segs.length - 1;
                      const r = top ? Math.min(4, bw / 2, h) : 0;
                      const x0 = x(i), yTop = g.y1, yBot = g.y1 + h;
                      return <path key={g.s.name} fill={g.s.color} opacity={hover == null || hover === i ? 1 : 0.55}
                        d={`M${x0},${yBot} V${yTop + r} Q${x0},${yTop} ${x0 + r},${yTop} H${x0 + bw - r} Q${x0 + bw},${yTop} ${x0 + bw},${yTop + r} V${yBot} Z`} />;
                    })}
                  </g>
                );
              })}
              <line x1={0} x2={iw} y1={ih} y2={ih} stroke="var(--line-strong)" />
            </g>
          </svg>
        )}
      </div>
      {hover != null && w > 0 && (
        <Tip x={Math.min(Math.max(M.left + x(hover) + bw / 2, 80), w - 80)} y={Math.max(30, M.top + y(totals[hover]) + (series.length > 1 ? 30 : 0))}
          title={labels[hover]}
          rows={[...series.map(s => ({ name: s.name, color: s.color, value: fmt(s.values[hover] || 0) })),
            ...(series.length > 1 ? [{ name: 'Tổng', color: 'transparent', value: fmt(totals[hover]) }] : [])]} />
      )}
    </div>
  );
}

/** Biểu đồ vành khuyên + chú giải có số và phần trăm. items: [{ label, value, color }] */
export function Donut({ items, center, sub, ariaLabel }) {
  const [hover, setHover] = useState(null);
  const total = items.reduce((a, b) => a + b.value, 0);
  const arcs = useMemo(() => d3pie().value(d => d.value).sort(null).padAngle(items.length > 1 ? 0.03 : 0)(items.filter(i => i.value > 0)), [items]);
  const arc = d3arc().innerRadius(48).outerRadius(70).cornerRadius(3);
  const arcHover = d3arc().innerRadius(48).outerRadius(74).cornerRadius(3);
  const h = hover != null ? items.find(i => i.label === hover) : null;
  return (
    <div className="donut-wrap">
      <svg viewBox="-75 -75 150 150" role="img" aria-label={ariaLabel}>
        {total === 0 && <circle r={59} fill="none" stroke="var(--sunken)" strokeWidth={22} />}
        {arcs.map(a => (
          <path key={a.data.label} d={(hover === a.data.label ? arcHover : arc)(a)} fill={a.data.color}
            onMouseEnter={() => setHover(a.data.label)} onMouseLeave={() => setHover(null)} />
        ))}
        <text className="donut-center" textAnchor="middle" y={h ? 2 : 4} fontSize={h ? 20 : 24}>{h ? h.value.toLocaleString('vi-VN') : center ?? total.toLocaleString('vi-VN')}</text>
        <text className="donut-sub" textAnchor="middle" y={20}>{h ? h.label : sub}</text>
      </svg>
      <ul className="dlegend">
        {items.map(i => (
          <li key={i.label} onMouseEnter={() => setHover(i.label)} onMouseLeave={() => setHover(null)}>
            <i className="legend-dot" style={{ background: i.color }} />
            <span className="truncate" style={{ maxWidth: 'none' }}>{i.label}</span>
            <span className="v">{i.value.toLocaleString('vi-VN')}</span>
            <span className="p">{total ? Math.round(i.value / total * 100) + '%' : '—'}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** Danh sách thanh ngang (top N). items: [{ label, value, sub }] */
export function HBars({ items, fmt = v => v.toLocaleString('vi-VN'), color = 'var(--brand)', empty = 'Chưa có dữ liệu.' }) {
  const top = Math.max(1, ...items.map(i => i.value));
  if (!items.length) return <p className="faint" style={{ fontSize: 13.5 }}>{empty}</p>;
  return (
    <div className="hbars">
      {items.map(i => (
        <div key={i.label + (i.sub || '')} className="hbar">
          <span className="truncate" style={{ maxWidth: 'none' }}>{i.label}{i.sub && <span className="faint"> · {i.sub}</span>}</span>
          <span className="v">{fmt(i.value)}</span>
          <div className="track"><i style={{ width: (i.value / top * 100) + '%', background: color }} /></div>
        </div>
      ))}
    </div>
  );
}
