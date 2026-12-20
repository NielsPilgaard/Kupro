import { useQuery } from '@tanstack/react-query';
import { Outlet } from '@tanstack/react-router';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { getMeOptions } from '../api/gen/@tanstack/react-query.gen';
import { OwnFeedback } from '../features/feedback/OwnFeedback';

/** Every signed-in page: the profile's language wins over the browser's (ADR-011), also outside a workspace. */
export function AuthedLayout() {
  const { i18n } = useTranslation();
  const { data: me } = useQuery(getMeOptions());
  useEffect(() => {
    if (me && me.locale !== i18n.language) void i18n.changeLanguage(me.locale);
  }, [me, i18n]);
  return (
    <>
      <Outlet />
      <OwnFeedback />
    </>
  );
}
