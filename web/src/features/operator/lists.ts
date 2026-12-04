import { useQueryClient } from '@tanstack/react-query';

/** Paged with nextCursor, 50 rows at a time. */
export const paging = {
  initialPageParam: '0',
  getNextPageParam: (last: { nextCursor?: string | null }) => last.nextCursor ?? undefined,
};

/** Refetches every operator list after a change, and the AI usage report, which counts grants. */
export function useRefresh() {
  const qc = useQueryClient();
  return () =>
    void qc.invalidateQueries({
      predicate: (q) => {
        const id = typeof q.queryKey[0] === 'object' ? String((q.queryKey[0] as { _id?: string })._id) : '';
        return id.startsWith('listOperator') || id === 'getOperatorAiUsage';
      },
    });
}
