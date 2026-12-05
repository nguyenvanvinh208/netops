import { useId } from 'react';

// Logo NetOps – giống ô logo ở màn hình khởi động app Android (fragment_splash.xml):
// ô bo góc gradient #22D3EE -> #4C8DFF, khiên có dấu tích màu #04122A ở giữa.
// Màu cố định (không theo theme) để web và điện thoại luôn giống nhau.
const SHIELD = 'M33.33 22.92C33.33 33.33 26.04 38.54 17.37 41.56C16.92 41.72 16.43 41.71 15.98 41.54C7.29 38.54 0 33.33 0 22.92L0 8.33C0 7.78.22 7.25.61 6.86C1 6.47 1.53 6.25 2.08 6.25C6.25 6.25 11.46 3.75 15.08.58C15.52.21 16.09 0 16.67 0C17.25 0 17.81.21 18.25.58C21.9 3.77 27.08 6.25 31.25 6.25C31.8 6.25 32.33 6.47 32.72 6.86C33.11 7.25 33.33 7.78 33.33 8.33Z';

export default function Logo({ size = 34 }) {
  const id = useId().replace(/:/g, '');
  return (
    <svg className="logo-mark" width={size} height={size} viewBox="0 0 104 104" aria-hidden="true" focusable="false">
      <defs>
        <linearGradient id={id} x1="0" y1="0" x2="1" y2="1">
          <stop offset="0" stopColor="#22D3EE" />
          <stop offset="1" stopColor="#4C8DFF" />
        </linearGradient>
      </defs>
      <rect width="104" height="104" rx="30" fill={`url(#${id})`} />
      <g transform="translate(27 27)" fill="none" stroke="#04122A" strokeWidth="3.4" strokeLinecap="round" strokeLinejoin="round">
        <path d={SHIELD} transform="translate(8.33 4.17)" />
        <path d="M0 4.17 4.17 8.33 12.5 0" transform="translate(18.75 20.83)" />
      </g>
    </svg>
  );
}
