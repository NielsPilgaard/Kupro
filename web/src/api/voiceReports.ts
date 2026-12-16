import { createVoiceReport, getMyVoiceReportAudio, getOperatorVoiceReportAudio } from "./gen/sdk.gen";
import type { VoiceInterpretation, VoiceReportReading, VoiceReportTrigger } from "./gen/types.gen";
import { VoiceError } from "./voice";

/** The consent text people say yes to (docs/voice-report-consent.md). Raise it with the text, never edit a live one. */
export const CONSENT_TEXT_VERSION = 1;

/**
 * One utterance that can still be reported (task 059 D2): kept in browser memory only, while its offer can be made, and
 * sent only after a yes.
 */
export interface Utterance {
  /** The recording as sent to be read; null for typed text. */
  audio: Blob | null;
  /** What Kupro heard, or what was typed. */
  text: string;
  reading: VoiceInterpretation | null;
  latencyMs: number | null;
  /** The workspace it was said in: a report goes there, under that workspace's switch, wherever the person is now. */
  workspace: string;
}

export interface ReportContext {
  /** The spoken language, and the language the consent text was shown in. */
  language: "en" | "da";
  /** The page as a route pattern, such as `/w/$workspace/issues`; never ids. */
  route: string | null;
  button: string;
}

/** What Kupro understood, without the workspace's content (D9): no titles, names, values or before. */
export function reportReading(reading: VoiceInterpretation): VoiceReportReading {
  return {
    kind: reading.kind,
    reason: reading.reason,
    view: reading.navigate?.view ?? null,
    extractor: reading.extractor,
    operations:
      reading.kind === "operations"
        ? reading.operations.slice(0, 20).map((op) => ({
            operation: op.operation,
            issue: op.issue?.key ?? null,
            confidence: op.confidence,
            held: op.held.slice(0, 4),
          }))
        : null,
  };
}

export async function toBase64(blob: Blob): Promise<string> {
  const bytes = new Uint8Array(await blob.arrayBuffer());
  let binary = "";
  // In pieces: spreading a whole recording into one call overflows the stack.
  for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(binary);
}

/** Browser and system, by name and major version only. */
export function browserAndOs(ua: string) {
  const version = (re: RegExp) => re.exec(ua)?.[1];
  const edge = version(/Edg\/(\d+)/);
  const firefox = version(/Firefox\/(\d+)/);
  const chrome = version(/Chrome\/(\d+)/);
  const safari = version(/Version\/(\d+)[\d.]* .*Safari/);
  const browser = edge ? `Edge ${edge}` : firefox ? `Firefox ${firefox}` : chrome ? `Chrome ${chrome}` : safari ? `Safari ${safari}` : null;
  const os = /Android/.test(ua)
    ? "Android"
    : /iPhone|iPad/.test(ua)
      ? "iOS"
      : /Windows/.test(ua)
        ? "Windows"
        : /Mac OS X/.test(ua)
          ? "macOS"
          : /Linux/.test(ua)
            ? "Linux"
            : null;
  return { browser, os };
}

const appVersion = (import.meta.env.VITE_APP_VERSION as string | undefined)?.slice(0, 12) || null;

/** Sends one report, after the person pressed Send. Who comes from the session; the workspace is the utterance's. */
export async function sendVoiceReport(trigger: VoiceReportTrigger, utterance: Utterance, note: string, context: ReportContext) {
  const { browser, os } = browserAndOs(navigator.userAgent);
  const { data, error } = await createVoiceReport({
    path: { workspace: utterance.workspace },
    body: {
      trigger,
      consentTextVersion: CONSENT_TEXT_VERSION,
      consentTextLanguage: context.language,
      language: context.language,
      transcript: utterance.text || null,
      audio: utterance.audio ? await toBase64(utterance.audio) : null,
      reading: utterance.reading ? reportReading(utterance.reading) : null,
      note: note.trim() || null,
      route: context.route,
      button: context.button,
      browser,
      os,
      appVersion,
      latencyMs: utterance.latencyMs,
    },
  });
  if (!data) {
    const problem = error as { code?: string; detail?: string } | null;
    throw new VoiceError(problem?.code ?? "failed", problem?.detail ?? "");
  }
  return data;
}

/** A report's recording, the person's own or (logged) an operator's. */
export async function loadReportAudio(id: string, operator: boolean): Promise<Blob> {
  const options = { path: { id }, parseAs: "blob" as const, throwOnError: true as const };
  const { data } = operator ? await getOperatorVoiceReportAudio(options) : await getMyVoiceReportAudio(options);
  return data as unknown as Blob;
}
