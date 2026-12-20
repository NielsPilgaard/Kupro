import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Mic } from 'lucide-react';
import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { getMeOptions, getMeQueryKey, getWorkspaceOptions, updateMeMutation } from '../../api/gen/@tanstack/react-query.gen';
import type { VoiceButton } from '../../api/gen/types.gen';
import { useToast } from '../../components/Toasts';
import { Button } from '../../components/ui';

/**
 * Task 037, prototype 02: one full-screen question the first time a person opens a workspace, "Do you want to talk to
 * Kupro?". Yes gives them the thumb button, no keeps the top bar mic, skip changes nothing; it never comes back. Every
 * answer is the profile setting of task 036. Agent tokens never see it.
 */
export function FirstRun({ workspace }: { workspace: string }) {
  const { data: me } = useQuery(getMeOptions());
  if (!me || me.onboarded || me.agent) return null;
  return <Question workspace={workspace} name={me.displayName} />;
}

function Question({ workspace, name }: { workspace: string; name: string }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const toast = useToast();
  const { data: info } = useQuery(getWorkspaceOptions({ path: { workspace } }));
  const [choice, setChoice] = useState<VoiceButton | null>(null);
  const ref = useRef<HTMLDivElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const save = useMutation({
    ...updateMeMutation(),
    onSuccess: (profile, vars) => {
      qc.setQueryData(getMeQueryKey(), profile);
      const answer = vars.body.voiceButton ?? 'skip';
      toast.info(t(`onboarding.firstRun.done.${answer}`));
    },
    onError: () => toast.error(t('onboarding.firstRun.failed')),
  });

  useEffect(() => heading.current?.focus(), []);

  // A modal: the app's single-key shortcuts don't reach the page behind it, and Tab stays inside.
  const onKeyDown = (e: KeyboardEvent) => {
    e.stopPropagation();
    if (e.key !== 'Tab') return;
    const all = [...(ref.current?.querySelectorAll<HTMLElement>('input, button, a[href]') ?? [])].filter((el) => !el.hasAttribute('disabled'));
    const [first, last] = [all[0], all[all.length - 1]];
    if (e.shiftKey && (document.activeElement === first || document.activeElement === heading.current)) {
      e.preventDefault();
      last?.focus();
    } else if (!e.shiftKey && document.activeElement === last) {
      e.preventDefault();
      first?.focus();
    }
  };

  const options: { value: VoiceButton; title: string; hint: string }[] = [
    { value: 'thumb', title: t('onboarding.firstRun.yes'), hint: t('onboarding.firstRun.yesHint') },
    { value: 'topBar', title: t('onboarding.firstRun.no'), hint: t('onboarding.firstRun.noHint') },
  ];

  return (
    <div
      ref={ref}
      role="dialog"
      aria-modal="true"
      aria-labelledby="first-run-title"
      onKeyDown={onKeyDown}
      className="fixed inset-0 z-50 grid place-items-center overflow-auto bg-bg p-5 text-ink"
    >
      <section className="flex w-full max-w-[560px] flex-col gap-4 lg:max-w-[720px] lg:gap-5">
        <span data-sensitive className="text-sm text-mute lg:text-md">{t('onboarding.firstRun.welcome', { workspace: info?.name ?? '', name })}</span>
        <h2 id="first-run-title" ref={heading} tabIndex={-1} className="font-display text-3xl leading-tight font-bold outline-none lg:text-4xl">
          {t('onboarding.firstRun.title')}
        </h2>
        <p className="text-md text-mute lg:text-lg">{t('onboarding.firstRun.lede')}</p>
        <div role="radiogroup" aria-labelledby="first-run-title" className="grid gap-2.5 sm:grid-cols-2 lg:gap-4">
          {options.map((o) => (
            <label
              key={o.value}
              className="relative flex cursor-pointer flex-col gap-2 rounded-r2 border border-line bg-panel p-3 lg:gap-3 lg:p-4 has-checked:border-acc has-checked:bg-sel has-focus-visible:outline-2 has-focus-visible:outline-acc"
            >
              <input
                type="radio"
                name="first-run-voice"
                value={o.value}
                checked={choice === o.value}
                onChange={() => setChoice(o.value)}
                className="absolute inset-0 size-full cursor-pointer opacity-0"
              />
              <Preview style={o.value} />
              <b className="text-base lg:text-lg">{o.title}</b>
              <span className="text-sm text-mute lg:text-md">{o.hint}</span>
            </label>
          ))}
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Button
            variant="primary"
            disabled={!choice || save.isPending}
            onClick={() => choice && save.mutate({ body: { voiceButton: choice, onboarded: true } })}
          >
            {t('onboarding.firstRun.continue')}
          </Button>
          <Button variant="ghost" disabled={save.isPending} onClick={() => save.mutate({ body: { onboarded: true } })}>
            {t('onboarding.firstRun.skip')}
          </Button>
          <span className="text-sm text-mute">{t('onboarding.firstRun.later')}</span>
        </div>
      </section>
    </div>
  );
}

/** A small drawing of where the talk button sits in each style. */
function Preview({ style }: { style: VoiceButton }) {
  return (
    <div aria-hidden="true" className="relative h-[58px] overflow-hidden lg:h-[96px] rounded-r1 border border-line bg-bg">
      <div className="flex h-3.5 items-center justify-end border-b border-line px-1.5">
        {style === 'topBar' && <Mic size={9} strokeWidth={2} className="text-acc-ink" />}
      </div>
      <div className="mx-2 mt-1.5 h-1 rounded-sm bg-line" />
      <div className="mx-2 mt-1.5 h-1 w-3/5 rounded-sm bg-line" />
      {style === 'thumb' && <div className="absolute right-1.5 bottom-1.5 size-5 rounded-full bg-acc lg:right-2.5 lg:bottom-2.5 lg:size-8" />}
    </div>
  );
}
