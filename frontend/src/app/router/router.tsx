import { createBrowserRouter, type RouteObject } from 'react-router';
import { routePattern, setClientErrorRoute } from '@shared/errors/clientErrors';
import type { ModuleRoute } from '@shared/types/module';
import { AuthCallbackPage } from '../auth/AuthCallbackPage';
import { LoggedOutPage } from '../auth/LoggedOutPage';
import { LoginPage } from '../auth/LoginPage';
import { AppErrorBoundary } from '../errors/AppErrorBoundary';
import { NotFoundPage } from '../errors/NotFoundPage';
import { AppShell } from '../layout/AppShell';
import { HomePage } from '../layout/HomePage';
import { appModules } from '../modules';
import { RequireAuth } from './guards/RequireAuth';
import { RequirePermission } from './guards/RequirePermission';

/**
 * Wraps every module route that declares `handle.permission` in <RequirePermission>.
 * Modules cannot import app/, so they declare the permission and the router enforces it.
 */
function withPermissionGuards(routes: readonly ModuleRoute[]): RouteObject[] {
  return routes.map((route) => {
    const guarded = (route.children ? { ...route, children: withPermissionGuards(route.children) } : route) as RouteObject;
    const permission = route.handle?.permission;
    return permission ? { element: <RequirePermission permission={permission} />, children: [guarded] } : guarded;
  });
}

/** `/__dev/crash`: a page that always fails, for the browser error demo (docs/plans/LOGGING-PLAN.md §13 phase L5). Outside the signed-in shell, so it also shows the signed-out case. */
const devRoutes: RouteObject[] = [
  { path: '__dev/crash', lazy: () => import('../errors/DevCrashPage').then((m) => ({ Component: m.DevCrashPage })) },
];

export const routes: RouteObject[] = [
  {
    errorElement: <AppErrorBoundary />,
    children: [
      { path: 'login', element: <LoginPage /> },
      { path: 'auth/callback', element: <AuthCallbackPage /> },
      { path: 'auth/logged-out', element: <LoggedOutPage /> },
      // Development only: read statically so Vite drops the route and its chunk from production builds.
      ...(import.meta.env.DEV ? devRoutes : []),
      {
        element: (
          <RequireAuth>
            <AppShell />
          </RequireAuth>
        ),
        children: [
          {
            errorElement: <AppErrorBoundary />,
            children: [
              { index: true, element: <HomePage /> },
              ...appModules.map((module) => ({ path: module.name, children: withPermissionGuards(module.routes) })),
              { path: '*', element: <NotFoundPage /> },
            ],
          },
        ],
      },
    ],
  },
];

export function createAppRouter() {
  const router = createBrowserRouter(routes);
  // Browser error reports carry the route pattern of the page (/sales/customers/:id), not only its path.
  setClientErrorRoute(() => routePattern(router.state.matches.map((match) => match.route.path)));
  return router;
}
