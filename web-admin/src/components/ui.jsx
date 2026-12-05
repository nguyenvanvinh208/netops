// Component giao diện dùng chung: thông báo, hộp thoại, xác nhận, ô nhập, nhãn trạng thái, công tắc...
import { createContext, useCallback, useContext, useEffect, useId, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { LuX } from 'react-icons/lu';
import { initials } from '../lib/format.js';

// ================================================================ thông báo nhỏ (toast)
const ToastCtx = createContext(() => {});
export const useToast = () => useContext(ToastCtx);

export function ToastProvider({ children }) {
  const [items, setItems] = useState([]);
  const remove = useCallback(id => setItems(xs => xs.filter(x => x.id !== id)), []);
  const toast = useCallback((message, kind = 'info', ms = 4500) => {
    const id = Math.random().toString(36).slice(2);
    setItems(xs => [...xs.slice(-3), { id, message, kind }]);
    setTimeout(() => remove(id), ms);
  }, [remove]);
  return (
    <ToastCtx.Provider value={toast}>
      {children}
      <div id="toasts" role="status" aria-live="polite">
        {items.map(t => (
          <div key={t.id} className={'toast ' + t.kind}>
            <div>{t.message}</div>
            <button type="button" aria-label="Đóng thông báo" onClick={() => remove(t.id)}>×</button>
          </div>
        ))}
      </div>
    </ToastCtx.Provider>
  );
}

// ================================================================ hộp thoại
/**
 * <Modal open onClose title description footer wide>children</Modal>
 * Bẫy focus trong hộp thoại, Esc để đóng, trả focus về chỗ cũ khi đóng.
 */
export function Modal({ open, onClose, title, description, footer, wide, children, busy }) {
  const ref = useRef(null);
  const titleId = useId();
  // giữ hàm/biến mới nhất trong ref để effect chỉ chạy khi mở/đóng (không giật focus mỗi lần gõ phím)
  const live = useRef({ onClose, busy });
  live.current = { onClose, busy };
  useEffect(() => {
    if (!open) return undefined;
    const prev = document.activeElement;
    const el = ref.current;
    const first = el?.querySelector('[autofocus], input:not([type=hidden]):not([disabled]), select, textarea, button:not([disabled])');
    setTimeout(() => first?.focus(), 0);
    const onKey = e => {
      if (e.key === 'Escape' && !live.current.busy) { e.stopPropagation(); live.current.onClose?.(); }
      if (e.key === 'Tab' && el) {
        const f = [...el.querySelectorAll('button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), a[href], [tabindex]:not([tabindex="-1"])')];
        if (!f.length) return;
        if (e.shiftKey && document.activeElement === f[0]) { e.preventDefault(); f[f.length - 1].focus(); }
        else if (!e.shiftKey && document.activeElement === f[f.length - 1]) { e.preventDefault(); f[0].focus(); }
      }
    };
    document.addEventListener('keydown', onKey, true);
    return () => { document.removeEventListener('keydown', onKey, true); prev?.focus?.(); };
  }, [open]);
  if (!open) return null;
  return createPortal(
    <div className="backdrop" onMouseDown={e => { if (e.target === e.currentTarget && !busy) onClose?.(); }}>
      <div ref={ref} className={'dialog' + (wide ? ' wide' : '')} role="dialog" aria-modal="true" aria-labelledby={titleId}>
        <header>
          <div style={{ display: 'flex', alignItems: 'flex-start', gap: 12 }}>
            <h2 id={titleId} style={{ flex: 1 }}>{title}</h2>
            <button type="button" className="btn btn-ghost btn-sm btn-icon" aria-label="Đóng" onClick={onClose} disabled={busy}><LuX /></button>
          </div>
          {description && <p>{description}</p>}
        </header>
        <div className="body">{children}</div>
        {footer && <footer>{footer}</footer>}
      </div>
    </div>,
    document.getElementById('layer')
  );
}

// ================================================================ xác nhận (trả về Promise<boolean>)
const ConfirmCtx = createContext(async () => false);
export const useConfirm = () => useContext(ConfirmCtx);

export function ConfirmProvider({ children }) {
  const [req, setReq] = useState(null);
  const [typed, setTyped] = useState('');
  const confirm = useCallback(opts => new Promise(resolve => { setTyped(''); setReq({ ...opts, resolve }); }), []);
  const done = ok => { req?.resolve(ok); setReq(null); };
  const blocked = req?.requireText && typed.trim() !== req.requireText;
  return (
    <ConfirmCtx.Provider value={confirm}>
      {children}
      <Modal open={!!req} onClose={() => done(false)} title={req?.title} description={req?.body}
        footer={<>
          <button type="button" className="btn" onClick={() => done(false)}>Hủy</button>
          <button type="button" className={'btn ' + (req?.danger ? 'btn-danger solid' : 'btn-primary')} disabled={blocked} onClick={() => done(true)}>
            {req?.confirmText || 'Xác nhận'}</button>
        </>}>
        {req?.requireText && (
          <Field label={<>Gõ <b className="mono">{req.requireText}</b> để xác nhận</>}>
            <input className="input" value={typed} onChange={e => setTyped(e.target.value)} autoComplete="off" spellCheck={false}
              onKeyDown={e => { if (e.key === 'Enter' && !blocked) done(true); }} />
          </Field>
        )}
      </Modal>
    </ConfirmCtx.Provider>
  );
}

// ================================================================ phần tử nhỏ
export function Field({ label, hint, error, children }) {
  return (
    <label className="field">
      <span>{label}</span>
      {children}
      {hint && !error && <small>{hint}</small>}
      {error && <span className="error" role="alert">{error}</span>}
    </label>
  );
}

export const Badge = ({ kind = '', plain, children, title }) =>
  <span className={'badge ' + kind + (plain ? ' plain' : '')} title={title}>{children}</span>;

/** Điều khiển phân đoạn: options = [[value, label, count?]] */
export function Seg({ value, onChange, options, label }) {
  return (
    <div className="seg" role="group" aria-label={label}>
      {options.map(([v, l, c]) => (
        <button key={v} type="button" aria-pressed={value === v} onClick={() => onChange(v)}>
          {l}{c != null && <span className="count">{c}</span>}
        </button>
      ))}
    </div>
  );
}

export function Switch({ checked, onChange, label, disabled }) {
  return (
    <button type="button" role="switch" aria-checked={!!checked} aria-label={label} disabled={disabled}
      className={'switch' + (checked ? ' on' : '')} onClick={() => onChange(!checked)}><i /></button>
  );
}

export const Avatar = ({ name }) => <span className="avatar">{initials(name)}</span>;

export function Empty({ title, children, action }) {
  return (
    <div className="empty">
      <h3>{title}</h3>
      {children && <p>{children}</p>}
      {action}
    </div>
  );
}

export const Skeleton = ({ h = 14, style }) => <div className="skeleton" style={{ height: h, ...style }} />;

export function ErrorBox({ error, onRetry }) {
  if (!error) return null;
  return (
    <div className="alert-inline" role="alert" style={{ display: 'flex', gap: 12, alignItems: 'center', justifyContent: 'space-between', marginBottom: 14 }}>
      <span>{error.message}</span>
      {onRetry && <button className="btn btn-sm" onClick={onRetry}>Thử lại</button>}
    </div>
  );
}

export function PageHead({ title, children, actions }) {
  return (
    <div className="page-head">
      <div><h1>{title}</h1>{children && <p>{children}</p>}</div>
      {actions && <div className="actions">{actions}</div>}
    </div>
  );
}
