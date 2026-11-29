import { appendFileSync } from 'node:fs';
import type { FullConfig, FullResult, Reporter, Suite } from '@playwright/test/reporter';

/** Totals, failures and the tests that passed only on retry, in the GitHub job summary (ADR-023 Flakes). */
export default class SummaryReporter implements Reporter {
  private suite?: Suite;

  onBegin(_: FullConfig, suite: Suite) {
    this.suite = suite;
  }

  onEnd(result: FullResult) {
    const tests = this.suite?.allTests() ?? [];
    const by = (outcome: string) => tests.filter((t) => t.outcome() === outcome);
    const name = (t: (typeof tests)[number]) => `- ${t.titlePath().filter(Boolean).slice(1).join(' › ')}`;
    const [passed, failed, flaky] = [by('expected'), by('unexpected'), by('flaky')];
    const minutes = Math.floor(result.duration / 60_000);
    const seconds = Math.round((result.duration % 60_000) / 1000);
    const lines = [
      `### E2E: ${result.status}`,
      `${passed.length} passed, ${failed.length} failed, ${flaky.length} passed only on retry, in ${minutes} min ${seconds} s across the shards.`,
      ...(failed.length ? ['', '**Failed**', ...failed.map(name)] : []),
      ...(flaky.length ? ['', '**Passed only on retry**: fix or tag `@quarantine` within a week.', ...flaky.map(name)] : []),
      '',
    ];
    const out = process.env.GITHUB_STEP_SUMMARY;
    if (out) appendFileSync(out, lines.join('\n'));
    else console.log(lines.join('\n'));
  }
}
