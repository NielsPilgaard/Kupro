// What's new, newest first; shown on /news and /da/nyheder. The weekly changelog workflow
// (.github/workflows/changelog.yml) adds an entry at the top and reads the first `date:` here as "last entry".
// Voice: docs/branding.md. Wrap commands in backticks; they render as code.

export interface ChangelogCopy {
  title: string;
  items: string[];
}

export interface ChangelogEntry {
  /** YYYY-MM-DD, the day the entry was written. */
  date: string;
  en: ChangelogCopy;
  da: ChangelogCopy;
}

export const changelog: ChangelogEntry[] = [
  {
    date: '2026-12-28',
    en: {
      title: 'Delete issues for good, and see what is open for a milestone',
      items: [
        'Delete a typo, duplicate or test issue for good from the issue panel, with `kupro issue delete` or through an agent. Members delete what they created, Owners anything; logged time or a closed sprint blocks it, and a deleted key is never reused.',
        'Each milestone on the plan counts the open work due by it, and the count opens the list. Features with overdue tasks are flagged. Search with `due:<=2027-03-01`, `due:none` or a milestone’s name, and `kupro plan` gives the same numbers.',
        'Imports from Jira, GitHub or a snapshot turn versions with a release date into milestones. You can delete an import that left nothing behind with `kupro import delete` or on the Imports page, and undo an import even after Finish. Azure DevOps items that can’t be read are reported as “Not read” and retried on the next sync.',
        'Owners can have new feedback reports emailed to addresses of their choice, each report or once a day, under the site’s Notifications tab or with `kupro feedback notifications`. Each address confirms first. “Reports go to” can make a new project, and the install steps can be copied as instructions for your coding agent.',
        'The feedback screenshot opens faster on long pages and hides personal details instead of blurring them. Reporters can say whether it is a bug or an idea, and how important it is.',
        'Voice and meetings no longer change an issue for a key that doesn’t exist, “next sprint” means the issue’s own project’s, and an imported issue’s old key works by voice. At the daily AI limit, Kupro says it works again tomorrow. Emails show buttons instead of long links, and the sign-in link is back on phones.',
      ],
    },
    da: {
      title: 'Slet opgaver for altid, og se hvad der er åbent til en milepæl',
      items: [
        'Slet en opgave med en tastefejl, en dublet eller en test for altid fra opgavepanelet, med `kupro issue delete` eller gennem en agent. Medlemmer sletter det, de selv har oprettet, ejere alt. Registreret tid eller et afsluttet sprint forhindrer det, og en slettet nøgle bliver aldrig brugt igen.',
        'Hver milepæl på planen tæller det åbne arbejde, der skal være færdigt til den, og tallet åbner listen. Features med opgaver over tid bliver markeret. Søg med `due:<=2027-03-01`, `due:none` eller en milepæls navn, og `kupro plan` giver de samme tal.',
        'Importer fra Jira, GitHub eller et snapshot gør versioner med en udgivelsesdato til milepæle. Du kan slette en import, der ikke har efterladt noget, med `kupro import delete` eller på siden med importer, og fortryde en import, også efter at du har afsluttet den. Elementer fra Azure DevOps, der ikke kan læses, bliver vist som ikke læst, og næste synkronisering prøver igen.',
        'Ejere kan få nye meldinger sendt til de adresser, de vælger, for hver melding eller én gang om dagen, under sitets fane Notifikationer eller med `kupro feedback notifications`. Hver adresse bekræfter først. "Meldinger går til" kan oprette et nyt projekt, og installationen kan kopieres som instruktioner til din kodeagent.',
        'Skærmbilledet i feedbackknappen åbner hurtigere på lange sider og skjuler personoplysninger i stedet for at sløre dem. Den, der melder, kan sige, om det er en fejl eller en idé, og hvor vigtigt det er.',
        'Stemmestyring og møder ændrer ikke længere en opgave ud fra en nøgle, der ikke findes, "næste sprint" betyder opgavens eget projekts, og en importeret opgaves gamle nøgle virker med stemmen. Rammer du den daglige AI-grænse, siger Kupro, at det virker igen i morgen. Mails viser knapper i stedet for lange links, og log ind-linket er tilbage på telefoner.',
      ],
    },
  },
  {
    date: '2026-12-21',
    en: {
      title: 'A feedback button for your own site',
      items: [
        'Owners can put a feedback button on their own site: add the site under Settings → Feedback and paste one script tag. A report brings a screenshot with field text and sensitive parts blurred, and becomes an issue labelled feedback in the site’s project. `kupro feedback keys` manages the keys.',
        'Turn on status emails, and people who sent feedback hear from you when their report is received, in progress, fixed or closed. They confirm their address first and can stop any time.',
        'Say “Let’s make a new sprint for 2027”, and Kupro proposes the project’s next sprint at its usual length; Undo deletes it. Say “Open AI settings” or “How do I import a project?” to go to that page. `kupro sprint delete` removes a planned, empty sprint.',
        'Voice understands misheard keys such as “kub 12” when one project key sounds like it, and “issue 12” for the project on screen. When it doesn’t understand you, it suggests a command to try, also in `kupro say`.',
        'When a voice command goes wrong, you can send us that one recording, with your yes each time. It is deleted within 30 days, Settings → Voice lists what you sent, and Owners can turn it off under Settings → AI.',
        'Click outside the issue panel to close it, and labels show their full names. You can choose a new project’s key. An import’s People tab lists everyone it brought in, also in `kupro import show`, and Azure DevOps dry runs no longer fail on links without a URL.',
      ],
    },
    da: {
      title: 'En feedbackknap til dit eget site',
      items: [
        'Ejere kan sætte en feedbackknap på deres eget site: tilføj sitet under Indstillinger → Feedback, og indsæt ét script-tag. En rapport kommer med et skærmbillede, hvor tekst i felter og følsomme dele er sløret, og bliver til en opgave med labelen feedback i sitets projekt. `kupro feedback keys` styrer nøglerne.',
        'Slå statusmails til, så hører folk, der har sendt feedback, fra dig, når deres rapport er modtaget, i gang, løst eller lukket. De bekræfter deres adresse først og kan altid stoppe.',
        'Sig "Lad os lave et nyt sprint for 2027", så foreslår Kupro projektets næste sprint med den sædvanlige længde, og Fortryd sletter det igen. Sig "Naviger til AI-indstillinger" eller "Hvordan importerer jeg et projekt?" for at komme til siden. `kupro sprint delete` sletter et planlagt, tomt sprint.',
        'Stemmestyringen forstår nøgler, der er hørt forkert, som "kub 12", når én projektnøgle lyder sådan, og "opgave 12" om projektet på skærmen. Forstår den dig ikke, foreslår den en kommando, du kan prøve, også i `kupro say`.',
        'Går en stemmekommando galt, kan du sende os netop den optagelse, hver gang med dit ja. Den bliver slettet inden for 30 dage, Indstillinger → Tale viser, hvad du har sendt, og ejere kan slå det fra under Indstillinger → AI.',
        'Klik uden for opgavepanelet for at lukke det, og labels viser hele deres navn. Du kan selv vælge nøglen til et nyt projekt. Fanen Personer på en import viser alle, den har bragt med, også i `kupro import show`, og prøvekørsler fra Azure DevOps fejler ikke længere på links uden en URL.',
      ],
    },
  },
  {
    date: '2026-12-14',
    en: {
      title: 'Rename issues by voice, and give a project an hour budget',
      items: [
        'Say “Rename KUP-12 to …” by voice or in a meeting. Kupro shows the new title word for word, and you can edit it before it applies.',
        'Give a project an hour budget, such as 11,000 hours over five years. The plan compares it with the planned hours and an even pace, and Owners also see the logged hours. Set it on the plan, with `kupro budget set` or through an agent.',
        'When you import, an Epic can become a project of its own or be left out, and `kupro import plan` lists the Epics. An unfinished import is saved as you go, so you can continue it on another computer.',
        'Say “New issue” without a title, and the new-issue form opens. A switch on the voice card lets Kupro apply changes it’s sure of without asking, and “Ask first” turns that off again.',
        'Text is larger across the app. The issue panel shows status and fields before activity, and the new-issue dialog shows type, priority, status and assignee with their icons.',
        'A beta invite opens sign-up when you aren’t signed in, and shows which account will accept it.',
      ],
    },
    da: {
      title: 'Omdøb opgaver med stemmen, og giv et projekt et timebudget',
      items: [
        'Sig "Omdøb KUP-12 til …" med stemmen eller på et møde. Kupro viser den nye titel ord for ord, og du kan rette den, før den bliver udført.',
        'Giv et projekt et timebudget, fx 11.000 timer over fem år. Planen sammenligner det med de planlagte timer og et jævnt tempo, og ejere ser også de registrerede timer. Sæt det på planen, med `kupro budget set` eller gennem en agent.',
        'Når du importerer, kan en Epic blive sit eget projekt eller blive udeladt, og `kupro import plan` viser dine Epics. En import, du ikke er færdig med, bliver gemt undervejs, så du kan fortsætte på en anden computer.',
        'Sig "Ny opgave" uden en titel, så åbner formularen til en ny opgave. En knap på stemmekortet lader Kupro udføre ændringer, den er sikker på, uden at spørge, og "Spørg først" slår det fra igen.',
        'Teksten er større i hele appen. Opgavepanelet viser status og felter før aktivitet, og dialogen til en ny opgave viser type, prioritet, status og ansvarlig med deres ikoner.',
        'En betainvitation åbner oprettelsen af en konto, når du ikke er logget ind, og viser, hvilken konto der tager imod den.',
      ],
    },
  },
  {
    date: '2026-12-07',
    en: {
      title: 'Kupro fits your phone',
      items: [
        'On a phone, a tab bar at the bottom takes you to My issues, Projects, Plan, Sprints and More, and the top bar, sprint tabs and milestone form fit the screen.',
        'On a phone, the talk button stays above the dictation sheet while Kupro listens, so you can always turn the microphone off.',
        'Holding Ctrl Space while a page loads no longer leaves the microphone on. When the microphone is off, “Or type it” gets the focus and Kupro says why.',
        'Enter on a focused button or link now clicks it, instead of opening the active issue in the list.',
        'If an email can’t be sent right away, Kupro tries again later instead of dropping it.',
      ],
    },
    da: {
      title: 'Kupro passer til din telefon',
      items: [
        'På telefonen fører en fanebjælke nederst dig til Mine opgaver, Projekter, Plan, Sprints og Mere, og topbjælken, sprintfanerne og formularen til milepæle passer til skærmen.',
        'På telefonen bliver taleknappen over dikteringsarket, mens Kupro lytter, så du altid kan slå mikrofonen fra.',
        'Holder du Ctrl Mellemrum nede, mens en side indlæses, bliver mikrofonen ikke længere stående tændt. Er mikrofonen slået fra, får „Eller skriv det“ fokus, og Kupro fortæller hvorfor.',
        'Enter på en knap eller et link med fokus virker nu som et klik i stedet for at åbne den aktive opgave på listen.',
        'Kan en mail ikke sendes med det samme, prøver Kupro igen senere i stedet for at opgive den.',
      ],
    },
  },
  {
    date: '2026-12-03',
    en: {
      title: 'Talk to Kupro, and bring your issues with you',
      items: [
        'Hold Ctrl Space or press the voice button, and say what should change. Kupro shows the changes, and you apply them. `kupro say` does the same from the terminal.',
        'Import from Jira, Azure DevOps, GitHub, YouTrack, Monday, Linear, Trello or CSV. The wizard shows what you get before anything is written, and an import can be undone.',
        'Turn on time registration, and log time on the issue you worked on: in the web app, with `kupro time` or through an agent. Owners get everyone’s hours and an export.',
        'Imports from Jira and YouTrack bring worklogs along as time entries.',
        'Use your own AI key or endpoint for the meeting agent and voice. Kupro’s hour limits don’t apply to it.',
        'The Danish reads more naturally in the app, on the site and in emails.',
      ],
    },
    da: {
      title: 'Tal til Kupro, og tag dine opgaver med',
      items: [
        'Hold Ctrl Mellemrum nede, eller tryk på stemmeknappen, og sig, hvad der skal ændres. Kupro viser ændringerne, og du udfører dem. `kupro say` gør det samme fra terminalen.',
        'Importér fra Jira, Azure DevOps, GitHub, YouTrack, Monday, Linear, Trello eller CSV. Guiden viser, hvad du får, før noget bliver skrevet, og en import kan fortrydes.',
        'Slå tidsregistrering til, og registrér tid på den opgave, du har arbejdet på: i webappen, med `kupro time` eller gennem en agent. Ejere får alles timer og en eksport.',
        'Import fra Jira og YouTrack tager registreret tid med over.',
        'Brug din egen AI-nøgle eller dit eget endpoint til mødeagenten og stemmestyring. Så gælder Kupros timegrænser ikke.',
        'Dansk lyder mere naturligt i appen, på sitet og i mails.',
      ],
    },
  },
  {
    date: '2026-11-07',
    en: {
      title: 'Connect your agents in two commands',
      items: [
        'Install the CLI with one command, then run `kupro install mcp` to connect Claude Code, Claude Desktop, Cursor, VS Code or Codex.',
        'Settings show how to connect an agent, step by step.',
        'Agents get fewer MCP tools to choose from and shorter answers, so they use less of their context.',
        'Agents and the CLI can read many issues and their activity in one call, and `kupro issue list` takes `--fields` to return only what you need.',
        'Ask the API, the CLI or an agent for a summary of the delivery plan: monthly totals instead of every card.',
      ],
    },
    da: {
      title: 'Forbind dine agenter med to kommandoer',
      items: [
        'Installér CLI’en med én kommando, og kør `kupro install mcp` for at forbinde Claude Code, Claude Desktop, Cursor, VS Code eller Codex.',
        'Under Indstillinger kan du se, trin for trin, hvordan du forbinder en agent.',
        'Agenter får færre MCP-værktøjer at vælge imellem og kortere svar, så de bruger mindre af deres kontekst.',
        'Agenter og CLI’en kan læse mange opgaver og deres aktivitet på én gang, og `kupro issue list` tager `--fields`, så du kun får det, du skal bruge.',
        'Bed API’et, CLI’en eller en agent om en oversigt over leveranceplanen: tal pr. måned i stedet for hvert kort.',
      ],
    },
  },
  {
    date: '2026-10-21',
    en: {
      title: 'The meeting agent joins your standup',
      items: [
        'Start the meeting agent from the meeting panel. It listens and suggests the issue changes people mention, for you to approve.',
        'Share a browser tab or screen with Teams, Meet or Zoom, and the meeting agent hears the call, not just the room.',
        'When two microphones hear the same sentence, you get one proposal, not two.',
        'By default, the transcript is deleted when the meeting ends.',
        'Owners can export a whole workspace as a ZIP file.',
        'Owners can give any person billing access, and each seat includes up to 5 free guests.',
      ],
    },
    da: {
      title: 'Mødeagenten er med til standup',
      items: [
        'Start mødeagenten fra mødepanelet. Den lytter med og foreslår de ændringer til opgaver, folk nævner, så du kan godkende dem.',
        'Del en browserfane eller din skærm med Teams, Meet eller Zoom, så hører mødeagenten også opkaldet og ikke kun lokalet.',
        'Når to mikrofoner hører den samme sætning, får du ét forslag og ikke to.',
        'Som standard slettes transskriptionen, når mødet slutter.',
        'Ejere kan eksportere et helt arbejdsområde som en ZIP-fil.',
        'Ejere kan give alle personer adgang til fakturering, og hver plads giver op til 5 gratis gæster.',
      ],
    },
  },
  {
    date: '2026-10-11',
    en: {
      title: 'The first version of Kupro',
      items: [
        'Create epics, features and tasks with labels and relations, and work on them as a list or a board.',
        'Plan sprints, and see every project’s epics on the delivery plan with milestones and capacity.',
        'Ctrl K finds any issue and runs any command.',
        'Comment, attach files and follow each issue’s activity. Changes show up for everyone without reloading.',
        'Everything you can do in the web app, you can do with the `kupro` CLI or over MCP.',
        'Sign in, create a workspace, invite your team and give agents their own tokens.',
      ],
    },
    da: {
      title: 'Den første udgave af Kupro',
      items: [
        'Opret epics, features og tasks med labels og relationer, og arbejd med dem som liste eller tavle.',
        'Planlæg sprints, og se alle projekters epics på leveranceplanen med milepæle og kapacitet.',
        'Ctrl K finder enhver opgave og kører enhver kommando.',
        'Skriv kommentarer, vedhæft filer, og følg aktiviteten på hver opgave. Ændringer dukker op hos alle uden genindlæsning.',
        'Alt, hvad du kan i webappen, kan du også med `kupro`-CLI’en eller via MCP.',
        'Log ind, opret et arbejdsområde, invitér dit team, og giv agenter deres egne tokens.',
      ],
    },
  },
];
