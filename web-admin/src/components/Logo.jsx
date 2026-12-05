// Logo NetOps – cùng hình học với icon app Android (res/drawable/ic_launcher_*.xml):
// nền #0E86A3, 2 thanh server trắng có đèn, khung 108×108, thanh nằm trong vùng an toàn ở giữa.
// Giữ màu cố định (không theo theme) để logo web và icon điện thoại luôn giống nhau.
export default function Logo({ size = 34 }) {
  const bar = 'h38a3.5,3.5 0 0 1 3.5 3.5v9a3.5,3.5 0 0 1-3.5 3.5h-38a3.5,3.5 0 0 1-3.5-3.5v-9a3.5,3.5 0 0 1 3.5-3.5z';
  return (
    <svg className="logo-mark" width={size} height={size} viewBox="0 0 108 108" aria-hidden="true" focusable="false">
      <rect width="108" height="108" rx="24" fill="#0E86A3" />
      <path d={'M35 34' + bar} fill="#fff" />
      <path d={'M35 58' + bar} fill="#fff" fillOpacity=".9" />
      <circle cx="41" cy="42" r="2.6" fill="#0E86A3" />
      <circle cx="41" cy="66" r="2.6" fill="#0E86A3" />
    </svg>
  );
}
