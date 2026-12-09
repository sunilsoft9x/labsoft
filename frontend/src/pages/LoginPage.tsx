import { FormEvent, useCallback, useEffect, useRef, useState } from 'react';
import { Navigate, useLocation, useNavigate } from 'react-router-dom';
import { ApiError } from '../api/types';
import { useAuth } from '../auth/AuthContext';
import { getDefaultRoute } from '../auth/permissions';

declare global {
  interface Window {
    google?: {
      accounts?: {
        id?: {
          initialize: (options: {
            client_id: string;
            hd?: string;
            callback: (response: { credential?: string }) => void;
          }) => void;
          renderButton: (
            parent: HTMLElement,
            options: {
              theme?: 'outline' | 'filled_blue' | 'filled_black';
              size?: 'large' | 'medium' | 'small';
              width?: number;
              text?: 'signin_with' | 'signup_with' | 'continue_with' | 'signin';
            },
          ) => void;
        };
      };
    };
  }
}

const GSI_SCRIPT_SRC = 'https://accounts.google.com/gsi/client';
const DEV_SEEDED_ACCOUNTS = [
  { email: 'admin@chitkara.edu.in', label: 'SuperAdmin' },
  { email: 'seed.department-head@chitkara.edu.in', label: 'Department Head' },
  { email: 'seed.incharge@chitkara.edu.in', label: 'Lab Incharge' },
  { email: 'seed.instructor@chitkara.edu.in', label: 'Lab Instructor' },
  { email: 'seed.attendant@chitkara.edu.in', label: 'Lab Attendant' },
  { email: 'seed.student1@chitkara.edu.in', label: 'Student' },
];

export function LoginPage() {
  const { me, isLoading, activeLab, signIn } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const buttonContainerRef = useRef<HTMLDivElement | null>(null);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [devEmail, setDevEmail] = useState('admin@chitkara.edu.in');

  const googleClientId = (import.meta.env.VITE_GOOGLE_CLIENT_ID as string | undefined)?.trim();
  const devIdpUrl = import.meta.env.DEV
    ? (import.meta.env.VITE_DEV_AUTH_STUB_URL as string | undefined)?.trim()
    : undefined;

  const fromPath = (location.state as { from?: string } | null)?.from;

  const completeSignIn = useCallback(
    async (idToken: string) => {
      setErrorMessage(null);
      setSubmitting(true);
      try {
        const loggedInMe = await signIn(idToken);
        const firstLab = loggedInMe.labs[0] ?? null;
        const target =
          fromPath && fromPath !== '/login' ? fromPath : getDefaultRoute(loggedInMe, firstLab);
        navigate(target, { replace: true });
      } catch (error) {
        if (error instanceof ApiError) {
          setErrorMessage(error.message);
        } else if (error instanceof Error) {
          setErrorMessage(error.message);
        } else {
          setErrorMessage('Sign-in failed. Please try again.');
        }
      } finally {
        setSubmitting(false);
      }
    },
    [fromPath, navigate, signIn],
  );

  useEffect(() => {
    if (!googleClientId || !buttonContainerRef.current) {
      return;
    }

    let cancelled = false;
    const renderGoogleButton = () => {
      if (cancelled || !buttonContainerRef.current || !window.google?.accounts?.id) {
        return;
      }
      buttonContainerRef.current.innerHTML = '';
      window.google.accounts.id.initialize({
        client_id: googleClientId,
        hd: 'chitkara.edu.in',
        callback: (response) => {
          if (response.credential) {
            void completeSignIn(response.credential);
          } else {
            setErrorMessage('Google did not return an ID token.');
          }
        },
      });
      window.google.accounts.id.renderButton(buttonContainerRef.current, {
        theme: 'outline',
        size: 'large',
        width: 320,
        text: 'signin_with',
      });
    };

    if (window.google?.accounts?.id) {
      renderGoogleButton();
      return () => {
        cancelled = true;
      };
    }

    const existingScript = document.querySelector<HTMLScriptElement>(
      `script[src="${GSI_SCRIPT_SRC}"]`,
    );
    const script = existingScript ?? document.createElement('script');
    const onLoad = () => renderGoogleButton();

    script.addEventListener('load', onLoad);
    if (!existingScript) {
      script.src = GSI_SCRIPT_SRC;
      script.async = true;
      script.defer = true;
      document.head.appendChild(script);
    }

    return () => {
      cancelled = true;
      script.removeEventListener('load', onLoad);
    };
  }, [completeSignIn, googleClientId]);

  if (!isLoading && me) {
    return <Navigate to={getDefaultRoute(me, activeLab)} replace />;
  }

  const handleDevStubSubmit = async (event: FormEvent) => {
    event.preventDefault();
    if (!devIdpUrl) {
      return;
    }
    setErrorMessage(null);
    setSubmitting(true);
    try {
      const response = await fetch(`${devIdpUrl.replace(/\/$/, '')}/token`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: devEmail.trim() }),
      });
      if (!response.ok) {
        throw new Error(`Dev IdP returned ${response.status}`);
      }
      const data = (await response.json()) as { idToken: string };
      await completeSignIn(data.idToken);
    } catch (error) {
      setErrorMessage(error instanceof Error ? error.message : 'Dev IdP sign-in failed.');
      setSubmitting(false);
    }
  };

  return (
    <main className="min-h-screen bg-slate-50 text-slate-900 flex items-center justify-center p-6">
      <section className="max-w-md w-full rounded-2xl bg-white p-8 shadow-sm border border-slate-200 space-y-6">
        <div className="space-y-1.5">
          <div className="inline-flex items-center gap-2 rounded-full bg-indigo-50 px-3 py-1 text-xs font-medium text-indigo-700">
            Chitkara University
          </div>
          <h1 className="text-2xl font-semibold tracking-tight text-slate-900">Sign in to LabSoft</h1>
          <p className="text-sm text-slate-600">
            Use your <span className="font-medium">@chitkara.edu.in</span> Google Workspace account.
            Sessions are stored securely in an HttpOnly cookie.
          </p>
        </div>

        {errorMessage && (
          <div
            role="alert"
            className="rounded-lg border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800"
          >
            {errorMessage}
          </div>
        )}

        <div className="space-y-3">
          {googleClientId ? (
            <div
              ref={buttonContainerRef}
              data-testid="google-signin-button"
              className="min-h-[44px] flex items-center justify-center"
            />
          ) : (
            <div className="rounded-lg border border-slate-200 bg-slate-50 px-4 py-3 text-xs text-slate-600">
              Google Sign-In button requires <code>VITE_GOOGLE_CLIENT_ID</code>.
            </div>
          )}
          {submitting && (
            <p className="text-xs text-center text-slate-500">Verifying credentials...</p>
          )}
        </div>

        {devIdpUrl && (
          <form
            onSubmit={handleDevStubSubmit}
            className="border-t border-slate-200 pt-5 space-y-3"
          >
            <div className="text-xs font-semibold uppercase tracking-wider text-amber-700">
              Development Test IdP
            </div>
            <label className="block text-sm">
              <span className="text-slate-700 font-medium">Account email</span>
              <input
                type="email"
                required
                value={devEmail}
                onChange={(e) => setDevEmail(e.target.value)}
                className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
            </label>
            <div className="flex flex-wrap gap-1.5">
              {DEV_SEEDED_ACCOUNTS.map((account) => (
                <button
                  key={account.email}
                  type="button"
                  onClick={() => setDevEmail(account.email)}
                  className="rounded border border-slate-200 bg-slate-50 px-2 py-1 text-xs text-slate-700 hover:bg-slate-100 cursor-pointer"
                >
                  {account.label}
                </button>
              ))}
            </div>
            <button
              type="submit"
              disabled={submitting}
              className="w-full rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
            >
              Sign in with Dev IdP
            </button>
          </form>
        )}
      </section>
    </main>
  );
}
