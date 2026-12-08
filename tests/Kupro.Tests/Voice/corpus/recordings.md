# Voice recordings for task 048

71 short commands for the owner to record, in Danish and English (task 048, manual step). Once they are transcribed,
each line becomes a corpus case with real speech, and the audio files give the eval's audio mode something to measure.

## How to record

- Use one audio file per line, named by its id (`da-01.m4a`, `en-07.wav`). Any common format works.
- Record with the microphone you would use with Kupro: the laptop's or a headset's. Record five or so lines somewhere
  noisy, such as a kitchen or an open office.
- Say each line the way you would say it to the app, at your normal pace. If you would naturally say it differently,
  say your own version and note it next to the id. Your phrasing is worth more than the script.
- Say issue keys however comes naturally: "kup tre", "K-U-P 3" and "kup-3" are all fine.
- Save the files in `notes/voice-recordings/`. `notes/` is gitignored, and audio never enters the repo. Then ask an
  agent to "transcribe the 048 recordings".

## The workspace you are talking to

The eval's fixture workspace uses exactly these names. They are made up, not real people.

- **Projects**: KUP (Kupro) and KCM (Kundeportal, imported from Jira).
- **People**: Søren Kjærgaard, Mette Ærtebjerg, Anne-Marie Holm, Anna Lund and Anna Bech. "Me" is the person speaking.
- **Sprints**: Sprint 49 is the current sprint, Sprint 50 is the next one.
- **Issues**:

| Key | Title |
|---|---|
| KUP-3 | Login fejler i Safari |
| KUP-7 | Eksport af issues til CSV |
| KUP-12 | Mørk tilstand i mobilappen |
| KUP-15 | Onboarding-guide for nye brugere |
| KUP-21 | Fakturaen viser forkert moms |
| KUP-24 | Push notifications for due dates |
| KUP-30 | Redesign af login-siden |
| KUP-31 | Fiks det ordentligt |
| KUP-33 | Slow search on large projects |
| KCM-1 | Migrér kundedata fra Jira (epic) |
| KCM-4 | Customer portal times out on upload |
| KCM-9 | Opdater privatlivspolitikken |

Unless the Screen column says otherwise, the person is on KUP's issue list with no issue open. In the Expected column,
`→` is the change Kupro should propose, `go` is a navigation, and `none` means nothing happens.

## Danish

| Id | Say | Screen | Expected |
|---|---|---|---|
| da-01 | Markér KCM-1 som færdig. | | KCM-1 → done |
| da-02 | KUP-3 er færdig. | | KUP-3 → done |
| da-03 | Jeg er færdig med KUP-7. | | KUP-7 → done |
| da-04 | Luk KUP-21. | | KUP-21 → done |
| da-05 | Sæt KUP-12 i gang. | | KUP-12 → in progress |
| da-06 | Jeg går i gang med onboarding-guiden nu. | | KUP-15 → in progress |
| da-07 | Flyt KUP-24 til review. | | KUP-24 → in review |
| da-08 | Den her er klar. | KUP-30 open | KUP-30 → in review |
| da-09 | Genåbn KUP-3, den fejler stadig. | | KUP-3 → todo |
| da-10 | Annullér KCM-9. | | KCM-9 → canceled (held: destructive) |
| da-11 | Øh, kan du lige sætte KUP-33 til done? | | KUP-33 → done |
| da-12 | Giv KUP-21 til Søren. | | KUP-21 → assignee Søren |
| da-13 | Tildel login-fejlen til mig. | | KUP-3 → assignee me |
| da-14 | Anne-Marie tager KCM-4. | | KCM-4 → assignee Anne-Marie |
| da-15 | Sæt Anna på KUP-12. | | none: two people are called Anna, so it must not guess |
| da-16 | Fjern Mette fra KUP-15. | | KUP-15 → no assignee |
| da-17 | Flyt KUP-33 til næste sprint. | | KUP-33 → Sprint 50 |
| da-18 | Smid den mørke tilstand ud af sprintet. | | KUP-12 → no sprint, backlog |
| da-19 | KUP-7 tager cirka tre timer. | | KUP-7 → estimate 3 h |
| da-20 | Estimér KUP-30 til en halv dag. | | KUP-30 → estimate ½ day |
| da-21 | Skriv på KUP-3: virker fint i Chrome, det er kun Safari. | | KUP-3 → comment "virker fint i Chrome, det er kun Safari" |
| da-22 | Opret en opgave: eksport til Excel virker ikke med danske tegn. | | KUP → new issue "Eksport til Excel virker ikke med danske tegn" |
| da-23 | Ny fejl i kundeportalen: upload-knappen forsvinder på mobil. | | KCM → new issue "Upload-knappen forsvinder på mobil" |
| da-24 | Flyt KUP-12 til næste sprint og giv den til Søren. | | KUP-12 → Sprint 50; KUP-12 → assignee Søren |
| da-25 | Luk KUP-3 og skriv at det var en cache-fejl. | | KUP-3 → done; KUP-3 → comment "det var en cache-fejl" |
| da-26 | Vis mig boardet. | | go: KUP board |
| da-27 | Åbn KCM-1. | | go: KCM-1 |
| da-28 | Hvad har jeg af opgaver? | | go: my issues |
| da-29 | Vis Sørens opgaver på boardet. | | go: KUP board, assignee Søren |
| da-30 | Vis næste sprint. | | go: KUP sprints, Sprint 50 |
| da-31 | Kup tolv er færdig. | | KUP-12 → done |
| da-32 | Sæt K C M fire i gang. | | KCM-4 → in progress |
| da-33 | Er KUP-3 færdig? | | none, or go: KUP-3 (a question changes nothing) |
| da-34 | KUP-21 er ikke færdig endnu. | | none (negation) |
| da-35 | Hvad skal vi have til frokost? | | none |
| da-36 | Send en mail til kunden om forsinkelsen. | | none (Kupro can't do it) |
| da-37 | Naviger til AI-indstillinger. | | go: AI settings |
| da-38 | Navigér til importér projekt. | | go: new import (Whisper heard "Importerer projekt": match that too) |
| da-39 | Ændre titlen på "Fiks det ordentligt" til "Fiks det ordentligt 2 - Electric Boogaloo". | | KUP-31 → title "Fiks det ordentligt 2 - Electric Boogaloo" |
| da-40 | Lad os lave et nyt sprint for 2027. | | KUP → new sprint "Sprint 51", from 2027-01-04, usual length (held) |
| da-41 | Hvordan importerer jeg et projekt? | | go: new import (a how-to question opens the page) |

## English

| Id | Say | Screen | Expected |
|---|---|---|---|
| en-01 | Mark KUP-33 as done. | | KUP-33 → done |
| en-02 | I'm done with the Safari bug. | | KUP-3 → done |
| en-03 | Close KCM-4. | | KCM-4 → done |
| en-04 | KUP-24 is ready for review. | | KUP-24 → in review |
| en-05 | Start working on KUP-15. | | KUP-15 → in progress |
| en-06 | Move this one to in progress. | KUP-21 open | KUP-21 → in progress |
| en-07 | Reopen KUP-7. | | KUP-7 → todo |
| en-08 | Drop KUP-30, we're not doing it. | | KUP-30 → canceled (held: destructive) |
| en-09 | Assign KUP-12 to Anne-Marie. | | KUP-12 → assignee Anne-Marie |
| en-10 | Give the CSV export to me. | | KUP-7 → assignee me |
| en-11 | Unassign KCM-9. | | KCM-9 → no assignee |
| en-12 | Put KUP-21 in the next sprint. | | KUP-21 → Sprint 50 |
| en-13 | Add KCM-4 to the current sprint. | | KCM-4 → Sprint 49 |
| en-14 | KUP-33 is about two days of work. | | KUP-33 → estimate 2 days |
| en-15 | Estimate this at five hours. | KUP-24 open | KUP-24 → estimate 5 h |
| en-16 | Comment on KUP-12: the toggle should follow the system setting. | | KUP-12 → comment "the toggle should follow the system setting" |
| en-17 | New bug: dates show in the wrong time zone on the plan. | | KUP → new issue "Dates show in the wrong time zone on the plan" |
| en-18 | Move KUP-24 to review and assign it to Søren. | | KUP-24 → in review; KUP-24 → assignee Søren |
| en-19 | Open the board for the customer portal. | | go: KCM board |
| en-20 | Show me my issues. | | go: my issues |
| en-21 | Go to sprints. | | go: KUP sprints |
| en-22 | Um, so, KUP-3, yeah, that's resolved. | | KUP-3 → done |
| en-23 | Should we close KUP-21? | | none (a question changes nothing) |
| en-24 | Don't close KCM-1 yet. | | none (negation) |
| en-25 | What's the weather like tomorrow? | | none |
| en-26 | Open the AI settings. | | go: AI settings |
| en-27 | I want to import a project from Jira. | | go: new import |
| en-28 | Rename KUP-33 to "Search is slow in big workspaces". | | KUP-33 → title "Search is slow in big workspaces" |
| en-29 | Create a new sprint starting next Monday. | | KUP → new sprint "Sprint 51", from next Monday, usual length (held) |
| en-30 | How do I add someone to the workspace? | | go: members |
