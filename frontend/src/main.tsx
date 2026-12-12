import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from '@app/App';
import { installClientErrorListeners } from '@shared/errors/clientErrors';
import '@shared/styles/global.scss';

// Bootstrap only. The flag is read statically (not via env.ts) so Vite removes the mock code from
// builds where VITE_API_MOCKING is not 'true'.
async function enableMocking() {
  if (import.meta.env.VITE_API_MOCKING !== 'true') return;
  const { startMockWorker } = await import('@test/msw/browser');
  await startMockWorker();
}

// Uncaught errors and unhandled rejections of signed-in users go to Web.Bff (docs/plans/LOGGING-PLAN.md §10 "Browser errors").
installClientErrorListeners();

void enableMocking().then(() => {
  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <App />
    </StrictMode>,
  );
});
