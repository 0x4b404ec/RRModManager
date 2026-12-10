import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import tailwindcss from '@tailwindcss/vite'

export default defineConfig({
  // WebView2 通过 http://app.local/ 提供静态文件，相对路径最稳，避免打包后 404。
  base: './',
  plugins: [vue(), tailwindcss()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    // WebView2 固定是 Chromium，不需要为老浏览器降级。
    target: 'chrome120',
  },
  server: {
    port: 5173,
  },
})
