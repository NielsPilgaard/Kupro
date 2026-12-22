import { da } from './da';
import { en, type Copy } from './en';

export type Locale = 'en' | 'da';
export type Page = 'home' | 'features' | 'pricing' | 'beta' | 'news' | 'privacy' | 'terms' | 'dpa' | 'subprocessors' | 'cookies' | 'switchJira' | 'switchAzureDevOps' | 'switchLinear' | 'switchTrello' | 'switchGithub' | 'switchMonday' | 'switchYoutrack' | 'forAi' | 'forStandups' | 'forNoTyping' | 'forCapacity' | 'forEu';

/** The persona pages (task 080): one landing page per kind of customer. */
export const personas = ['ai', 'standups', 'noTyping', 'capacity', 'eu'] as const;
export type Persona = (typeof personas)[number];
export const personaPage: Record<Persona, Page> = { ai: 'forAi', standups: 'forStandups', noTyping: 'forNoTyping', capacity: 'forCapacity', eu: 'forEu' };

const copy: Record<Locale, Copy> = { en, da };

/** Path of each page per language. Danish slugs are Danish words; the English site has no prefix (ADR-017). */
const paths: Record<Locale, Record<Page, string>> = {
  en: {
    home: '/',
    features: '/features',
    pricing: '/pricing',
    beta: '/beta',
    news: '/news',
    privacy: '/privacy',
    terms: '/terms',
    dpa: '/dpa',
    subprocessors: '/subprocessors',
    cookies: '/cookies',
    switchJira: '/switch/jira',
    switchAzureDevOps: '/switch/azure-devops',
    switchLinear: '/switch/linear',
    switchTrello: '/switch/trello',
    switchGithub: '/switch/github',
    switchMonday: '/switch/monday',
    switchYoutrack: '/switch/youtrack',
    forAi: '/for/ai-developers',
    forStandups: '/for/standups',
    forNoTyping: '/for/no-typing',
    forCapacity: '/for/capacity',
    forEu: '/for/eu',
  },
  da: {
    home: '/da',
    features: '/da/funktioner',
    pricing: '/da/priser',
    beta: '/da/beta',
    news: '/da/nyheder',
    privacy: '/da/privatliv',
    terms: '/da/vilkaar',
    dpa: '/da/databehandleraftale',
    subprocessors: '/da/underdatabehandlere',
    cookies: '/da/cookies',
    switchJira: '/da/skift/jira',
    switchAzureDevOps: '/da/skift/azure-devops',
    switchLinear: '/da/skift/linear',
    switchTrello: '/da/skift/trello',
    switchGithub: '/da/skift/github',
    switchMonday: '/da/skift/monday',
    switchYoutrack: '/da/skift/youtrack',
    forAi: '/da/til/ai-udviklere',
    forStandups: '/da/til/standups',
    forNoTyping: '/da/til/uden-at-skrive',
    forCapacity: '/da/til/kapacitet',
    forEu: '/da/til/eu',
  },
};

export const pages = Object.keys(paths.en) as Page[];
export const t = (locale: Locale): Copy => copy[locale];
export const path = (locale: Locale, page: Page): string => paths[locale][page];
export const other = (locale: Locale): Locale => (locale === 'en' ? 'da' : 'en');

/** Where "Sign in" and "Start a free trial" go: the app (app.<domain> in production). */
/**
 * Hosted Kupro launches without payment (ADR-013): the site shows the trial and "get in touch". The paid plans' copy
 * stays in place; set this to true when they open.
 */
export const pricesPublic = false;

/**
 * Hosted Kupro opens as a free private beta (ADR-013 "Private beta", task 040): every "Start a free trial" becomes
 * "Join the private beta" and points at the beta page's waitlist. The trial's copy stays for task 041; set this to
 * false when trials open.
 */
export const privateBeta = true;

export const appUrl: string = import.meta.env.PUBLIC_APP_URL ?? 'http://localhost:5180';
