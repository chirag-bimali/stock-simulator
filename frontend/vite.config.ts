import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

// The dev server proxies /api to the .NET backend so the browser sees one address.
export default defineConfig({
  plugins: [react(), tailwindcss()],
  // Pre-bundle these on start so the dev server never swaps React's copy mid-session.
  optimizeDeps: {
    include: ['react', 'react-dom/client', '@tanstack/react-router', 'lucide-react'],
  },
  server: {
    host: '0.0.0.0',
    port: 5173,
    proxy: {
      '/api': { target: 'http://127.0.0.1:5080', changeOrigin: true },
    },
  },
})
