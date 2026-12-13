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
});
