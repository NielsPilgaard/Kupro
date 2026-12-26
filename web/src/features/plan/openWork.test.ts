import { describe, expect, it } from 'vitest';
import { flagPlace, milestoneLabels, openDueSearch } from './openWork';

const open = 'state:backlog,todo,inProgress,inReview';

describe('openDueSearch', () => {
  it('searches the milestone’s own project, whatever the plan shows', () => {
    expect(openDueSearch({ date: '2027-01-31', projectKey: 'ATL' }, ['ATL', 'BOR'])).toBe(`due:<=2027-01-31 project:ATL ${open}`);
  });

  it('searches the shown projects for a workspace milestone, and every project when the plan shows all', () => {
    expect(openDueSearch({ date: '2027-01-31', projectKey: null }, ['ATL', 'BOR'])).toBe(`due:<=2027-01-31 project:ATL,BOR ${open}`);
    expect(openDueSearch({ date: '2027-01-31', projectKey: null })).toBe(`due:<=2027-01-31 ${open}`);
  });
});

describe('flagPlace', () => {
  const text = '1 task overdue'; // about 140 px

  it('goes after the card, before it when the horizon ends, and nowhere when the card leaves no room', () => {
    expect(flagPlace(100, 200, 1000, text)).toEqual({ left: 206 });
    expect(flagPlace(700, 900, 1000, text)).toEqual({ right: 306 });
    expect(flagPlace(0, 1000, 1000, text)).toBeNull();
    expect(flagPlace(20, 60, 72, text)).toBeNull();
  });

  it('leaves a longer flag more room', () => {
    expect(flagPlace(500, 840, 1000, text)).toEqual({ left: 846 });
    expect(flagPlace(500, 840, 1000, `${text} and then some`)).toEqual({ right: 506 });
  });

  it('stays inside the horizon for a card that starts or ends outside it', () => {
    expect(flagPlace(-300, -50, 1000, text)).toEqual({ left: 6 });
    expect(flagPlace(1200, 1400, 1000, text)).toEqual({ right: 6 });
  });
});

describe('milestoneLabels', () => {
  const label = (x: number, name = 'Workshop') => ({ x, name, count: '14 open' }); // about 137 px

  it('keeps labels with room between them on one line', () => {
    expect(milestoneLabels([])).toEqual({ at: [], lanes: 0 });
    expect(milestoneLabels([label(0), label(200), label(400)])).toMatchObject({ at: [{ lane: 0 }, { lane: 0 }, { lane: 0 }], lanes: 1 });
  });

  it('stacks labels that would collide, and goes back up when there is room again', () => {
    expect(milestoneLabels([label(0), label(50), label(150)]).at.map((l) => l.lane)).toEqual([0, 1, 0]);
  });

  it('shortens a name before it takes a fourth line', () => {
    const { at, lanes } = milestoneLabels([label(0, 'Fiscal year end'), label(20), label(40), label(125)]);
    expect(at.map((l) => l.lane)).toEqual([0, 1, 2, 0]);
    expect(at[0]!.maxWidth).toBe(117);
    expect(lanes).toBe(3);
  });

  it('never overlaps, whatever the dates', () => {
    const xs = [0, 5, 10, 15, 20, 90, 95, 300, 310];
    const { at } = milestoneLabels(xs.map((x) => label(x, 'A rather long milestone name')));
    at.forEach((a, i) => {
      const next = at.findIndex((b, j) => j > i && b.lane === a.lane);
      if (next !== -1) expect(a.maxWidth).toBeLessThan(xs[next]! - xs[i]!);
    });
  });
});
