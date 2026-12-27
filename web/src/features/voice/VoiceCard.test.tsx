import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { VoiceInterpretation, VoiceOperation } from '../../api/gen/types.gen';
import i18n from '../../i18n';
import { VoiceCard, type CardState } from './VoiceCard';

const sprint: VoiceOperation = {
  issue: { key: 'KUP-12', title: 'Login fails on Safari', type: 'task', state: 'todo' },
  candidates: [],
  operation: 'sprint',
  value: 's2',
  valueDisplay: 'Sprint 25',
  before: 's1',
  beforeDisplay: 'Sprint 24',
  snippet: null,
  confidence: 0.96,
  needsIssue: false,
  held: [],
  update: { sprint: 's2' },
  undo: { sprint: 's1' },
  create: null,
};

const vague: VoiceOperation = {
  ...sprint,
  issue: null,
  operation: 'state',
  value: 'done',
  valueDisplay: 'done',
  before: null,
  beforeDisplay: null,
  confidence: 0.5,
  needsIssue: true,
  held: ['lowConfidence', 'ambiguous'],
  candidates: [
    { key: 'KUP-12', title: 'Login fails on Safari', type: 'task', state: 'todo' },
    { key: 'KUP-57', title: 'Login page copy is outdated', type: 'task', state: 'backlog' },
  ],
  update: { state: 'done' },
  undo: null,
};

const reading = (operations: VoiceOperation[], extra: Partial<VoiceInterpretation> = {}): CardState => ({
  kind: 'reading',
  reading: { kind: 'operations', text: 'move KUP-12 to next sprint', operations, navigate: null, reason: null, extractor: 'model', budgetSpent: false, suggestion: null, examples: [], ...extra },
});

function show(state: CardState, variant: 'card' | 'sheet' = 'card') {
  const handlers = { onApply: vi.fn(), onType: vi.fn(), onTidy: vi.fn(), onClose: vi.fn() };
  render(<VoiceCard state={state} variant={variant} {...handlers} />);
  return handlers;
}

describe('VoiceCard', () => {
  beforeEach(() => void i18n.changeLanguage('en'));
  afterEach(cleanup);

  it('shows the diff and applies with Enter, since Apply has focus', () => {
    const { onApply } = show(reading([sprint]));

    expect(screen.getByText('Sprint 24')).toHaveClass('line-through');
    expect(screen.getByText('Sprint 25')).toBeInTheDocument();
    const apply = screen.getByRole('button', { name: 'Apply 1 change' });
    expect(apply).toHaveFocus();
    fireEvent.click(apply);
    expect(onApply).toHaveBeenCalledWith([{ op: sprint, key: 'KUP-12' }]);
  });

  it('says why a change waits, and an unclear issue needs one picked before it applies', () => {
    const { onApply } = show(reading([vague], { text: 'the login bug is done' }));

    expect(screen.getByText('Not sure I heard right')).toBeInTheDocument();
    expect(screen.getByText('Which issue?')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Apply 0 changes' })).toBeDisabled();
    fireEvent.click(screen.getByRole('radio', { name: /KUP-57/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Apply 1 change' }));
    expect(onApply).toHaveBeenCalledWith([{ op: vague, key: 'KUP-57' }]);
  });

  it('a new sprint shows its name and dates and says it asks first', () => {
    const newSprint: VoiceOperation = {
      ...sprint,
      issue: null,
      operation: 'createSprint',
      value: 'Sprint 51',
      valueDisplay: 'Sprint 51',
      before: null,
      beforeDisplay: null,
      held: ['createSprint'],
      update: null,
      undo: null,
      createSprint: { project: 'KUP', name: 'Sprint 51', startDate: '2099-01-05', endDate: '2099-01-18' },
    };
    const { onApply } = show(reading([newSprint], { text: 'create a new sprint for 2099' }));

    expect(screen.getByText('New sprint')).toBeInTheDocument();
    expect(screen.getByText('Sprint 51')).toBeInTheDocument();
    expect(screen.getByText(/Jan 5.*Jan 18 2099/)).toBeInTheDocument();
    expect(screen.getByText('New sprints always ask first')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Apply 1 change' }));
    expect(onApply).toHaveBeenCalledWith([{ op: newSprint, key: undefined }]);
  });

  it('a new sprint across new year shows both years', () => {
    const newSprint: VoiceOperation = {
      ...sprint,
      issue: null,
      operation: 'createSprint',
      value: 'Sprint 51',
      valueDisplay: 'Sprint 51',
      before: null,
      beforeDisplay: null,
      held: ['createSprint'],
      update: null,
      undo: null,
      createSprint: { project: 'KUP', name: 'Sprint 51', startDate: '2098-12-29', endDate: '2099-01-11' },
    };
    show(reading([newSprint]));

    expect(screen.getByText(/Dec 29 2098.*Jan 11 2099/)).toBeInTheDocument();
  });

  it('a change can be left out', () => {
    const comment: VoiceOperation = { ...sprint, operation: 'comment', value: 'Shipped behind a flag', update: null, undo: null };
    const { onApply } = show(reading([sprint, comment]));

    fireEvent.click(screen.getByRole('checkbox', { name: /Sprint KUP-12/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Apply 1 change' }));
    expect(onApply).toHaveBeenCalledWith([{ op: comment, key: 'KUP-12' }]);
  });

  it('shows the old title and lets the new one be edited before it applies', () => {
    const rename: VoiceOperation = {
      ...sprint, operation: 'title', value: 'Login fails on safari 17', valueDisplay: 'Login fails on safari 17',
      before: 'Login fails on Safari', beforeDisplay: 'Login fails on Safari',
      update: { title: 'Login fails on safari 17' }, undo: { title: 'Login fails on Safari' },
    };
    const { onApply } = show(reading([rename]));

    expect(screen.getByText('Login fails on Safari')).toHaveClass('line-through');
    const title = screen.getByRole('textbox', { name: 'New title' });
    fireEvent.change(title, { target: { value: ' ' } });
    expect(screen.getByRole('button', { name: 'Apply 0 changes' })).toBeDisabled();
    fireEvent.change(title, { target: { value: 'Login fails on Safari' } });
    expect(screen.getByRole('button', { name: 'Apply 0 changes' })).toBeDisabled();
    fireEvent.change(title, { target: { value: 'Login fails on Safari 17 ' } });
    fireEvent.keyDown(title, { key: 'Enter', isComposing: true });
    fireEvent.keyDown(title, { key: 'Enter', keyCode: 229 });
    expect(onApply).not.toHaveBeenCalled();
    fireEvent.keyDown(title, { key: 'Enter' });
    expect(onApply).toHaveBeenCalledWith([{
      op: { ...rename, value: 'Login fails on Safari 17', valueDisplay: 'Login fails on Safari 17', update: { title: 'Login fails on Safari 17' } },
      key: 'KUP-12',
    }]);
  });

  it('turns on auto mode from the card', () => {
    const onAutoApply = vi.fn();
    render(<VoiceCard state={reading([sprint])} variant="card" onApply={vi.fn()} onType={vi.fn()} onTidy={vi.fn()} onClose={vi.fn()} autoApply={false} onAutoApply={onAutoApply} />);

    fireEvent.click(screen.getByRole('checkbox', { name: 'From now on, apply sure changes without asking' }));
    expect(onAutoApply).toHaveBeenCalledWith(true);
  });

  it('Escape closes it', () => {
    const { onClose } = show(reading([sprint]));
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    expect(onClose).toHaveBeenCalled();
  });

  it('at the daily limit, it says the microphone is back tomorrow, not next month', () => {
    show({ kind: 'blocked', code: 'ai_daily_limit' }, 'sheet');

    expect(screen.getByRole('alert')).toHaveTextContent('AI limit for today is reached');
    expect(screen.getByRole('alert')).toHaveTextContent('works again tomorrow');
    expect(screen.getByRole('textbox', { name: 'Or type it' })).toBeInTheDocument();
  });

  it('a command read at the daily limit says only clear commands work until tomorrow', () => {
    show(reading([sprint], { extractor: 'keyword', budgetSpent: true, dailyLimit: true }));

    expect(screen.getByText(/only clear commands work until tomorrow/)).toBeInTheDocument();
    expect(screen.queryByText(/This month/)).not.toBeInTheDocument();
  });

  it('over budget, it says so and typing still works', () => {
    const { onType } = show({ kind: 'blocked', code: 'ai_budget_spent' }, 'sheet');

    expect(screen.getByRole('alert')).toHaveTextContent('This month’s AI hours are used up');
    // The microphone is off, so the field for typing has focus: no tabbing through the page to reach it.
    expect(screen.getByRole('textbox', { name: 'Or type it' })).toHaveFocus();
    fireEvent.change(screen.getByRole('textbox', { name: 'Or type it' }), { target: { value: 'open KUP-12' } });
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(onType).toHaveBeenCalledWith('open KUP-12');
  });

  it('a rejected key says the microphone is off until it is replaced', () => {
    show({ kind: 'blocked', code: 'ai_connection_rejected' });
    expect(screen.getByRole('alert')).toHaveTextContent('rejected the workspace’s key');
  });

  it('nothing understood offers what it came close to, and examples that follow it, in Danish too', async () => {
    await i18n.changeLanguage('da');
    const { onType } = show(
      reading([], {
        kind: 'none',
        reason: 'notUnderstood',
        text: 'markér den som fædig',
        suggestion: 'markér KCM-1 som færdig',
        examples: ['markér KCM-1 som færdig', 'åbn KCM-1'],
      }),
    );

    expect(screen.getByText('Prøv "markér KCM-1 som færdig" eller "åbn KCM-1".')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Mente du "markér KCM-1 som færdig"?' }));
    expect(onType).toHaveBeenCalledWith('markér KCM-1 som færdig');
  });

  it('an API from before suggestions still shows the reason and the field to type in', () => {
    const old: Partial<VoiceInterpretation> = { kind: 'none', text: 'hmm', operations: [], navigate: null, reason: 'notUnderstood', extractor: 'model', budgetSpent: false };
    show({ kind: 'reading', reading: old as VoiceInterpretation });

    expect(screen.getByText('I didn’t catch a change or a place to go.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Or type it' })).toBeInTheDocument();
  });

  it('nothing understood and nothing close: no suggestion, one example', () => {
    show(reading([], { kind: 'none', reason: 'notUnderstood', text: 'hmm', examples: ['show my issues'] }));

    expect(screen.getByText('Try “show my issues”.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Did you mean/ })).toBeNull();
    // Close keeps focus, so Enter never runs a suggestion that changes something.
    expect(screen.getByRole('button', { name: 'Close' })).toHaveFocus();
  });

  it('tidy-up is a suggestion: the person accepts or keeps their words', () => {
    const { onTidy } = show({ kind: 'tidy', said: 'we shud go', tidied: 'We should go.' });

    expect(screen.getByTestId('tidy-diff')).toHaveTextContent('weWe shudshould gogo.');
    expect(screen.getByRole('button', { name: 'Use tidied text' })).toHaveFocus();
    fireEvent.click(screen.getByRole('button', { name: 'Keep as said' }));
    expect(onTidy).toHaveBeenCalledWith(false);
  });
});

describe('VoiceCard: sending a failed command (task 059, prototype 01)', () => {
  const wav = new Blob(['RIFF'], { type: 'audio/wav' });
  const notUnderstood = (audio: Blob | null): CardState => {
    const r: VoiceInterpretation = { kind: 'none', text: 'but print labels in the next spring', operations: [], navigate: null, reason: 'notUnderstood', extractor: 'model', budgetSpent: false, suggestion: null, examples: [] };
    return { kind: 'reading', reading: r, utterance: { audio, text: r.text, reading: r, latencyMs: 900, workspace: 'acme' } };
  };
  function offer(state: CardState) {
    const onReport = vi.fn(() => Promise.resolve(true));
    render(<VoiceCard state={state} variant="card" onApply={vi.fn()} onType={vi.fn()} onTidy={vi.fn()} onClose={vi.fn()} onReport={onReport} />);
    return onReport;
  }

  beforeEach(() => {
    void i18n.changeLanguage('en');
    URL.createObjectURL = vi.fn(() => 'blob:recording');
    URL.revokeObjectURL = vi.fn();
  });
  afterEach(cleanup);

  it('a quiet link opens the question in place, with the recording and the whole consent text', () => {
    offer(notUnderstood(wav));
    fireEvent.click(screen.getByRole('button', { name: 'Send this recording to Kupro' }));
    expect(screen.getByRole('heading', { name: 'Send this recording to Kupro?' })).toHaveFocus();
    expect(screen.getByLabelText('The recording')).toBeInTheDocument();
    expect(screen.getByText(/never to train AI models/)).toBeInTheDocument();
    expect(screen.getByText('Don’t send it if other people can be heard.')).toBeInTheDocument();
    // Typing the command again stays in reach.
    expect(screen.getByLabelText('Or type it')).toBeInTheDocument();
  });

  it('Don’t send sends nothing and folds the question back into the link', () => {
    const onReport = offer(notUnderstood(wav));
    fireEvent.click(screen.getByRole('button', { name: 'Send this recording to Kupro' }));
    fireEvent.click(screen.getByRole('button', { name: 'Don’t send' }));
    expect(onReport).not.toHaveBeenCalled();
    expect(screen.queryByRole('heading', { name: 'Send this recording to Kupro?' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Send this recording to Kupro' })).toHaveFocus();
  });

  it('Send passes the note, the command and what went wrong', () => {
    const state = notUnderstood(wav);
    const onReport = offer(state);
    fireEvent.click(screen.getByRole('button', { name: 'Send this recording to Kupro' }));
    fireEvent.change(screen.getByLabelText(/What did you mean/), { target: { value: 'Put Print labels in the next sprint' } });
    // The typing field has a Send of its own: this one is in the question.
    fireEvent.click(within(screen.getByTestId('voice-report-consent')).getByRole('button', { name: 'Send' }));
    expect(onReport).toHaveBeenCalledWith('notUnderstood', (state as { utterance: unknown }).utterance, 'Put Print labels in the next sprint');
  });

  it('typed text gets the text-only question, without a player', () => {
    offer(notUnderstood(null));
    fireEvent.click(screen.getByRole('button', { name: 'Send this text to Kupro' }));
    expect(screen.getByRole('heading', { name: 'Send this text to Kupro?' })).toBeInTheDocument();
    expect(screen.queryByLabelText('The recording')).toBeNull();
    expect(screen.getByText(/what you typed/)).toBeInTheDocument();
    expect(screen.queryByText('Don’t send it if other people can be heard.')).toBeNull();
  });

  it('a wrong reading is offered as “That’s not what I said”', () => {
    const r = (reading([sprint]) as { reading: VoiceInterpretation }).reading;
    const onReport = offer({ kind: 'reading', reading: r, utterance: { audio: wav, text: r.text, reading: r, latencyMs: 800, workspace: 'acme' } });
    fireEvent.click(screen.getByRole('button', { name: 'That’s not what I said' }));
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(onReport).toHaveBeenCalledWith('wrongReading', expect.anything(), '');
  });

  it('offers nothing without a yes to ask for: no setting, no recording, or a press too short', () => {
    show(notUnderstood(wav));
    expect(screen.queryByRole('button', { name: 'Send this recording to Kupro' })).toBeNull();
    cleanup();
    const r: VoiceInterpretation = { kind: 'none', text: '', operations: [], navigate: null, reason: 'nothingHeard', extractor: 'keyword', budgetSpent: false, suggestion: null, examples: [] };
    offer({ kind: 'reading', reading: r, utterance: { audio: null, text: '', reading: r, latencyMs: null, workspace: 'acme' } });
    expect(screen.queryByTestId('voice-report-offer')).toBeNull();
  });

  it('from the undo toast, the question is open at once', () => {
    const onReport = offer({ kind: 'report', utterance: { audio: wav, text: 'set KUP-12 to done', reading: null, latencyMs: 700, workspace: 'acme' } });
    expect(screen.getByRole('heading', { name: 'Send this recording to Kupro?' })).toHaveFocus();
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(onReport).toHaveBeenCalledWith('undone', expect.anything(), '');
  });
});
