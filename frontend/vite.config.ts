import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

// 建置結果輸出到 API 專案的 wwwroot：部署時仍由 ASP.NET Core 提供前端（同一個網域，不需要 CORS）
// 開發時（npm run dev）把 /api 與 /health 轉給本機的 API（dotnet run，http://localhost:5245）
export default defineConfig({
  plugins: [vue()],
  resolve: { alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) } },
  build: {
    outDir: '../src/InventoryApi/wwwroot',
    emptyOutDir: true,
  },
  server: {
    port: 5173,
    proxy: {
      '/api': 'http://localhost:5245',
      '/health': 'http://localhost:5245',
    },
  },
})
