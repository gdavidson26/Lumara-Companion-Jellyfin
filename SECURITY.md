# Security Policy

Lumara is made and maintained by one independent developer. Thank you for helping keep it and
its users safe.

## Reporting a vulnerability

**Please don't open a public issue for security problems.**

Report privately through GitHub's
**[private vulnerability reporting](https://github.com/gdavidson26/Lumara-Companion-Jellyfin/security/advisories/new)**
(Security tab → "Report a vulnerability"). Only the developer can see the report. Please
include:

- the plugin version and your Jellyfin version (or the Lumara Web version, shown in
  Settings → About);
- steps to reproduce, or a proof of concept;
- the impact you believe it has;
- any fix you'd suggest.

What to expect:

| Step | Target time |
|---|---|
| Acknowledgement | within 72 hours |
| First assessment and severity | within 7 days |
| Fix for critical and high issues | as fast as possible, normally within 30 days |
| Public advisory, with credit if you want it | once a fixed release is out |

Please give a reasonable chance to ship a fix before publishing details. Good-faith research
that follows this policy and avoids privacy violations, data destruction and service
disruption won't be pursued legally.

## Supported versions

Only the **latest release** of the plugin (and the Lumara Web it carries) gets security fixes.
Update through your server's plugin catalogue.

## Scope

In scope: the Lumara Companion plugin, Lumara Web as served by it, and the integrity of the
release files and plugin manifest.

Out of scope (report to that project instead): vulnerabilities in Jellyfin, Seerr, Radarr,
Sonarr or other third-party software, problems that need physical access to an unlocked device,
and a server's own misconfiguration.
