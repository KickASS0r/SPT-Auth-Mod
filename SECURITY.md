# Security policy

## Supported versions

Only the latest release gets security fixes. Please update the host (or the Linux service) and the launcher together.

## Reporting a vulnerability

Please do not open a public issue for a security problem. Use **Security → Report a vulnerability** in this repository, the report is then visible only to the maintainer.

Helpful details: version, SPT line (5.0 or 4.1), Windows or Linux, the steps to reproduce it, and what an attacker gains. Please leave out real passwords, tokens and profile files.

Once a fix is released, the release notes describe the problem. You are credited there if you want to be.

## What SPT AUTH does and does not protect

- It checks who may use a profile on your SPT server. It does not turn SPT into a service that is safe on the open internet. Put a VPN such as WireGuard in front of it.
- The game itself does not verify the server certificate.
- Mod sync hands out the mods the server owner chose. Mods are programs. Only sync with servers whose owner you trust.
- The SPT web console (SIC) has its own sign-in. While its default account still has the starting password, SPT AUTH accepts it on the server PC only. Change it before you open the server to others.
- An invitation is a secret. Whoever has the text can redeem it once. Send it only to the player it is meant for.

## Deutsch

Bitte melde Sicherheitslücken nicht als öffentliches Issue, sondern über **Security → Report a vulnerability** in diesem Repository. Deutsch oder Englisch, beides ist in Ordnung.
