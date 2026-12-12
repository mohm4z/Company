import { screen, within } from '@testing-library/react';
import { ApiError, ErrorCodes, NetworkError } from '@shared/api/problemDetails';
import { i18n } from '@shared/i18n/config';
import { problemBody } from '@test/fixtures/problems';
import { renderWithProviders } from '@test/render';
import { ErrorAlert } from '.';

const title = 'The customer could not be saved.';
const unexpected = ErrorCodes.Platform.Unexpected;
const outage = ErrorCodes.Sales.Customer.TaxNumber.VerificationUnavailable;
const taken = ErrorCodes.Sales.Customer.Email.Taken;
/** A code a newer backend could answer: a number this build's catalog does not have. */
const newerCode = taken.replace(/\d{4}$/, '9999');

const apiError = (status: number, details: { code: string; field?: string }[], extra = {}) =>
  new ApiError(status, problemBody(status, details, extra), null);

describe('ErrorAlert (the shared failure presenter)', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it('shows the title, the catalog message of the code, and the code itself left to right', () => {
    renderWithProviders(<ErrorAlert error={apiError(409, [{ code: taken, field: 'Email' }])} title={title} />);

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent(title);
    expect(within(alert).getByText('Another customer already uses this email.')).toBeInTheDocument();
    expect(within(alert).getByText('Error code:')).toBeInTheDocument();
    expect(within(alert).getByText(taken)).toHaveAttribute('dir', 'ltr');
    // A 4xx is the user's to fix: no reference for support.
    expect(alert).not.toHaveTextContent('Reference number');
  });

  it.each([
    [500, unexpected, 'Something went wrong on our side. Please try again later; if it happens again, give the error reference to support.'],
    [503, outage, 'Tax number verification is unavailable. Nothing was saved; try again later.'],
  ])('adds the error id of a %i for support', (status, code, message) => {
    renderWithProviders(<ErrorAlert error={apiError(status, [{ code }], { errorId: 'K7Q2-9MZX' })} title={title} />);

    const alert = screen.getByRole('alert');
    expect(within(alert).getByText(message)).toBeInTheDocument();
    expect(within(alert).getByText(code)).toBeInTheDocument();
    expect(within(alert).getByText('K7Q2-9MZX')).toHaveAttribute('dir', 'ltr');
    expect(within(alert).getByText('Send this number to support so they can find what went wrong.')).toBeInTheDocument();
    expect(within(alert).getByRole('button', { name: 'Copy the reference number' })).toBeInTheDocument();
  });

  it('speaks Arabic: message, code label and reference', async () => {
    await i18n.changeLanguage('ar');
    renderWithProviders(<ErrorAlert error={apiError(503, [{ code: outage }], { errorId: 'K7Q2-9MZX' })} title="تعذر حفظ العميل." />);

    const alert = screen.getByRole('alert');
    expect(within(alert).getByText('التحقق من الرقم الضريبي غير متاح حاليًا. لم يُحفظ شيء؛ حاول لاحقًا.')).toBeInTheDocument();
    expect(within(alert).getByText('رمز الخطأ:')).toBeInTheDocument();
    expect(within(alert).getByText(outage)).toHaveAttribute('dir', 'ltr');
    expect(within(alert).getByText('رقم المرجع:')).toBeInTheDocument();
    expect(within(alert).getByText('K7Q2-9MZX')).toBeInTheDocument();
  });

  it('shows the English detail for a code this build does not know, and the status message without any', () => {
    const { unmount } = renderWithProviders(
      <ErrorAlert error={apiError(422, [{ code: newerCode }], { detail: 'Refused by a newer rule.' })} title={title} />,
    );
    expect(screen.getByRole('alert')).toHaveTextContent('Refused by a newer rule.');
    expect(screen.getByRole('alert')).toHaveTextContent(newerCode);
    unmount();

    renderWithProviders(<ErrorAlert error={new ApiError(503, { status: 503 }, '4bf92f3577b34da6a3ce929d0e0e4736')} title={title} />);
    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('The service is not available right now. Try again later.');
    expect(alert).not.toHaveTextContent('Error code');
    // A 5xx without an error id still has a reference: its trace id.
    expect(alert).toHaveTextContent('4bf92f3577b34da6a3ce929d0e0e4736');
  });

  it('tells the user to reload after a stale save, with its code', () => {
    renderWithProviders(<ErrorAlert error={apiError(409, [{ code: ErrorCodes.Platform.Concurrency.Conflict }])} title={title} />);

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('Someone else changed this record after you opened it');
    expect(alert).not.toHaveTextContent(title);
    expect(alert).toHaveTextContent(ErrorCodes.Platform.Concurrency.Conflict);
  });

  it('says a network failure is one, and shows only the title for any other error', () => {
    const { unmount } = renderWithProviders(<ErrorAlert error={new NetworkError(new TypeError('Failed to fetch'))} title={title} />);
    expect(screen.getByRole('alert')).toHaveTextContent('Cannot reach the server. Check your connection.');
    unmount();

    renderWithProviders(<ErrorAlert error={new Error('boom')} title={title} />);
    expect(screen.getByRole('alert')).toHaveTextContent(title);
    expect(screen.getByRole('alert').textContent).toBe(title);
  });
});
