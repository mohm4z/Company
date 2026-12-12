import { execSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { fileURLToPath, URL } from 'node:url';
import react from '@vitejs/plugin-react-swc';
import { defineConfig, loadEnv } from 'vite';

const fromSrc = (path: string) => fileURLToPath(new URL(`./src/${path}`, import.meta.url));

const chunkGroups: Array<[name: string, pattern: RegExp]> = [
  ['react', /[\\/]node_modules[\\/](react|react-dom|scheduler|react-router)[\\/]/],
  ['query', /[\\/]node_modules[\\/]@tanstack[\\/]/],
  ['i18n', /[\\/]node_modules[\\/](i18next|react-i18next)[\\/]/],
  ['forms', /[\\/]node_modules[\\/](zod|react-hook-form|@hookform)[\\/]/],
  ['realtime', /[\\/]node_modules[\\/]@microsoft[\\/]signalr[\\/]/],
];

/** `0.0.0+7438c48`: package version + git short hash, the `service.version` of browser error reports. */
function appVersion(): string {
  const { version } = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf-8')) as { version: string };
  try {
    const hash = execSync('git rev-parse --short HEAD', { stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();
    return hash ? `${version}+${hash}` : version;
  } catch {
    return version;
  }
}

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), '');
  // Web.Bff (YARP) address for the dev proxy. Not a VITE_ variable, so it never reaches the bundle.
  const bffUrl = env.BFF_URL ?? 'http://localhost:5016';

  return {
    plugins: [react()],
    define: {
      __APP_VERSION__: JSON.stringify(appVersion()),
    },
    resolve: {
      // Same aliases as tsconfig.app.json "paths". Declared here (not via a tsconfig-paths plugin)
      // so they also work inside SCSS: `@use '@shared/styles' as *;`.
      alias: {
        '@app': fromSrc('app'),
        '@modules': fromSrc('modules'),
        '@shared': fromSrc('shared'),
        '@test': fromSrc('test'),
      },
    },
    server: {
      port: 5173,
      proxy: {
        '/api': { target: bffUrl, changeOrigin: true },
        '/bff': { target: bffUrl, changeOrigin: true },
        // Notification hub (WebSockets only) through Web.Bff's YARP route; production routes /hubs at the ingress.
        '/hubs': { target: bffUrl, changeOrigin: true, ws: true },
        // Identity's sign-in pages (authorize, account) through the gateway. Host is kept (no changeOrigin) so
        // Identity sees this origin in X-Forwarded-Host and sends the browser back here, not to :5016.
        // A regex anchored on "/identity/" so app pages such as /identity-admin/users stay with the SPA.
        '^/identity/': { target: bffUrl, changeOrigin: false },
      },
    },
    css: {
      modules: { localsConvention: 'camelCaseOnly' as const },
    },
    build: {
      // Source maps are produced but not referenced, and not deployed: kept with the build artifacts of each version to
      // read a production stack (docs/plans/LOGGING-PLAN.md §10, B7).
      sourcemap: 'hidden',
      rollupOptions: {
        output: {
          manualChunks(id: string) {
            if (!id.includes('node_modules')) return undefined;
            return chunkGroups.find(([, pattern]) => pattern.test(id))?.[0] ?? 'vendor';
          },
        },
      },
    },
  };
});
