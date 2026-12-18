import { describe, expect, it } from 'vitest';
import type { VoiceInterpretation } from './gen/types.gen';
import { browserAndOs, reportReading, toBase64 } from './voiceReports';

describe('voice reports', () => {
  it('keeps a reading without the workspace’s titles, names and values (task 059 D9)', () => {
    const reading: VoiceInterpretation = {
      kind: 'operations',
      text: 'give the login bug to Mette',
      operations: [
        {
          issue: { key: 'KUP-12', title: 'Login fails on Safari', type: 'task', state: 'todo' },
          candidates: [{ key: 'KUP-57', title: 'Login page copy', type: 'task', state: 'backlog' }],
          operation: 'assignee',
          value: 'u-mette',
          valueDisplay: 'Mette Holm',
          before: 'u-jonas',
          beforeDisplay: 'Jonas Berg',
          snippet: 'to Mette',
          confidence: 0.82,
          needsIssue: false,
          held: ['lowConfidence'],
          update: null,
          undo: null,
          create: null,
        },
      ],
      navigate: null,
      reason: null,
      extractor: 'model',
      budgetSpent: false,
      suggestion: null,
      examples: [],
    };
    const kept = reportReading(reading);
    expect(kept).toEqual({
      kind: 'operations',
      reason: null,
      view: null,
      extractor: 'model',
      operations: [{ operation: 'assignee', issue: 'KUP-12', confidence: 0.82, held: ['lowConfidence'] }],
    });
    expect(JSON.stringify(kept)).not.toMatch(/Mette|Jonas|Login|u-mette/);
  });

  it('names browser and system by major version only', () => {
    expect(browserAndOs('Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:140.0) Gecko/20100101 Firefox/140.0')).toEqual({ browser: 'Firefox 140', os: 'Windows' });
    expect(
      browserAndOs('Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.7390.54 Mobile Safari/537.36'),
    ).toEqual({ browser: 'Chrome 141', os: 'Android' });
    expect(
      browserAndOs('Mozilla/5.0 (iPhone; CPU iPhone OS 18_4 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.4 Mobile/15E148 Safari/604.1'),
    ).toEqual({ browser: 'Safari 18', os: 'iOS' });
  });

  it('encodes a recording as base64, also past one piece', async () => {
    const bytes = new Uint8Array(70_000).map((_, i) => i % 251);
    const encoded = await toBase64(new Blob([bytes]));
    expect(Uint8Array.from(atob(encoded), (c) => c.charCodeAt(0))).toEqual(bytes);
  });
});
