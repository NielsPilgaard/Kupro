import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { getWorkspaceOptions, getWorkspaceQueryKey, updateWorkspaceMutation } from '../../api/gen/@tanstack/react-query.gen';
import { useToast } from '../../components/Toasts';

/**
 * Workspace settings → AI (task 059 D4): whether people here may send failed voice commands to Kupro. Owners switch it;
 * everyone sees it. Nothing shows on a server that takes no reports.
 */
export function VoiceReportsSwitch({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const toast = useToast();
  const path = { workspace };
  const { data: info } = useQuery(getWorkspaceOptions({ path }));
  const update = useMutation({
    ...updateWorkspaceMutation(),
    onSuccess: (_d, vars) =>
      toast.info(t(vars.body.voiceReports === 'allowed' ? 'voiceReport.setting.turnedOn' : 'voiceReport.setting.turnedOff', { name: info?.name })),
    onError: () => toast.error(t('voiceReport.setting.failed')),
    onSettled: () => qc.invalidateQueries({ queryKey: getWorkspaceQueryKey({ path }) }),
  });
  if (!info || info.voiceReports == null || info.role === 'guest') return null;
  const owner = info.role === 'owner';
  const on = (update.isPending ? update.variables?.body.voiceReports : info.voiceReports) === 'allowed';

  return (
    <section className="flex flex-col gap-2 rounded-r2 border border-line bg-panel p-4" data-testid="voice-reports-setting">
      <h2 className="text-lg font-semibold">{t('voiceReport.setting.title')}</h2>
      <label className="flex items-start gap-3">
        <input
          type="checkbox"
          className="mt-1 size-[18px] shrink-0"
          checked={on}
          disabled={!owner || update.isPending}
          onChange={(e) => update.mutate({ path, body: { voiceReports: e.target.checked ? 'allowed' : 'off' } })}
        />
        <span className="flex flex-col gap-0.5">
          <span className="font-semibold">{t('voiceReport.setting.label')}</span>
          <span className="text-sm text-mute">{t('voiceReport.setting.hint')}</span>
        </span>
      </label>
      {!owner && <p className="text-sm text-mute">{t('voiceReport.setting.ownersOnly')}</p>}
    </section>
  );
}
