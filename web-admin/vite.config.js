import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// Build ra thư mục dist/ (Nginx trên Server 3 phục vụ thư mục này).
// public/config.js và public/theme-init.js được chép nguyên vào dist/.
export default defineConfig({
  plugins: [react()],
  build: { outDir: 'dist', sourcemap: false, chunkSizeWarningLimit: 900 },
  server: { port: 5173 }
});
