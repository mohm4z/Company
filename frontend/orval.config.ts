import { defineConfig } from 'orval';

/**
 * One entry per backend service. Output goes to src/shared/api/generated/<service>/ and is never edited by hand.
 * Uncomment a service once it publishes its OpenAPI document through Web.Bff (YARP), then run `npm run generate:api`.
 * The URLs below are the expected shape; confirm them with the backend team.
 */
// `basePath`: prefixed to the document's paths. Most services' paths start at their own root (`/customers`), so it is
// `/<service>`; Integration's already start with `/integration`, so it passes ''.
const service = (name: string, target: string, basePath = `/${name}`) => ({
  input: { target },
  output: {
    target: `src/shared/api/generated/${name}/${name}.ts`,
    schemas: `src/shared/api/generated/${name}/model`,
    client: 'react-query' as const,
    httpClient: 'fetch' as const,
    mode: 'single' as const,
    clean: true,
    // Request paths become `/<service>/...`; httpClient prefixes VITE_API_BASE_URL (`/api`).
    baseUrl: basePath,
    override: {
      mutator: { path: 'src/shared/api/httpClient.ts', name: 'httpRequest' },
      // httpRequest throws ApiError on non-2xx, so generated functions resolve to the body only.
      fetch: { includeHttpResponseReturnType: false },
      query: { signal: true },
    },
  },
});

// Web.Bff address, same variable as the Vite dev proxy (vite.config.ts). Default: the usual local gateway.
const bffUrl = process.env.BFF_URL ?? 'http://localhost:5016';

export default defineConfig({
  sales: service('sales', `${bffUrl}/api/sales/openapi/v1.json`),
  inventory: service('inventory', `${bffUrl}/api/inventory/openapi/v1.json`),
  identity: service('identity', `${bffUrl}/api/identity/openapi/v1.json`),
  authz: service('authz', `${bffUrl}/api/authz/openapi/v1.json`),
  // workflow: service('workflow', 'http://localhost:5016/api/workflow/openapi/v1.json'),
  audit: service('audit', `${bffUrl}/api/audit/openapi/v1.json`),
  // Background jobs (docs/plans/BACKGROUND-JOBS-PLAN.md §8, §10): every worker serves the same document with paths
  // `/jobs/{service}/...`, so one client serves every worker (`service` is a path parameter). The paths already start
  // with `/jobs`, so the base URL is '' (the `service` helper's `/jobs` would give `/api/jobs/jobs/...`).
  jobs: (() => {
    const jobs = service('jobs', `${bffUrl}/api/jobs/sales/openapi/v1.json`);
    return { ...jobs, output: { ...jobs.output, baseUrl: '' } };
  })(),
  // Paths are `/integration/...` (Web.Bff strips only `/api`, docs/plans/INTEGRATION-PLAN.md §12).
  integration: service('integration', `${bffUrl}/api/integration/openapi/v1.json`, ''),
});

// Keeps `service` referenced while every entry above is commented out.
export { service };
