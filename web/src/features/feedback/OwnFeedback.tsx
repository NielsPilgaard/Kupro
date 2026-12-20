import { useQuery } from '@tanstack/react-query';
import { useRouter } from '@tanstack/react-router';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { getOwnFeedbackOptions } from '../../api/gen/@tanstack/react-query.gen';
import { getAccessToken } from '../../auth/auth';
import { loadWidget, withoutNames } from './widget';

const appVersion = (import.meta.env.VITE_APP_VERSION as string | undefined)?.slice(0, 12);

/** Kupro's own feedback button (task 047 §5), where the operator has set one up. The session is the reporter. */
export function OwnFeedback() {
  const { i18n } = useTranslation();
  const router = useRouter();
  // Asked once a visit: a new answer would replace the widget, and with it a report being written.
  const { data } = useQuery({ ...getOwnFeedbackOptions(), staleTime: Infinity, refetchOnWindowFocus: false, refetchOnReconnect: false });
  const button = data?.button;
  const locale = i18n.language;

  useEffect(() => {
    // `none` means a site opens the widget from a button of its own, and Kupro has no other.
    if (!button || button.trigger === 'none') return;
    let widget: { destroy(): void } | undefined;
    let left = false;
    loadWidget().then(
      ({ createFeedback }) => {
        if (left) return;
        widget = createFeedback({
          endpoint: '/api/v1/me/feedback',
          locale,
          position: button.position === 'bottomLeft' ? 'bottom-left' : 'bottom-right',
          buttonText: button.buttonText ?? undefined,
          accent: button.accent ?? undefined,
          context: () => ({ appVersion }),
          routePattern: () => router.state.matches.at(-1)?.fullPath ?? '',
          requestPattern: withoutNames,
          headers: async (): Promise<Record<string, string>> => {
            const token = await getAccessToken();
            return token ? { Authorization: `Bearer ${token}` } : {};
          },
        });
      },
      (error: unknown) => console.warn('The feedback button did not load.', error),
    );
    return () => {
      left = true;
      widget?.destroy();
    };
  }, [button, locale, router]);
  return null;
}
