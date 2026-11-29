// `playwright merge-reports --config merge.config.ts all-blob-reports` in e2e.yml: the shards' blob reports become
// one HTML report and a job summary.
export default {
  testDir: './tests',
  reporter: [['html', { open: 'never' }], ['./summary-reporter.ts']],
};
