import path from 'path'
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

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
        target: 'http://localhost:5158',
        changeOrigin: true,
        ws: true,
      },
      '/api': {
        target: 'http://localhost:5158',
        changeOrigin: true,
      },
    },
  },
  css: {
    postcss: './postcss.config.ts',
  },
})