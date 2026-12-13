---
title: 'Kupro on a company network: what IT needs to allow'
description: >-
  For IT administrators: the hosts Kupro uses, how to allow the kupro command on PCs that block unknown programs, and
  how to find out which rule blocked it.
status: 'Active'
purpose: 'The page a customer sends to their IT department.'
---

# Kupro on a company network: what IT needs to allow

## TL;DR

- **Kupro in the browser** needs HTTPS and WebSockets to the hosts below, all in the EU. Nothing is installed.
- **The `kupro` command** is optional. Only people who use AI agents, scripts or an import from a server behind your
  firewall need it. It is one program in the user's own folder, installed without administrator rights.
- If a PC blocks it, allow the path or the file's hash. From the first signed release you can allow the publisher instead.

## Hosts

All traffic goes out on port 443. Nothing needs to reach your network from outside.

| Host | Used for | Needed by |
|---|---|---|
| `app.kupro.dk` | The app, its API and live updates (WebSockets, `wss://`) | Everyone |
| `auth.kupro.dk` | Sign-in | Everyone |
| `s3.gra.io.cloud.ovh.net` and `*.s3.gra.io.cloud.ovh.net` | Attachments and exports, and the command's downloads (`kupro-downloads`) | Everyone |
| `kupro.dk` | The website and the install script | Installing the command |

If your company hosts Kupro itself, use your own addresses for the first two and for attachments.

**Proxy**: the command uses the proxy set in Windows, or `HTTPS_PROXY`. If the proxy asks for a sign-in, it answers
with the signed-in user's Windows account. If your proxy inspects TLS, its root certificate must be in the PC's
certificate store.

## The kupro command on Windows

| | |
|---|---|
| Path | `%LOCALAPPDATA%\Programs\kupro\kupro.exe` |
| Rights | The user's own. No service, no driver, no administrator rights |
| Company and product | `Kupro`, `Kupro CLI` (in the file's properties) |
| Checksums | `https://kupro-downloads.s3.gra.io.cloud.ovh.net/cli/<version>/SHA256SUMS` |
| Signature | Versions so far are not signed. When one is, this page will name the publisher |

How to allow it depends on what blocks it:

- **Microsoft Defender, attack surface reduction**: the rule "Block executable files from running unless they meet a
  prevalence, age, or trusted list criterion" (`01443614-cd74-433a-b99e-2ecdc07bfc25`) stops any program few PCs have
  run, signed or not. Add an exclusion for the path above to that rule.
- **AppLocker or App Control for Business**: allow the file's hash. For a signed version, make a publisher rule
  instead, so updates keep working. Don't tie the rule to one certificate: it is replaced daily.
- **Other antivirus**: allow the hash, or the publisher for a signed version.

A path rule allows whatever is put in that folder, and users can write to it. Prefer a hash or publisher rule where the
product offers one.

## Find out what blocked it

On the PC that shows "Access is denied", run this in PowerShell:

```powershell
$logs = 'Microsoft-Windows-Windows Defender/Operational', 'Microsoft-Windows-CodeIntegrity/Operational', 'Microsoft-Windows-AppLocker/EXE and DLL'
foreach ($log in $logs) {
    Get-WinEvent -LogName $log -MaxEvents 500 -ErrorAction SilentlyContinue | Where-Object Message -match 'kupro' |
        Format-List LogName, TimeCreated, Id, Message
}
```

Event 1121 in the Defender log is an attack surface reduction rule, and the message has the rule's ID. Event 8004 is
AppLocker, and 3077 is App Control. If nothing shows, look in the antivirus product's own console.

## Without the command

- **Importing from a cloud service** such as `dev.azure.com` or Jira Cloud needs no command: connect it in the browser under
  Imports. If your Azure DevOps or Jira only accepts known IP addresses, run the import from a PC inside the network.
- **Importing from a server behind the firewall**: run the command on any PC that can reach both the server and
  `app.kupro.dk`. It doesn't have to be the PC you finish the setup on.
- **AI agents** can connect straight to `https://app.kupro.dk/mcp`.
