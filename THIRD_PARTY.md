# Componenti di terzi

Verificati il 23/12/2026 leggendo licenza e versione **dai pacchetti scaricati**. L'elenco completo, dipendenze transitive comprese, è nell'SBOM prodotto da `scripts/verify.ps1` (`artifacts/sbom/sbom.json`). Le regole sono in [scripts/allowed-components.json](scripts/allowed-components.json).

## Nel prodotto

| Componente | Versione | Licenza |
|---|---|---|
| .NET, ASP.NET Core (con Data Protection), EF Core, `Microsoft.Extensions.*`, `System.*` | 10.0 LTS | MIT |
| Microsoft.Data.SqlClient | 6.1.8 LTS | MIT |
| Microsoft.Data.SqlClient.SNI.runtime | 6.0.3 | Microsoft, proprietaria e gratuita |
| Azure.\*, Microsoft.Identity.\*, Microsoft.IdentityModel.\* (dal driver SQL) | Varie | MIT |
| Open XML SDK | 3.5.1 | MIT |
| SkiaSharp | 4.159.0 | MIT |
| MailKit, MimeKit | 4.18.2 | MIT |
| BouncyCastle.Cryptography | 2.7.0 | MIT |
| Serilog, Sinks.File, Formatting.Compact, Extensions.Logging | 4.4.2, 8.0.0, 3.1.0, 10.0.0 | Apache-2.0 |
| Bootstrap (solo CSS) | 5.3.9 | MIT, [testo](src/ToolsInventory.Web/wwwroot/lib/bootstrap/LICENSE) |
| IBM Plex Sans (carattere) | Release 23/12/2026 | OFL-1.1, [testo](src/ToolsInventory.Infrastructure/Export/Fonts/IBMPlexSans-LICENSE.txt) |
| Source Sans 3 (carattere) | Release 23/12/2026 | OFL-1.1, [testo](src/ToolsInventory.Infrastructure/Export/Fonts/SourceSans3-LICENSE.md) |

**Escluso dal pacchetto:** `Microsoft.Identity.Client.NativeInterop` (0.x, licenza fuori elenco) e `Microsoft.Identity.Client.Broker`. Li richiede il driver SQL per accessi Entra ID, qui non usati (DEC-013).

## Solo sviluppo e test

EF Core Design con le sue dipendenze (MIT), xUnit v3 e CycloneDX (Apache-2.0), coverlet, Playwright, Microsoft.Testing.Platform, gitleaks (MIT), axe-core (MPL-2.0), SQL Server 2019 Express (Microsoft, gratuita).

## Termini Microsoft da rispettare

Non hanno una licenza libera `Microsoft.Data.SqlClient.SNI.runtime`, ammesso da §13.8 del brief, il runtime .NET dentro `ToolsInventory.Setup.exe` e quattro librerie native di WPF. L'elenco è in [deploy/licences/introduction.txt](deploy/licences/introduction.txt).
- Si distribuiscono solo dentro l'applicativo, non da soli, senza modificarli.
- Chi li riceve all'esterno deve accettare termini equivalenti. Ogni rilascio li riporta in `THIRD-PARTY-NOTICES.txt`, insieme a tutte le altre licenze.
- Chi distribuisce risponde verso Microsoft delle pretese di terzi legate al suo programma.
- Non si usano marchi Microsoft nel nome dell'applicativo.
