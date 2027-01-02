import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Link, useSearch } from '@tanstack/react-router';
import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { claimBetaInviteMutation, getBetaStatusQueryKey } from '../../api/gen/@tanstack/react-query.gen';
import { Wordmark } from '../../components/Wordmark';
import { Centered, CreateWorkspaceForm, SignedInAs } from '../workspace/WorkspacePages';

/**
 * `/beta/invite?token=…`: the link in a beta invite (task 040). Signed in (or just signed up), the invite becomes this
 * account's, whatever email it was sent to; then the account can create its workspace right here.
 */
export function BetaInvitePage() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { token } = useSearch({ strict: false }) as { token?: string };
  const claim = useMutation({
    ...claimBetaInviteMutation(),
    onSuccess: (status) => qc.setQueryData(getBetaStatusQueryKey(), status),
  });
  // Once per page load: StrictMode runs effects twice, and the claim is not worth two requests.
  const sent = useRef(false);
  useEffect(() => {
    if (sent.current || !token) return;
    sent.current = true;
    claim.mutate({ body: { token } });
  }, [claim, token]);

  const invalid = !token || claim.isError;
  return (
    <Centered>
      <Wordmark />
      {invalid ? (
        <>
          <h1 className="font-display text-2xl font-bold">{t('beta.inviteInvalidTitle')}</h1>
          <p className="text-mute">{t('beta.inviteInvalid')}</p>
          <SignedInAs />
          <Link to="/" className="self-start text-acc-ink underline">
            {t('beta.toKupro')}
          </Link>
        </>
      ) : claim.isSuccess && claim.data.canCreateWorkspace ? (
        <>
          <h1 className="font-display text-2xl font-bold">{t('beta.inviteReady')}</h1>
          <p className="text-mute">{t('beta.inviteReadyLede')}</p>
          <CreateWorkspaceForm />
          <SignedInAs />
        </>
      ) : claim.isSuccess ? (
        <>
          <h1 className="font-display text-2xl font-bold">{t('beta.inviteUsedTitle')}</h1>
          <p className="text-mute">{t('beta.inviteUsed')}</p>
          <Link to="/" className="self-start text-acc-ink underline">
            {t('beta.toKupro')}
          </Link>
        </>
      ) : (
        <p className="text-mute" role="status">
          {t('beta.inviteOpening')}
        </p>
      )}
    </Centered>
  );
}
