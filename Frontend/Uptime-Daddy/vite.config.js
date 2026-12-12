import { defineConfig } from 'vite'
import process from 'node:process'
import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import react from '@vitejs/plugin-react'

const pushVersion = createHash('sha256')
  .update(readFileSync(new URL('./public/uptime-push.js', import.meta.url)))
  .digest('hex').slice(0, 12)

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  define: { 'import.meta.env.UPTIME_PUSH_VERSION': JSON.stringify(pushVersion) },
  css: {
    transformer: 'postcss',
  },
  build: {
    // lightningcss fejler på semantic-ui-css; esbuild håndterer det.
    cssMinify: 'esbuild',
    rollupOptions: {
      output: {
        manualChunks(id) {
          if (
            id.includes('node_modules/react/') ||
            id.includes('node_modules/react-dom/') ||
            id.includes('node_modules/react-router-dom/') ||
            id.includes('node_modules/scheduler/')
          ) {
            return 'vendor';
          }
          if (
            id.includes('node_modules/semantic-ui-react/') ||
            id.includes('node_modules/semantic-ui-css/')
          ) {
            return 'semantic';
          }
          if (id.includes('node_modules/recharts/')) {
            return 'recharts';
          }
        },
      },
    },
  },
  server: {
    allowedHosts: ['.mercantec.tech', 'localhost'],
    proxy: { '/api': { target: process.env.UD_DEV_API || 'http://localhost:8080', changeOrigin: true } },
  },
})
