import { describe, expect, it } from 'vitest';
import { flagPlace, openDueSearch } from './openWork';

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
  const text = '2 tasks due by Workshop still open'; // about 290 px

  it('goes after the card, before it when the horizon ends, and over it when it fills the horizon', () => {
    expect(flagPlace(100, 200, 1000, text)).toEqual({ left: 206 });
    expect(flagPlace(700, 900, 1000, text)).toEqual({ right: 306 });
    expect(flagPlace(0, 1000, 1000, text)).toEqual({ right: 6 });
  });

  it('leaves a longer flag more room', () => {
    expect(flagPlace(500, 650, 1000, text)).toEqual({ left: 656 });
    expect(flagPlace(500, 650, 1000, `${text} · some tasks undated`)).toEqual({ right: 506 });
  });

  it('stays inside the horizon for a card that starts or ends outside it', () => {
    expect(flagPlace(-300, -50, 1000, text)).toEqual({ left: 6 });
    expect(flagPlace(1200, 1400, 1000, text)).toEqual({ right: 6 });
  });
});
