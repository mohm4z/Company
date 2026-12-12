import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { FormProvider, useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { z } from 'zod';
import { ErrorCodes, fieldErrorsFor, isApiError } from '@shared/api/problemDetails';
import { formatDateTime } from '@shared/lib/format';
import { Alert, Button, FormField, Spinner } from '@shared/ui';
import { StatusPage } from '../errors/StatusPage';
import { authApi, type SignInResponse } from './authApi';
import { browserNavigation } from './browserNavigation';
import { useAuth } from './useAuth';
import styles from './LoginPage.module.scss';

const signInSchema = z.object({
  userName: z.string().trim().min(1, 'auth.login.required'),
  password: z.string().min(1, 'auth.login.required'),
});
type SignInValues = z.infer<typeof signInSchema>;

const changePasswordSchema = z
  .object({
    newPassword: z.string().min(1, 'auth.login.required'),
    confirmPassword: z.string().min(1, 'auth.login.required'),
  })
  .refine((values) => values.newPassword === values.confirmPassword, { path: ['confirmPassword'], message: 'auth.changePassword.mismatch' });
type ChangePasswordValues = z.infer<typeof changePasswordSchema>;

/** Only our own origin (Identity's authorization endpoint through the gateway) is a place to continue to. */
function sameOriginUrl(url: string | null | undefined): string | null {
  if (!url) return null;
  try {
    const parsed = new URL(url, window.location.origin);
    return parsed.origin === window.location.origin ? parsed.href : null;
  } catch {
    return null;
  }
}

/**
 * Route /login: Identity's login page (Identity:LoginPageUrl). Identity opens it with `?returnUrl=` (its authorization
 * request); after a good password the browser goes back there and Identity issues the code. A first sign-in with a
 * temporary password asks for a new one first (`PasswordChangeRequired`).
 */
export function LoginPage() {
  const { t } = useTranslation();
  const [params] = useSearchParams();
  const { login } = useAuth();
  const returnUrl = sameOriginUrl(params.get('returnUrl'));
  const [credentials, setCredentials] = useState<SignInValues | null>(null);

  // Opened directly (no sign-in in progress): start one; Identity sends the browser back here with a returnUrl.
  useEffect(() => {
    if (!returnUrl) login('/');
  }, [returnUrl, login]);

  if (!returnUrl) {
    return (
      <StatusPage title={t('auth.redirecting')}>
        <Spinner size="lg" label={t('auth.redirecting')} />
      </StatusPage>
    );
  }

  const continueSignIn = (response: SignInResponse) => browserNavigation.assign(sameOriginUrl(response.returnUrl) ?? returnUrl);

  return (
    <main className={styles.page}>
      <section className={styles.card}>
        {credentials ? (
          <ChangePasswordForm credentials={credentials} returnUrl={returnUrl} onSignedIn={continueSignIn} onBack={() => setCredentials(null)} />
        ) : (
          <SignInForm returnUrl={returnUrl} onSignedIn={continueSignIn} onPasswordChangeRequired={setCredentials} />
        )}
      </section>
    </main>
  );
}

function useErrorMessage() {
  const { t, i18n } = useTranslation();
  return (error: unknown): string => {
    if (isApiError(error)) {
      if (error.status === 429) return t('auth.login.tooManyAttempts');
      if (error.status === 401 && error.codes.includes(ErrorCodes.Identity.Account.LockedOut)) {
        const until = typeof error.problem.lockedUntilUtc === 'string' ? formatDateTime(error.problem.lockedUntilUtc, i18n.language) : '';
        return until ? t('auth.login.lockedOut', { until }) : t('auth.login.lockedOutNoTime');
      }
      if (error.status === 401) return t('auth.login.invalidCredentials');
    }
    return t('auth.login.failed');
  };
}

function SignInForm({
  returnUrl,
  onSignedIn,
  onPasswordChangeRequired,
}: {
  returnUrl: string;
  onSignedIn: (response: SignInResponse) => void;
  onPasswordChangeRequired: (credentials: SignInValues) => void;
}) {
  const { t } = useTranslation();
  // Zod messages are this page's keys; a server message is already in the user's words and is shown as is.
  const translateAuthKey = (message: string) => (message.startsWith('auth.') ? t(message) : message);
  const errorMessage = useErrorMessage();
  const form = useForm<SignInValues>({ resolver: zodResolver(signInSchema), defaultValues: { userName: '', password: '' } });
  const signIn = useMutation({
    mutationFn: (values: SignInValues) => authApi.signIn({ ...values, returnUrl }),
    onSuccess: (response, values) =>
      response.status === 'PasswordChangeRequired' ? onPasswordChangeRequired(values) : onSignedIn(response),
  });

  return (
    <FormProvider {...form}>
      <form className={styles.form} noValidate onSubmit={form.handleSubmit((values) => signIn.mutate(values))}>
        <h1 className={styles.title}>{t('auth.login.title')}</h1>
        <p className={styles.intro}>{t('auth.login.intro')}</p>
        {signIn.isError && <Alert tone="danger">{errorMessage(signIn.error)}</Alert>}
        <FormField<SignInValues> name="userName" label={t('auth.login.userName')} autoComplete="username" required translateError={translateAuthKey} />
        <FormField<SignInValues>
          name="password"
          type="password"
          label={t('auth.login.password')}
          autoComplete="current-password"
          required
          translateError={translateAuthKey}
        />
        <Button type="submit" variant="primary" isLoading={signIn.isPending || signIn.isSuccess}>
          {t('auth.login.submit')}
        </Button>
      </form>
    </FormProvider>
  );
}

function ChangePasswordForm({
  credentials,
  returnUrl,
  onSignedIn,
  onBack,
}: {
  credentials: SignInValues;
  returnUrl: string;
  onSignedIn: (response: SignInResponse) => void;
  onBack: () => void;
}) {
  const { t } = useTranslation();
  // Zod messages are this page's keys; a server message is already in the user's words and is shown as is.
  const translateAuthKey = (message: string) => (message.startsWith('auth.') ? t(message) : message);
  const errorMessage = useErrorMessage();
  const form = useForm<ChangePasswordValues>({
    resolver: zodResolver(changePasswordSchema),
    defaultValues: { newPassword: '', confirmPassword: '' },
  });
  const change = useMutation({
    mutationFn: ({ newPassword }: ChangePasswordValues) =>
      authApi.changePassword({ userName: credentials.userName, currentPassword: credentials.password, newPassword, returnUrl }),
    onSuccess: onSignedIn,
    onError: (error) => {
      // Policy violations come back on the field `NewPassword`, shown in the catalog's words (VAL-IDN-0009…0015).
      const message = fieldErrorsFor(error)?.newPassword;
      if (message) form.setError('newPassword', { type: 'server', message });
    },
  });
  const fieldError = Boolean(fieldErrorsFor(change.error)?.newPassword);

  return (
    <FormProvider {...form}>
      <form className={styles.form} noValidate onSubmit={form.handleSubmit((values) => change.mutate(values))}>
        <h1 className={styles.title}>{t('auth.changePassword.title')}</h1>
        <p className={styles.intro}>{t('auth.changePassword.intro')}</p>
        {change.isError && !fieldError && <Alert tone="danger">{errorMessage(change.error)}</Alert>}
        <FormField<ChangePasswordValues>
          name="newPassword"
          type="password"
          label={t('auth.changePassword.newPassword')}
          hint={t('auth.changePassword.policyHint')}
          autoComplete="new-password"
          required
          translateError={translateAuthKey}
        />
        <FormField<ChangePasswordValues>
          name="confirmPassword"
          type="password"
          label={t('auth.changePassword.confirmPassword')}
          autoComplete="new-password"
          required
          translateError={translateAuthKey}
        />
        <Button type="submit" variant="primary" isLoading={change.isPending || change.isSuccess}>
          {t('auth.changePassword.submit')}
        </Button>
        <Button variant="ghost" onClick={onBack} disabled={change.isPending}>
          {t('auth.changePassword.back')}
        </Button>
      </form>
    </FormProvider>
  );
}
