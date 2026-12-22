// 是否為線上示範版（GitHub Pages）：建置時由 .env.pages 設定，畫面依此顯示示範提示與一鍵登入
export const DEMO_MODE = import.meta.env.VITE_DEMO === 'true'
