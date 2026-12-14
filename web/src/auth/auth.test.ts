import { ErrorResponse, type User } from 'oidc-client-ts';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { completeSignIn, signIn, userManager } from './auth';

const invite = '/beta/invite?token=abc';
const redirected = vi.spyOn(userManager, 'signinRedirect').mockResolvedValue();
const callback = vi.spyOn(userManager, 'signinRedirectCallback');
const settled = () => new Promise((r) => setTimeout(r, 0));

describe('sign-in', () => {
  afterEach(() => void vi.clearAllMocks());

  it('asks for an existing session first on a beta invite, and signs in normally anywhere else', async () => {
    void signIn(invite);
    void signIn('/w/acme');
    await settled();
    expect(redirected.mock.calls.map(([a]) => a?.prompt)).toEqual(['none', undefined]);
  });

  it('opens registration when an invited person has no session', async () => {
    callback.mockRejectedValue(new ErrorResponse({ error: 'login_required', userState: { returnTo: invite } }));
    void completeSignIn();
    await settled();
    expect(redirected).toHaveBeenCalledWith(expect.objectContaining({ prompt: 'create', state: { returnTo: invite } }));
  });

  it('returns a signed-in person to their invite without registering', async () => {
    callback.mockResolvedValue({ state: { returnTo: invite } } as User);
    expect(await completeSignIn()).toBe(invite);
    expect(redirected).not.toHaveBeenCalled();
  });

  it('keeps any other sign-in error an error', async () => {
    callback.mockRejectedValue(new ErrorResponse({ error: 'access_denied', userState: { returnTo: invite } }));
    await expect(completeSignIn()).rejects.toThrow();
    expect(redirected).not.toHaveBeenCalled();
  });
});
