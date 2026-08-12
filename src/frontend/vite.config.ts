import path from 'path'
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

const backendPort = process.env.BACKEND_PORT || '5158'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  resolve: {
    alias: {
      '@': path.resolve(__dirname, './src'),
      '@renderer': path.resolve(__dirname, './src'),
    },
  },
  build: {
    outDir: '../backend/wwwroot',
    emptyOutDir: true,
  },
  server: {
    proxy: {
      '/api/fs/watch': {
        target: `http://localhost:${backendPort}`,
        changeOrigin: true,
        ws: true,
      },
      '/api': {
        target: `http://localhost:${backendPort}`,
        changeOrigin: true,
        ws: true,
      },
    },
  },
  css: {
    postcss: './postcss.config.ts',
  },
})