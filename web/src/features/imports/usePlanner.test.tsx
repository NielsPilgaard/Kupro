import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { getImportRun, planImport, setImportMapping } from '../../api/gen/sdk.gen';
import { usePlanner } from './usePlanner';

vi.mock('../../api/gen/sdk.gen', () => ({ getImportRun: vi.fn(), planImport: vi.fn(), setImportMapping: vi.fn() }));

describe('usePlanner', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.mocked(setImportMapping).mockResolvedValue({ data: {} } as never);
    vi.mocked(planImport).mockResolvedValue({ data: { id: 'run' } } as never);
    vi.mocked(getImportRun).mockResolvedValue({ data: { run: { state: 'succeeded' }, plan: {} } } as never);
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.clearAllMocks();
  });

  it('shows the dry run as it is polled and lets it go once it is done (task 061 B5)', async () => {
    const running = { state: 'running', counts: { read: 40, readFinished: false } };
    vi.mocked(getImportRun)
      .mockResolvedValueOnce({ data: { run: running } } as never)
      .mockResolvedValueOnce({ data: { run: { state: 'succeeded' }, plan: {} } } as never);
    const { result } = renderHook(() => usePlanner('acme', 'i1'));
    act(() => result.current.request({}, 0));
    await act(() => vi.advanceTimersByTimeAsync(10));
    expect(result.current.run).toEqual(running);
    await act(() => vi.runAllTimersAsync());
    expect(result.current.run).toBeUndefined();
    expect(result.current.current).toBe(true);
  });

  it('saves a step change without a new plan, and the plan stays current', async () => {
    const { result } = renderHook(() => usePlanner('acme', 'i1'));
    act(() => result.current.request({}, 0));
    await act(() => vi.runAllTimersAsync());
    expect(result.current.current).toBe(true);

    act(() => result.current.save({ setup: { step: 'people' } }));
    await act(() => vi.runAllTimersAsync());
    expect(vi.mocked(setImportMapping).mock.lastCall?.[0].body).toEqual({ setup: { step: 'people' } });
    expect(planImport).toHaveBeenCalledTimes(1);
    expect(result.current.current).toBe(true);
  });

  it('still plans an edit when a step change follows it before it is sent', async () => {
    const { result } = renderHook(() => usePlanner('acme', 'i1'));
    act(() => {
      result.current.request({ hoursPerPoint: 6 });
      result.current.save({ hoursPerPoint: 6, setup: { step: 'review' } });
    });
    await act(() => vi.runAllTimersAsync());
    expect(setImportMapping).toHaveBeenCalledTimes(1);
    expect(planImport).toHaveBeenCalledTimes(1);
    expect(result.current.current).toBe(true);
  });

  it('saves an edit still waiting when the owner leaves', async () => {
    const { result, unmount } = renderHook(() => usePlanner('acme', 'i1'));
    act(() => result.current.request({ hoursPerPoint: 6 }));
    unmount();
    await vi.runAllTimersAsync();
    expect(vi.mocked(setImportMapping).mock.lastCall?.[0].body).toEqual({ hoursPerPoint: 6 });
    expect(planImport).not.toHaveBeenCalled();
  });

  it('keeps the newest edit when the wizard reopens before the last one has saved', async () => {
    const answers: (() => void)[] = [];
    vi.mocked(setImportMapping).mockImplementation((() => new Promise<void>((r) => answers.push(r))) as never);
    const sent = () => vi.mocked(setImportMapping).mock.calls.map((c) => c[0].body?.hoursPerPoint);

    const first = renderHook(() => usePlanner('acme', 'i1'));
    act(() => first.result.current.request({ hoursPerPoint: 1 }, 0));
    await act(() => vi.runAllTimersAsync());
    act(() => first.result.current.request({ hoursPerPoint: 2 }));
    first.unmount();
    const second = renderHook(() => usePlanner('acme', 'i1'));
    act(() => second.result.current.request({ hoursPerPoint: 3 }, 0));
    await act(() => vi.runAllTimersAsync());
    expect(sent()).toEqual([1]);

    for (let i = 0; i < 3; i++) {
      answers[i]!();
      await act(() => vi.runAllTimersAsync());
    }
    expect(sent()).toEqual([1, 2, 3]);
  });

  it('reports a mapping as saved only when the server took it', async () => {
    const onSaved = vi.fn();
    vi.mocked(setImportMapping).mockRejectedValueOnce(new Error('offline'));
    const { result } = renderHook(() => usePlanner('acme', 'i1', onSaved));
    act(() => result.current.request({ hoursPerPoint: 8 }, 0));
    await act(() => vi.runAllTimersAsync());
    expect(onSaved).not.toHaveBeenCalled();

    act(() => result.current.request(null, 0));
    await act(() => vi.runAllTimersAsync());
    expect(onSaved).toHaveBeenCalledExactlyOnceWith({ hoursPerPoint: 8 });
  });

  it('does not take an older save for a newer edit with the same values', async () => {
    const answers: { ok: () => void; fail: (e: Error) => void }[] = [];
    vi.mocked(setImportMapping).mockImplementation((() => new Promise<void>((ok, fail) => answers.push({ ok, fail }))) as never);
    const onSaved = vi.fn();

    const first = renderHook(() => usePlanner('acme', 'i1', onSaved));
    act(() => first.result.current.request({ hoursPerPoint: 6 }, 0));
    await act(() => vi.runAllTimersAsync());
    act(() => first.result.current.request({ hoursPerPoint: 8 }));
    first.unmount();
    const second = renderHook(() => usePlanner('acme', 'i1', onSaved));
    act(() => second.result.current.request({ hoursPerPoint: 6 }));
    second.unmount();

    answers[0]!.ok();
    await vi.runAllTimersAsync();
    answers[1]!.ok();
    await vi.runAllTimersAsync();
    answers[2]!.fail(new Error('offline'));
    await vi.runAllTimersAsync();
    expect(setImportMapping).toHaveBeenCalledTimes(3);
    expect(onSaved).not.toHaveBeenCalled();
  });
});
