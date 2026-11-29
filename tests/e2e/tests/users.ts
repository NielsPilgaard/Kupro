// One Keycloak user per worker (ADR-023): e2e-1 … e2e-8 from the realm's kupro-users-1.json. KUPRO_USER signs every
// worker in as that one user instead (the README screenshots). No Playwright imports: the config reads this file.
export const single = !!process.env.KUPRO_USER;
export const users = single ? 1 : 8;
export const userFile = (n: number) => `.auth/user-${n}.json`;
export const credentials = (n: number) =>
  single
    ? { email: process.env.KUPRO_USER!, password: process.env.KUPRO_PASSWORD ?? '' }
    : { email: `e2e-${n}@kupro.local`, password: process.env.KUPRO_E2E_PASSWORD ?? 'e2e' };
