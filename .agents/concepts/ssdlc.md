# Secure Software Development Life Cycle (SSDLC)

An SSDLC builds security into every phase of the SDLC instead of testing for it at the end, so flaws are found while
they are still cheap to fix. The gates per phase are in `.agents/AGENTS.md` → SSDLC Phase Awareness.

## Phases

| Phase           | Security focus                                                                                  |
|-----------------|-------------------------------------------------------------------------------------------------|
| **Planning**    | Make security a stated priority, with requirements and resources to support it                  |
| **Design**      | Assess risks and design mitigations (threat model)                                              |
| **Coding**      | Follow secure coding practices; run security tests on new code early                            |
| **Testing**     | Test the deployed application in a dev/test environment, even if the source was already scanned |
| **Release**     | Approve the change (change record, CAB or equivalent) with a tested rollback plan               |
| **Maintenance** | Keep testing and monitoring for risks that dev/test environments did not reveal                 |

## What each organization defines

- Security policies and practices that developers follow.
- Which security tests and scans run, and when. Automate them so they do not delay releases.
- Priority levels: which findings stop work until fixed, and which do not.
- Who is responsible for each kind of finding, and how developers, operations, and security share status.

## Threat modeling

Threat models live in [docs/threat-models](../../docs/threat-models). They are completed at the **Design** gate and
kept current through **Maintenance**. The template uses STRIDE; see also
[OWASP Threat Modeling](https://owasp.org/www-community/Threat_Modeling).

## Documentation

- [OWASP SAMM Implementation Model](https://owaspsamm.org/model/implementation/)
- [NIST SSDF (SP 800-218)](https://nvlpubs.nist.gov/nistpubs/SpecialPublications/NIST.SP.800-218.pdf)
- [What Is the Secure Software Development Lifecycle (SSDLC)?](https://www.aquasec.com/cloud-native-academy/supply-chain-security/secure-software-development-lifecycle-ssdlc/)
- [Microsoft Security Development Lifecycle Practices](https://www.microsoft.com/en-us/securityengineering/sdl/practices)
