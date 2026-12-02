import { useQuery } from '@tanstack/react-query';
import { getAccessToken } from './auth';

/** Keycloak's realm role for Kupro's own staff (task 040). */
export const operatorRole = 'kupro-operator';

/** Realm roles in an access token's `realm_access`. Only for showing staff links: the API checks the token itself. */
export function realmRoles(accessToken: string | undefined): string[] {
  const payload = accessToken?.split('.')[1];
  if (!payload) return [];
  try {
    const json = JSON.parse(atob(payload.replace(/-/g, '+').replace(/_/g, '/'))) as { realm_access?: { roles?: unknown } };
    const roles = json.realm_access?.roles;
    return Array.isArray(roles) ? roles.filter((r): r is string => typeof r === 'string') : [];
  } catch {
    return [];
  }
}

/** Whether the signed-in person is an operator, for the link to `/operator`. */
export function useIsOperator() {
  const { data } = useQuery({
    queryKey: ['auth', 'operator'],
    queryFn: async () => realmRoles(await getAccessToken()).includes(operatorRole),
    staleTime: Infinity,
  });
  return data === true;
}
