// Chạy đồng bộ trong <head>: đặt data-theme trước khi trình duyệt vẽ trang.
// Lựa chọn lưu ở localStorage: "light" | "dark" | "system" (mặc định: theo hệ thống).
(function () {
  var pref = 'system';
  try { pref = localStorage.getItem('netops_theme') || 'system'; } catch (e) {}
  var dark = pref === 'dark' || (pref === 'system' && window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches);
  document.documentElement.setAttribute('data-theme', dark ? 'dark' : 'light');
  document.documentElement.setAttribute('data-theme-pref', pref);
})();
