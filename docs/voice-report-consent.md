---
title: 'Voice reports: the consent text and the privacy wording'
description: >-
  The exact text a person says yes to before a failed voice command is sent to Kupro, by version, in English and Danish,
  for a recording, for typed text and for the CLI. Also the privacy page wording. Version 1 passed the owner's legal review.
status: 'Version 1 approved 2026-12-15'
purpose: 'Proof of what people consented to: each stored consent names a version and language from this file.'
---

# Voice reports: the consent text and the privacy wording

## TL;DR

- A voice report is one failed voice command that a person chose to send to Kupro ([task 059](../tasks/completed/059-voice-reports.md)).
- Every report stores the **version** and **language** of the text the person saw. This file holds each version, word
  for word, so we can show later what somebody agreed to.
- **Never edit a version that has been live.** Add the next one below it, raise `VoiceReportService.ConsentTextVersion`,
  and change the web and CLI texts with it.
- Version 1 passed the owner's legal review on 2026-12-15. It is frozen from the day the feature is turned on.

## Version 1

Approved 2026-12-15. Shown since: not yet (the feature is off).

### A recording (web)

**English**

> **Send this recording to Kupro?**
>
> We use it to make voice commands better, never to train AI models.
>
> **What we get:** the recording, what Kupro heard and understood, the type of page you were on, your language, browser
> and app version, and your note if you write one.
>
> **Who hears it:** only Kupro’s own team.
>
> **How long:** we delete it within 30 days. You can delete it sooner in your settings.
>
> We may publish the sentence as a test, with names and titles replaced.
>
> Don’t send it if other people can be heard.

**Danish**

> **Send denne optagelse til Kupro?**
>
> Vi bruger den til at gøre stemmekommandoer bedre, aldrig til at træne AI-modeller.
>
> **Det får vi:** optagelsen, hvad Kupro hørte og forstod, hvilken type side du var på, dit sprog, din browser og
> appens version, og din note, hvis du skriver en.
>
> **Hvem hører den:** kun Kupros eget team.
>
> **Hvor længe:** vi sletter den inden for 30 dage. Du kan selv slette den før i dine indstillinger.
>
> Vi kan offentliggøre sætningen som en test, hvor navne og titler er skiftet ud.
>
> Send den ikke, hvis andre kan høres på den.

### Typed text (web)

The same text with these lines in place of the matching ones, and without the line about other people being heard.

**English**

> **Send this text to Kupro?**
>
> **What we get:** what you typed, what Kupro understood, the type of page you were on, your language, browser and app
> version, and your note if you write one.
>
> **Who reads it:** only Kupro’s own team.

**Danish**

> **Send denne tekst til Kupro?**
>
> **Det får vi:** det, du skrev, hvad Kupro forstod, hvilken type side du var på, dit sprog, din browser og appens
> version, og din note, hvis du skriver en.
>
> **Hvem læser den:** kun Kupros eget team.

### Typed text (CLI, English only)

> Send this command to Kupro?
> We use it to make voice commands better, never to train AI models.
> What we get: what you typed, what Kupro understood, your language, operating system and CLI version, and your note if
> you write one.
> Who reads it: only Kupro's own team.
> How long: we delete it within 30 days. You can delete it sooner with `kupro me voice-reports delete`.
> We may publish the sentence as a test, with names and titles replaced.

## Privacy page

On `site/src/legal/{en,da}/Privacy.astro`, under "Talking to Kupro", since 2026-12-15 (approved in the same review).
The sentence that audio is held in memory only gained "unless you choose to send us a recording". The page names the
list as Settings → Voice (Indstillinger → Tale), where it is in the app.

**English**

> When a voice command goes wrong, you can choose to send us that one recording, or the text you typed. We ask every
> time, and nothing is sent unless you press Send. For these reports Kupro is the controller, and we rely on your
> consent (Art. 6(1)(a)).
>
> A report holds the recording, what Kupro heard and understood, the type of page you were on, your language, browser and
> app version, and your note if you write one. We use it for one thing: to make Kupro better at understanding voice
> commands. We never use it to train AI models or to work out who is speaking. Only Kupro’s own team can open it, and
> each time they do is logged. Your workspace’s Owners can’t see that you sent it.
>
> We store reports with OVHcloud in the EU and delete them within 30 days. You can play and delete yours at any time
> under Settings → Voice, which also withdraws your consent. We may write the sentence into our public tests, with every
> name and title replaced, so that nobody can be recognised. We keep a record that you said yes and when the report was
> deleted, without its content, for 12 months after the deletion.

**Danish**

> Når en stemmekommando går galt, kan du vælge at sende os netop den optagelse eller den tekst, du skrev. Vi spørger
> hver gang, og intet bliver sendt, medmindre du trykker på Send. For disse rapporter er Kupro dataansvarlig, og vi
> bygger på dit samtykke (art. 6, stk. 1, litra a).
>
> En rapport indeholder optagelsen, hvad Kupro hørte og forstod, hvilken type side du var på, dit sprog, din browser og
> appens version, og din note, hvis du skriver en. Vi bruger den til én ting: at gøre Kupro bedre til at forstå
> stemmekommandoer. Vi bruger den aldrig til at træne AI-modeller eller til at finde ud af, hvem der taler. Kun Kupros
> eget team kan åbne den, og hver gang bliver logget. Ejerne af dit arbejdsområde kan ikke se, at du har sendt den.
>
> Vi opbevarer rapporter hos OVHcloud i EU og sletter dem inden for 30 dage. Du kan altid afspille og slette dine egne
> under Indstillinger → Tale, og dermed trækker du også dit samtykke tilbage. Vi kan skrive sætningen ind i vores offentlige
> test, hvor alle navne og titler er skiftet ud, så ingen kan genkendes. Vi gemmer en registrering af, at du sagde ja, og
> hvornår rapporten blev slettet, uden dens indhold, i 12 måneder efter sletningen.

**Retention table**

| English | Danish | Kept |
|---|---|---|
| Voice commands you send us | Stemmekommandoer, du sender os | 30 days at most, or until you delete them / Højst 30 dage, eller til du sletter dem |
| Proof of your consent to send them, without the content | Dokumentation for dit samtykke til at sende dem, uden indholdet | 12 months after the report was deleted / 12 måneder efter rapporten blev slettet |

## For the reviewer

- Is consent the right basis, with Kupro as controller, although the person uses Kupro through their workspace?
- A transcript can hold something from the workspace, such as an issue title or a colleague's name that was said out
  loud. Readings are stored without titles, names and values, but the spoken words can't be. Does the data processing
  agreement need a sentence about this?
- Is a voice recording used only to understand commands outside the rules on biometric data (Art. 9)?
- Is 12 months the right period for the proof of consent?
