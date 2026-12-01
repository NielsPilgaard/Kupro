import { describe, expect, it } from 'vitest';
import { realmRoles } from './roles';

const token = (payload: object) => `h.${btoa(JSON.stringify(payload)).replace(/=+$/, '').replace(/\+/g, '-').replace(/\//g, '_')}.s`;

describe('realmRoles', () => {
  it('reads the roles from realm_access', () => {
    expect(realmRoles(token({ realm_access: { roles: ['kupro-operator', 'offline_access'] } }))).toEqual(['kupro-operator', 'offline_access']);
  });

  it('is empty for no token, no roles or a broken token', () => {
    expect(realmRoles(undefined)).toEqual([]);
    expect(realmRoles(token({ sub: 'x' }))).toEqual([]);
    expect(realmRoles('not-a-jwt')).toEqual([]);
    expect(realmRoles('a.%%%.c')).toEqual([]);
  });
});
